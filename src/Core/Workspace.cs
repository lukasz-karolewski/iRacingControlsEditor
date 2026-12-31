namespace ControlsEditor.Core;

public sealed record BindingChange(string Control, Binding Old, Binding New);

/// <summary>A binding that cannot move to another device because <see cref="Others"/> already use that input there.</summary>
public sealed record MoveClash(Scope Scope, string Control, Binding Binding, IReadOnlyList<string> Others);

/// <summary>A pending write. <see cref="Before"/> is null when the file will be created.</summary>
public sealed record FileChange(string Root, string RelativePath, Scope Scope, byte[]? Before, byte[] After, IReadOnlyList<BindingChange> Changes)
{
    public string Path => System.IO.Path.Combine(Root, RelativePath);
    /// <summary>For app.ini: the profile each car should load, or null for none of its own.</summary>
    public IReadOnlyDictionary<string, string?>? Defaults { get; init; }
    public bool IsGroupFile => RelativePath == GroupStore.FileName;
    /// <summary>The wheel calibration that goes with a new profile, copied from the main one.</summary>
    public bool IsCalibration => System.IO.Path.GetFileName(RelativePath) == JoyCalib.FileName;
}

/// <summary>
/// iRacing's control profiles, which are full copies of all bindings: Baseline is main, and a group or car with its
/// own bindings has a profile of that name. Here a car or group holds only its differences. A binding comes from the
/// car, else its group, else main.
/// </summary>
public sealed class Workspace
{
    readonly string folder;
    readonly byte[] mainBytes;
    readonly ControlsFile main;
    readonly Dictionary<string, Binding> saved, current;
    // Every profile on disk except Baseline, by name.
    readonly Dictionary<string, byte[]> profileBytes = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, ControlsFile> profiles = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, Dictionary<string, Binding>> overrides = [];
    readonly List<CarGroup> groups = [];
    readonly byte[]? groupBytes;
    readonly byte[] groupsAsLoaded;
    readonly byte[]? iniBytes;
    readonly Dictionary<string, string> defaults = [];
    /// <summary>Profiles whose cars this app assigns. Includes names as loaded, so renames and deletions carry over.</summary>
    readonly HashSet<string> managed = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<string> Cars { get; }
    public IReadOnlyList<string> Names => main.Names;
    public IReadOnlyList<CarGroup> Groups => groups;
    readonly Dictionary<string, string> bad = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Each car's own profile name: the car's real name, or its folder name if iRacing has a profile called that.</summary>
    readonly Dictionary<string, string> carProfiles = new(StringComparer.OrdinalIgnoreCase);

    public Workspace(string iRacingFolder)
    {
        folder = iRacingFolder;
        if (!File.Exists(MainPath))
            throw new ControlsFileException($"There is no {MainPath}. Start a session in iRacing 2026 Season 3 or later once, so that it creates its control profiles.");
        mainBytes = File.ReadAllBytes(MainPath);
        main = new(mainBytes);
        saved = main.Names.ToDictionary(n => n, n => main[n]);
        current = new(saved);
        var setups = Path.Combine(folder, "setups");
        Cars = Directory.Exists(setups)
            ? [.. Directory.GetDirectories(setups).Select(d => Path.GetFileName(d)!).Order(StringComparer.OrdinalIgnoreCase)] : [];
        foreach (var name in Directory.GetDirectories(Path.Combine(folder, ProfileFolder)).Select(d => Path.GetFileName(d)!)
            .Where(n => !n.Equals(MainProfile, StringComparison.OrdinalIgnoreCase) && File.Exists(ProfilePath(n))))
        {
            try
            {
                var bytes = File.ReadAllBytes(ProfilePath(name));
                profiles[name] = new(bytes);
                profileBytes[name] = bytes;
            }
            catch (Exception e) when (e is ControlsFileException or IOException or UnauthorizedAccessException) { bad[name] = e.Message; }
        }
        // Until groups are first changed and saved, start with the usual ones. They hold no bindings, so nothing needs writing.
        groups = File.Exists(GroupPath) ? GroupStore.Read(groupBytes = File.ReadAllBytes(GroupPath)) : [.. GroupStore.Suggest(Cars)];
        foreach (var g in groups) ReadProfile(g);
        foreach (var car in Cars)
        {
            var name = CarCatalog.ProfileName(car);
            bool Exists(string n) => profiles.ContainsKey(n) || bad.ContainsKey(n);
            bool taken = groups.Any(g => g.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) || carProfiles.ContainsValue(name);
            carProfiles[car] = taken || !Exists(name) && Exists(car) ? car : name;
        }
        groupsAsLoaded = GroupStore.Write(groups);
        managed.UnionWith(groups.Select(g => g.Name).Concat(carProfiles.Values));
        var ini = Path.Combine(folder, AppIni.FileName);
        if (File.Exists(ini)) defaults = AppIni.Read(iniBytes = File.ReadAllBytes(ini));
        foreach (var car in Cars.Where(c => profiles.ContainsKey(carProfiles[c]))) overrides[car] = Differences(carProfiles[car], n => Inherited(Scope.Car(car), n));
    }

    /// <summary>iRacing's name for the profile it uses unless told otherwise.</summary>
    public const string MainProfile = "Baseline";
    public static readonly string ProfileFolder = Path.Combine("profiles", "controls");
    static string ProfileFile(string name) => Path.Combine(ProfileFolder, name, "controls.cfg");
    static string CalibrationFile(string name) => Path.Combine(ProfileFolder, name, JoyCalib.FileName);
    public string ProfilePath(string name) => Path.Combine(folder, ProfileFile(name));
    public string MainPath => ProfilePath(MainProfile);
    public string GroupPath => Path.Combine(folder, GroupStore.FileName);

    /// <summary>The bindings in a profile that differ from what it would inherit.</summary>
    Dictionary<string, Binding> Differences(string profile, Func<string, Binding> inherited)
    {
        var file = profiles[profile];
        return file.Names.Where(main.Has).Where(n => !file[n].SameAs(inherited(n))).ToDictionary(n => n, n => file[n]);
    }

    /// <summary>If the group has a profile, that is the truth, since it can also be changed inside iRacing.</summary>
    void ReadProfile(CarGroup g)
    {
        if (!profiles.ContainsKey(g.Name)) return;
        g.Bindings.Clear();
        foreach (var (n, b) in Differences(g.Name, n => current[n])) g.Bindings[n] = b;
    }

    /// <summary>The name of the scope's own profile, whether or not it exists yet.</summary>
    string OwnProfile(Scope s) => s.Kind switch { ScopeKind.Main => MainProfile, ScopeKind.Car => carProfiles[s.Name], _ => s.Name };

    /// <summary>Why the scope's own profile could not be read, or null. Such a profile is never written.</summary>
    public string? Unreadable(Scope s) => bad.GetValueOrDefault(OwnProfile(s));

    /// <summary>
    /// The iRacing profile that holds what this scope uses: its own, else its group's, else Baseline.
    /// </summary>
    public string ProfileFor(Scope s) => s.Kind switch
    {
        ScopeKind.Main => MainProfile,
        ScopeKind.Group => profiles.ContainsKey(s.Name) || Group(s.Name).Bindings.Count > 0 ? s.Name : MainProfile,
        _ => profiles.ContainsKey(OwnProfile(s)) || OverrideCount(s) > 0 ? OwnProfile(s) : GroupOf(s.Name) is { } g ? ProfileFor(Scope.Group(g.Name)) : MainProfile,
    };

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

    /// <summary>False when the profile predates this control or could not be read.</summary>
    public bool CanEdit(Scope s, string name) =>
        s.Kind == ScopeKind.Main || Unreadable(s) is null && (!profiles.TryGetValue(OwnProfile(s), out var f) || f.Has(name));

    /// <summary>A profile picked for this car in iRacing that is not one of ours. It is left alone.</summary>
    public string? OwnChoice(string car) =>
        defaults.TryGetValue(car, out var p) && !managed.Contains(p) && groups.All(g => !g.Name.Equals(p, StringComparison.OrdinalIgnoreCase)) ? p : null;

    /// <summary>Changes needed so that iRacing loads the right profile for every car.</summary>
    Dictionary<string, string?> DefaultChanges()
    {
        var changes = new Dictionary<string, string?>();
        if (iniBytes is null) return changes;
        foreach (var car in Cars.Where(c => Unreadable(Scope.Car(c)) is null && OwnChoice(c) is null))
        {
            var want = ProfileFor(Scope.Car(car)) is var p && p != MainProfile ? p : null;
            if (!string.Equals(want, defaults.GetValueOrDefault(car), StringComparison.OrdinalIgnoreCase)) changes[car] = want;
        }
        return changes;
    }

    public bool Allows(string name, BindingType type) => main.Allows(name, type);

    public Binding Get(Scope s, string name) => Own(s)?.GetValueOrDefault(name) ?? Inherited(s, name);

    /// <summary>What the scope would use without its own binding.</summary>
    Binding Inherited(Scope s, string name) => GroupSource(s, name)?.Bindings[name] ?? current[name];

    public void Set(Scope s, string name, Binding value)
    {
        if (value.Raw is null && !main.Allows(name, value.Type)) throw new ControlsFileException($"{name} does not accept that kind of input.");
        if (!CanEdit(s, name)) throw new ControlsFileException($"{name} is not available in this profile.");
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
        : !IsProfileName(name.Trim()) ? "iRacing profile names cannot contain < > | / \" \\ : * ? + ; = [ ] or end with a dot."
        : name.Trim().Equals(MainProfile, StringComparison.OrdinalIgnoreCase) || Cars.Concat(carProfiles.Values).Contains(name.Trim(), StringComparer.OrdinalIgnoreCase) ? "That name is reserved for iRacing or a car."
        : groups.Any(g => g != self && g.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase)) ? "Another group has this name."
        : self is not null && !self.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase) && (profiles.ContainsKey(name.Trim()) || bad.ContainsKey(name.Trim()))
            ? "iRacing already has a profile with this name." : null;

    /// <summary>A group's name becomes a folder and an entry in iRacing's app.ini.</summary>
    internal static bool IsProfileName(string name) => name.IndexOfAny([.. "<>|/\"\\:*?+;=[]"]) < 0 && !name.Any(char.IsControl) && !name.EndsWith('.');

    public CarGroup AddGroup(string name, IEnumerable<string> cars)
    {
        if (NameProblem(name) is { } problem) throw new ControlsFileException(problem);
        var g = new CarGroup { Name = name.Trim() };
        ReadProfile(g); // take over a profile made in iRacing or kept from a deleted group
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
            .Concat(Cars.Where(c => Unreadable(Scope.Car(c)) is null).Select(Scope.Car).Where(s => OverrideCount(s) > 0 || GroupOf(s.Name)?.Bindings.Count > 0));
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
        Add(ProfileFile(MainProfile), Scope.Main, mainBytes, newMain, Names);
        var after = GroupStore.Write(groups);
        if (!after.AsSpan().SequenceEqual(groupsAsLoaded)) plan.Add(new(folder, GroupStore.FileName, Scope.Main, groupBytes, after, []));
        var calibration = Path.Combine(folder, CalibrationFile(MainProfile));
        foreach (var s in groups.Select(g => Scope.Group(g.Name)).Concat(Cars.Select(Scope.Car)).Where(s => Unreadable(s) is null))
        {
            var name = OwnProfile(s);
            if (profiles.TryGetValue(name, out var f))
                Add(ProfileFile(name), s, profileBytes[name], new(profileBytes[name]), f.Names.Where(main.Has));
            else if (OverrideCount(s) > 0)
            {
                // Even if it matches main: the profile is what records that this car differs from its group.
                Add(ProfileFile(name), s, null, new(newMain.ToBytes()), Names, always: true);
                if (File.Exists(calibration) && !File.Exists(Path.Combine(folder, CalibrationFile(name))))
                    plan.Add(new(folder, CalibrationFile(name), s, null, File.ReadAllBytes(calibration), []));
            }
        }
        if (DefaultChanges() is { Count: > 0 } set)
            plan.Add(new(folder, AppIni.FileName, Scope.Main, iniBytes, AppIni.Set(iniBytes!, set), []) { Defaults = set });
        return plan;
    }

    /// <summary>Back up and write. Refuses if a file changed on disk since it was loaded.</summary>
    public static void Commit(IReadOnlyList<FileChange> plan, string backupFolder)
    {
        // iRacing rewrites app.ini after every session, so change the cars' lines in the file as it is now.
        plan = [.. plan.Select(c => c.Defaults is null || !File.Exists(c.Path) ? c
            : File.ReadAllBytes(c.Path) is var now ? c with { Before = now, After = AppIni.Set(now, c.Defaults) } : c)];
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
        foreach (var c in plan)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(c.Path)!);
            File.WriteAllBytes(c.Path + ".tmp", c.After);
        }
        foreach (var c in plan) File.Move(c.Path + ".tmp", c.Path, overwrite: true);
    }
}
