namespace ControlsEditor.Core;

public sealed record BindingChange(string Control, Binding Old, Binding New);

/// <summary>A binding that cannot move to another device because <see cref="Others"/> already use that input there.</summary>
public sealed record MoveClash(Scope Scope, string Control, Binding Binding, IReadOnlyList<string> Others);

/// <summary>A pending write. <see cref="Before"/> is null when the file will be created.</summary>
public sealed record FileChange(string Root, string RelativePath, Scope Scope, byte[]? Before, byte[] After, IReadOnlyList<BindingChange> Changes)
{
    public string Path => System.IO.Path.Combine(Root, RelativePath);
    public bool IsGroupFile => RelativePath == GroupStore.FileName;
}

/// <summary>
/// The main controls.cfg, every setups\{car}\controls.cfg, and our car groups. iRacing's car files are full
/// copies; here a car or group holds only its differences. A binding comes from the car, else its group, else main.
/// </summary>
public sealed class Workspace
{
    readonly string folder;
    readonly byte[] mainBytes;
    readonly ControlsFile main;
    readonly Dictionary<string, Binding> saved, current;
    readonly Dictionary<string, byte[]> carBytes = [];
    readonly Dictionary<string, ControlsFile> carFiles = [];
    readonly Dictionary<string, Dictionary<string, Binding>> overrides = [];
    readonly List<CarGroup> groups = [];
    readonly byte[]? groupBytes;
    readonly byte[] groupsAsLoaded;

    public IReadOnlyList<string> Cars { get; }
    public IReadOnlyList<string> Names => main.Names;
    public IReadOnlyList<CarGroup> Groups => groups;
    /// <summary>Car files that could not be read. They are never written.</summary>
    public IReadOnlyDictionary<string, string> Unreadable { get; }

    public Workspace(string iRacingFolder)
    {
        folder = iRacingFolder;
        mainBytes = File.ReadAllBytes(MainPath);
        main = new(mainBytes);
        saved = main.Names.ToDictionary(n => n, n => main[n]);
        current = new(saved);
        var setups = Path.Combine(folder, "setups");
        Cars = Directory.Exists(setups)
            ? [.. Directory.GetDirectories(setups).Select(d => Path.GetFileName(d)!).Order(StringComparer.OrdinalIgnoreCase)] : [];
        // Until groups are first changed and saved, start with the usual ones. They hold no bindings, so nothing needs writing.
        groups = File.Exists(GroupPath) ? GroupStore.Read(groupBytes = File.ReadAllBytes(GroupPath)) : [.. GroupStore.Suggest(Cars)];
        groupsAsLoaded = GroupStore.Write(groups);
        var bad = new Dictionary<string, string>();
        foreach (var car in Cars.Where(c => File.Exists(CarPath(c))))
        {
            try
            {
                var bytes = File.ReadAllBytes(CarPath(car));
                var file = new ControlsFile(bytes);
                carBytes[car] = bytes;
                carFiles[car] = file;
                overrides[car] = file.Names.Where(main.Has).Select(n => (Name: n, Binding: file[n]))
                    .Where(x => !x.Binding.SameAs(Inherited(Scope.Car(car), x.Name))).ToDictionary(x => x.Name, x => x.Binding);
            }
            catch (Exception e) when (e is ControlsFileException or IOException or UnauthorizedAccessException) { bad[car] = e.Message; }
        }
        Unreadable = bad;
    }

    public string MainPath => Path.Combine(folder, "controls.cfg");
    public string GroupPath => Path.Combine(folder, GroupStore.FileName);
    static string CarFile(string car) => Path.Combine("setups", car, "controls.cfg");
    public string CarPath(string car) => Path.Combine(folder, CarFile(car));

    public bool HasFile(string car) => carFiles.ContainsKey(car);
    public CarGroup? GroupOf(string car) => groups.FirstOrDefault(g => g.Cars.Contains(car));
    CarGroup Group(string name) => groups.First(g => g.Name == name);

    /// <summary>The scope's own bindings, or null for main or a car without any.</summary>
    Dictionary<string, Binding>? Own(Scope s) => s.Kind switch
    {
        ScopeKind.Group => Group(s.Name).Bindings,
        ScopeKind.Car => overrides.GetValueOrDefault(s.Name),
        _ => null,
    };

    public int OverrideCount(Scope s) => Own(s)?.Keys.Count(main.Has) ?? 0;
    public bool IsOverridden(Scope s, string name) => Own(s)?.ContainsKey(name) == true;

    /// <summary>The group that supplies this car's binding, if its group sets one.</summary>
    public CarGroup? GroupSource(Scope s, string name) =>
        s.Kind == ScopeKind.Car && GroupOf(s.Name) is { } g && g.Bindings.ContainsKey(name) ? g : null;

    /// <summary>False when the car file predates this control or could not be read.</summary>
    public bool CanEdit(Scope s, string name) =>
        s.Kind != ScopeKind.Car || !Unreadable.ContainsKey(s.Name) && (!carFiles.TryGetValue(s.Name, out var f) || f.Has(name));

    public bool Allows(string name, BindingType type) => main.Allows(name, type);

    public Binding Get(Scope s, string name) => Own(s)?.GetValueOrDefault(name) ?? Inherited(s, name);

    /// <summary>What the scope would use without its own binding.</summary>
    Binding Inherited(Scope s, string name) => GroupSource(s, name)?.Bindings[name] ?? current[name];

    public void Set(Scope s, string name, Binding value)
    {
        if (value.Raw is null && !main.Allows(name, value.Type)) throw new ControlsFileException($"{name} does not accept that kind of input.");
        if (!CanEdit(s, name)) throw new ControlsFileException($"{name} is not available in this car's file.");
        if (s.Kind == ScopeKind.Main) current[name] = value.SameAs(saved[name]) ? saved[name] : value;
        else if (value.SameAs(Inherited(s, name))) Reset(s, name);
        else
        {
            if (Own(s) is not { } own) overrides[s.Name] = own = [];
            own[name] = value;
        }
    }

    /// <summary>Drop the scope's own binding so it follows its group or main again.</summary>
    public void Reset(Scope s, string name) => Own(s)?.Remove(name);

    /// <summary>Other controls active at the same time that use the same input.</summary>
    public IReadOnlyList<string> Conflicts(Scope s, string name, Binding b)
    {
        if (b.Type == BindingType.None) return [];
        return [.. Names.Where(n => n != name && Get(s, n).SameAs(b) && Controls.Context(n) == Controls.Context(name))];
    }

    /// <summary>
    /// Conflicts that would appear only in groups or cars that inherit this binding, because of their own bindings.
    /// </summary>
    public IReadOnlyList<(Scope Scope, IReadOnlyList<string> Others)> InheritedConflicts(Scope s, string name, Binding b)
    {
        var found = new List<(Scope, IReadOnlyList<string>)>();
        if (s.Kind == ScopeKind.Car) return found;
        var known = Conflicts(s, name, b);
        void Check(Scope view, IEnumerable<string> alsoKnown)
        {
            var others = Conflicts(view, name, b).Except(known).Except(alsoKnown).ToList();
            if (others.Count > 0) found.Add((view, others));
        }
        if (s == Scope.Main)
            foreach (var g in groups.Where(g => g.Bindings.Count > 0 && !g.Bindings.ContainsKey(name))) Check(Scope.Group(g.Name), []);
        foreach (var car in Cars.Select(Scope.Car).Where(c => OverrideCount(c) > 0 && !IsOverridden(c, name)))
        {
            var g = GroupOf(car.Name);
            if (s.Kind == ScopeKind.Group ? g?.Name != s.Name : GroupSource(car, name) is not null) continue;
            Check(car, g is null ? [] : Conflicts(Scope.Group(g.Name), name, b));
        }
        return found;
    }

    /// <summary>Why a group cannot have this name, or null if it can.</summary>
    public string? NameProblem(string name, CarGroup? self = null) =>
        string.IsNullOrWhiteSpace(name) ? "Enter a name."
        : groups.Any(g => g != self && g.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase)) ? "Another group has this name." : null;

    public CarGroup AddGroup(string name, IEnumerable<string> cars)
    {
        if (NameProblem(name) is { } problem) throw new ControlsFileException(problem);
        var g = new CarGroup { Name = name.Trim() };
        groups.Add(g);
        SetCars(g, cars);
        return g;
    }

    public void RenameGroup(CarGroup group, string name)
    {
        if (NameProblem(name, group) is { } problem) throw new ControlsFileException(problem);
        group.Name = name.Trim();
    }

    /// <summary>Set the members. Cars taken from another group leave it; each keeps its own bindings.</summary>
    public void SetCars(CarGroup group, IEnumerable<string> cars)
    {
        var wanted = cars.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var affected = wanted.Union(group.Cars).ToList();
        foreach (var g in groups) g.Cars.ExceptWith(wanted);
        group.Cars.Clear();
        group.Cars.UnionWith(wanted);
        DropRedundant(affected);
    }

    public void MoveCar(string car, CarGroup? to)
    {
        foreach (var g in groups) g.Cars.Remove(car);
        to?.Cars.Add(car);
        DropRedundant([car]);
    }

    /// <summary>Its cars go back to following main, keeping their own bindings.</summary>
    public void DeleteGroup(CarGroup group)
    {
        groups.Remove(group);
        DropRedundant(group.Cars);
    }

    /// <summary>Add the suggested groups that do not exist yet, using only cars that are not in a group.</summary>
    public int AddSuggestedGroups()
    {
        int n = 0;
        foreach (var s in GroupStore.Suggest(Cars.Where(c => GroupOf(c) is null)).Where(s => NameProblem(s.Name) is null))
        {
            AddGroup(s.Name, s.Cars);
            n++;
        }
        return n;
    }

    void DropRedundant(IEnumerable<string> cars)
    {
        foreach (var car in cars)
            if (overrides.TryGetValue(car, out var own))
                foreach (var n in own.Keys.Where(n => own[n].SameAs(Inherited(Scope.Car(car), n))).ToList()) own.Remove(n);
    }

    IEnumerable<Dictionary<string, Binding>> AllBindings() => [current, .. groups.Select(g => g.Bindings), .. overrides.Values];

    public IReadOnlyDictionary<Guid, int> DeviceUse() =>
        AllBindings().SelectMany(d => d.Values).Where(b => b.UsesDevice).GroupBy(b => b.Device).ToDictionary(g => g.Key, g => g.Count());

    /// <summary>
    /// Bindings that would share an input with another control if they moved to the other device.
    /// Every car's combination of main, group and own bindings is checked.
    /// </summary>
    public IReadOnlyList<MoveClash> FindMoveClashes(Guid from, Guid to)
    {
        var clashes = new Dictionary<(Scope, string), HashSet<string>>();
        // Cars without own or group bindings look exactly like main.
        var views = groups.Select(g => Scope.Group(g.Name)).Prepend(Scope.Main)
            .Concat(Cars.Where(c => !Unreadable.ContainsKey(c)).Select(Scope.Car).Where(s => OverrideCount(s) > 0 || GroupOf(s.Name)?.Bindings.Count > 0));
        foreach (var view in views)
        {
            var all = Names.Select(n => (Name: n, Binding: Get(view, n))).Where(x => x.Binding.UsesDevice).ToList();
            var taken = all.Where(x => x.Binding.Device == to).ToList();
            foreach (var (name, b) in all.Where(x => x.Binding.Device == from))
                foreach (var other in taken.Where(t => t.Binding.SameAs(b with { Device = to }) && Controls.Context(t.Name) == Controls.Context(name)))
                {
                    // Charge it to where the binding is defined, which is what would move.
                    var owner = IsOverridden(view, name) ? view : GroupSource(view, name) is { } g ? Scope.Group(g.Name) : Scope.Main;
                    if (!clashes.TryGetValue((owner, name), out var others)) clashes[(owner, name)] = others = [];
                    others.Add(other.Name);
                }
        }
        return [.. clashes.Select(c => new MoveClash(c.Key.Item1, c.Key.Item2, Get(c.Key.Item1, c.Key.Item2), [.. c.Value]))];
    }

    /// <summary>
    /// Move bindings in main, groups and cars from one device to another, and return how many moved.
    /// Those in <see cref="FindMoveClashes"/> stay on the old device, so a move never makes one button do two things.
    /// </summary>
    public int ReplaceDevice(Guid from, Guid to, Guid product)
    {
        var stay = FindMoveClashes(from, to).Select(c => (c.Scope, c.Control)).ToHashSet();
        int count = 0;
        var all = groups.Select(g => (Scope: Scope.Group(g.Name), g.Bindings)).Prepend((Scope.Main, current))
            .Concat(overrides.Select(o => (Scope.Car(o.Key), o.Value)));
        foreach (var (scope, d) in all)
            foreach (var n in d.Keys.Where(n => d[n].UsesDevice && d[n].Device == from && !stay.Contains((scope, n))).ToList())
            {
                d[n] = d[n] with { Device = to, Product = product };
                count++;
            }
        foreach (var g in groups)
            foreach (var n in g.Bindings.Keys.Where(n => main.Has(n) && g.Bindings[n].SameAs(current[n])).ToList()) g.Bindings.Remove(n);
        DropRedundant(overrides.Keys);
        return count;
    }

    public IReadOnlyList<FileChange> Plan()
    {
        var plan = new List<FileChange>();
        var newMain = new ControlsFile(mainBytes);
        void Add(string path, Scope s, byte[]? before, ControlsFile target, IEnumerable<string> names, bool always = false)
        {
            var changes = new List<BindingChange>();
            foreach (var n in names)
            {
                var (old, want) = (target[n], Get(s, n));
                if (old.SameAs(want)) continue;
                target[n] = want;
                changes.Add(new(n, old, want));
            }
            if (changes.Count > 0 || always) plan.Add(new(folder, path, s, before, target.ToBytes(), changes));
        }
        Add("controls.cfg", Scope.Main, mainBytes, newMain, Names);
        var after = GroupStore.Write(groups);
        if (!after.AsSpan().SequenceEqual(groupsAsLoaded)) plan.Add(new(folder, GroupStore.FileName, Scope.Main, groupBytes, after, []));
        foreach (var car in Cars.Where(c => !Unreadable.ContainsKey(c)))
        {
            var s = Scope.Car(car);
            if (carFiles.TryGetValue(car, out var f))
                Add(CarFile(car), s, carBytes[car], new(carBytes[car]), f.Names.Where(main.Has));
            else if (OverrideCount(s) > 0 || GroupOf(car)?.Bindings.Count > 0)
                // Even if it matches main: the file is what records that this car differs from its group.
                Add(CarFile(car), s, null, new(newMain.ToBytes()), Names, always: true);
        }
        return plan;
    }

    /// <summary>Back up and write. Refuses if a file changed on disk since it was loaded.</summary>
    public static void Commit(IReadOnlyList<FileChange> plan, string backupFolder)
    {
        foreach (var c in plan)
        {
            bool unchanged = c.Before is null ? !File.Exists(c.Path) : File.Exists(c.Path) && File.ReadAllBytes(c.Path).AsSpan().SequenceEqual(c.Before);
            if (!unchanged) throw new ControlsFileException($"{c.Path} was changed by another program. Reload before saving.");
        }
        foreach (var c in plan.Where(c => c.Before is not null))
        {
            var backup = Path.Combine(backupFolder, c.RelativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
            File.WriteAllBytes(backup, c.Before!);
        }
        foreach (var c in plan) File.WriteAllBytes(c.Path + ".tmp", c.After);
        foreach (var c in plan) File.Move(c.Path + ".tmp", c.Path, overwrite: true);
    }
}
