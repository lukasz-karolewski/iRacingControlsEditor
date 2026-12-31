namespace ControlsEditor.Core;

public sealed record BindingChange(string Control, Binding Old, Binding New);

/// <summary>A pending write. <see cref="Before"/> is null when the file will be created.</summary>
public sealed record FileChange(string Path, string? Car, byte[]? Before, byte[] After, IReadOnlyList<BindingChange> Changes);

/// <summary>
/// The main controls.cfg plus every setups\{car}\controls.cfg. iRacing's car files are full copies;
/// here a car holds only its differences from the main file, so main edits reach cars that do not override them.
/// </summary>
public sealed class Workspace
{
    readonly string folder;
    readonly byte[] mainBytes;
    readonly ControlsFile main;
    readonly Dictionary<string, Binding> mainEdits = [];
    readonly Dictionary<string, byte[]> carBytes = [];
    readonly Dictionary<string, ControlsFile> carFiles = [];
    readonly Dictionary<string, Dictionary<string, Binding>> overrides = [];

    public IReadOnlyList<string> Cars { get; }
    public IReadOnlyList<string> Names => main.Names;
    /// <summary>Car files that could not be read. They are never written.</summary>
    public IReadOnlyDictionary<string, string> Unreadable { get; }

    public Workspace(string iRacingFolder)
    {
        folder = iRacingFolder;
        mainBytes = File.ReadAllBytes(MainPath);
        main = new(mainBytes);
        var setups = Path.Combine(folder, "setups");
        Cars = Directory.Exists(setups)
            ? [.. Directory.GetDirectories(setups).Select(d => Path.GetFileName(d)!).Order(StringComparer.OrdinalIgnoreCase)] : [];
        var bad = new Dictionary<string, string>();
        foreach (var car in Cars.Where(c => File.Exists(CarPath(c))))
        {
            try
            {
                var bytes = File.ReadAllBytes(CarPath(car));
                var file = new ControlsFile(bytes);
                carBytes[car] = bytes;
                carFiles[car] = file;
                overrides[car] = file.Names.Where(main.Has).Where(n => !file[n].SameAs(main[n])).ToDictionary(n => n, n => file[n]);
            }
            catch (Exception e) when (e is ControlsFileException or IOException or UnauthorizedAccessException) { bad[car] = e.Message; }
        }
        Unreadable = bad;
    }

    public string MainPath => Path.Combine(folder, "controls.cfg");
    public string CarPath(string car) => Path.Combine(folder, "setups", car, "controls.cfg");

    public bool HasFile(string car) => carFiles.ContainsKey(car);
    public int OverrideCount(string car) => overrides.TryGetValue(car, out var o) ? o.Count : 0;
    public bool IsOverridden(string? car, string name) => car is not null && overrides.TryGetValue(car, out var o) && o.ContainsKey(name);

    /// <summary>False when the car file predates this control or could not be read.</summary>
    public bool CanEdit(string? car, string name) =>
        car is null || !Unreadable.ContainsKey(car) && (!carFiles.TryGetValue(car, out var f) || f.Has(name));

    public bool Allows(string name, BindingType type) => main.Allows(name, type);

    public Binding Get(string? car, string name) =>
        car is not null && overrides.TryGetValue(car, out var o) && o.TryGetValue(name, out var b) ? b : mainEdits.GetValueOrDefault(name) ?? main[name];

    public void Set(string? car, string name, Binding value)
    {
        if (value.Raw is null && !main.Allows(name, value.Type)) throw new ControlsFileException($"{name} does not accept that kind of input.");
        if (!CanEdit(car, name)) throw new ControlsFileException($"{name} is not available in this car's file.");
        if (car is null)
        {
            if (value.SameAs(main[name])) mainEdits.Remove(name); else mainEdits[name] = value;
        }
        else if (value.SameAs(Get(null, name))) Reset(car, name);
        else
        {
            if (!overrides.TryGetValue(car, out var o)) overrides[car] = o = [];
            o[name] = value;
        }
    }

    /// <summary>Drop a car's override so it follows the main binding again.</summary>
    public void Reset(string car, string name)
    {
        if (overrides.TryGetValue(car, out var o)) o.Remove(name);
    }

    /// <summary>Other controls active at the same time that use the same input.</summary>
    public IReadOnlyList<string> Conflicts(string? car, string name, Binding b)
    {
        if (b.Type == BindingType.None) return [];
        return [.. Names.Where(n => n != name && Controls.Context(n) == Controls.Context(name) && Get(car, n).SameAs(b))];
    }

    public IReadOnlyDictionary<Guid, int> DeviceUse()
    {
        var use = new Dictionary<Guid, int>();
        foreach (var b in Names.Select(n => Get(null, n)).Concat(overrides.Values.SelectMany(o => o.Values)).Where(b => b.UsesDevice))
            use[b.Device] = use.GetValueOrDefault(b.Device) + 1;
        return use;
    }

    /// <summary>Move every binding, main and per car, from one device to another.</summary>
    public int ReplaceDevice(Guid from, Guid to, Guid product)
    {
        int count = 0;
        // Cars first, so an override is compared with the main binding only after both have moved.
        var moves = overrides.SelectMany(o => o.Value.Select(kv => (Car: (string?)o.Key, kv.Key, kv.Value)))
            .Concat(Names.Select(n => (Car: (string?)null, Key: n, Value: Get(null, n))))
            .Where(m => m.Value.UsesDevice && m.Value.Device == from).ToList();
        foreach (var (car, name, b) in moves)
        {
            var moved = b with { Device = to, Product = product };
            if (car is null) Set(null, name, moved); else overrides[car][name] = moved;
            count++;
        }
        foreach (var o in overrides.Values)
            foreach (var n in o.Keys.Where(n => o[n].SameAs(Get(null, n))).ToList()) o.Remove(n);
        return count;
    }

    public IReadOnlyList<FileChange> Plan()
    {
        var plan = new List<FileChange>();
        var newMain = new ControlsFile(mainBytes);
        void Add(string path, string? car, byte[]? before, ControlsFile target, IEnumerable<string> names)
        {
            var changes = new List<BindingChange>();
            foreach (var n in names)
            {
                var (old, want) = (target[n], Get(car, n));
                if (old.SameAs(want)) continue;
                target[n] = want;
                changes.Add(new(n, old, want));
            }
            if (changes.Count > 0) plan.Add(new(path, car, before, target.ToBytes(), changes));
        }
        Add(MainPath, null, mainBytes, newMain, Names);
        foreach (var car in Cars.Where(c => !Unreadable.ContainsKey(c)))
        {
            if (carFiles.TryGetValue(car, out var f))
                Add(CarPath(car), car, carBytes[car], new(carBytes[car]), f.Names.Where(main.Has));
            else if (OverrideCount(car) > 0)
                Add(CarPath(car), car, null, new(newMain.ToBytes()), Names);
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
            var dir = c.Car is null ? backupFolder : Path.Combine(backupFolder, "setups", c.Car);
            Directory.CreateDirectory(dir);
            File.WriteAllBytes(Path.Combine(dir, "controls.cfg"), c.Before!);
        }
        foreach (var c in plan) File.WriteAllBytes(c.Path + ".tmp", c.After);
        foreach (var c in plan) File.Move(c.Path + ".tmp", c.Path, overwrite: true);
    }
}
