using System.Text;
using ControlsEditor.Core;
using Xunit;

public sealed class CoreTests : IDisposable
{
    static readonly Guid Wheel = Guid.Parse("11111111-2222-3333-8004-444553540000"), Old = Guid.Parse("11111111-2222-3333-8001-444553540000"), Product = Guid.NewGuid();
    readonly string dir = Directory.CreateTempSubdirectory("ctl").FullName;
    public void Dispose() => Directory.Delete(dir, true);

    static byte[] Build(uint version, params string[] names)
    {
        var body = new MemoryStream();
        foreach (var n in names)
        {
            body.Write(Encoding.ASCII.GetBytes(n + "\0"));
            body.Write(BitConverter.GetBytes(1));
            body.Write(BitConverter.GetBytes(n == "Throttle" ? 0x1F : 0x06));
            body.Write(new byte[4 + (version == 8 ? 56 : 40)]);
        }
        var f = new MemoryStream();
        f.Write("GFCC"u8); f.Write(BitConverter.GetBytes(20)); f.Write(BitConverter.GetBytes((int)body.Length + 0x9F));
        f.Write(Enumerable.Repeat((byte)0xAB, 0x9F - 12).ToArray());
        f.Write("LRTC"u8); f.Write(BitConverter.GetBytes(version)); f.Write(BitConverter.GetBytes((int)body.Length));
        body.WriteTo(f);
        return f.ToArray();
    }

    static readonly string[] All = ["Throttle", "Gear1", "Gear2", "CamInsert"];

    string Car(string name, byte[]? cfg = null)
    {
        Directory.CreateDirectory(Path.Combine(dir, "setups", name));
        if (cfg is not null) WriteProfile(name, cfg);
        return ProfilePath(name);
    }

    string ProfilePath(string name) => Path.Combine(dir, "profiles", "controls", name, "controls.cfg");

    void WriteProfile(string name, byte[] cfg)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(ProfilePath(name))!);
        File.WriteAllBytes(ProfilePath(name), cfg);
    }

    Workspace Open(byte[]? main = null)
    {
        WriteProfile("Baseline", main ?? Build(8, All));
        return new(dir);
    }

    void Save(Workspace w) => Workspace.Commit(w.Plan(), Path.Combine(dir, "backup"));

    [Theory, InlineData(7u), InlineData(8u)]
    public void BindingsRoundTrip(uint version)
    {
        var f = new ControlsFile(Build(version, All));
        var axis = Binding.ForAxis(Wheel, Product, 6, true);
        var hat = Binding.ForButton(Wheel, Product, Binding.HatBase + 3);
        f["Throttle"] = axis; f["Gear1"] = hat; f["Gear2"] = Binding.ForKey('A', Keys.Ctrl);
        var g = new ControlsFile(f.ToBytes());
        Assert.True(g["Throttle"].SameAs(axis));
        Assert.True(g["Gear1"].SameAs(hat));
        Assert.Equal("Hat left  ·  w", g["Gear1"].Describe(_ => "w"));
        Assert.Equal("Ctrl + A", g["Gear2"].Describe(_ => ""));
        Assert.Equal(version == 8 ? Product : default, g["Throttle"].Product);
    }

    [Fact]
    public void RejectsWrongInputTypeAndDamagedFiles()
    {
        var bytes = Build(8, All);
        Assert.Throws<ControlsFileException>(() => new ControlsFile(bytes)["Gear1"] = Binding.ForAxis(Wheel, Product, 0, true));
        Assert.Throws<ControlsFileException>(() => new ControlsFile(bytes[..^5]));
        bytes[4] = 21;
        Assert.Throws<ControlsFileException>(() => new ControlsFile(bytes));
    }

    [Fact]
    public void UnknownBytesArePreserved()
    {
        var bytes = Build(8, All);
        bytes[^1] = 7; // stray data in an unassigned record
        var f = new ControlsFile(bytes);
        Assert.NotNull(f["CamInsert"].Raw);
        f["Gear1"] = Binding.ForKey('B', 0);
        Assert.Equal(7, f.ToBytes()[^1]);
        f["CamInsert"] = f["CamInsert"];
        Assert.Equal(7, f.ToBytes()[^1]);
    }

    [Fact]
    public void MainEditsReachCarsExceptOverrides()
    {
        var carCfg = new ControlsFile(Build(7, "Throttle", "Gear1", "Gear2"));
        carCfg["Gear2"] = Binding.ForKey('X', 0);
        var carPath = Car("a", carCfg.ToBytes()); var plain = Car("b");
        var w = Open();
        Assert.Equal(1, w.OverrideCount(Scope.Car("a")));
        Assert.False(w.CanEdit(Scope.Car("a"), "CamInsert"));
        w.Set(Scope.Main, "Gear1", Binding.ForButton(Wheel, Product, 1));
        w.Set(Scope.Main, "Gear2", Binding.ForButton(Wheel, Product, 2));
        Save(w);
        var a = new ControlsFile(File.ReadAllBytes(carPath));
        Assert.Equal(BindingType.Button, a["Gear1"].Type);
        Assert.Equal('X', a["Gear2"].Key);
        Assert.False(File.Exists(plain));
        Assert.Equal(carCfg.ToBytes(), File.ReadAllBytes(Path.Combine(dir, "backup", "profiles", "controls", "a", "controls.cfg")));
        Assert.Empty(new Workspace(dir).Plan());
    }

    [Fact]
    public void NewCarFileIsMainPlusOverrides()
    {
        var path = Car("a");
        var w = Open();
        w.Set(Scope.Main, "Gear1", Binding.ForKey('Q', 0));
        w.Set(Scope.Car("a"), "Gear2", Binding.ForKey('W', 0));
        Save(w);
        var a = new ControlsFile(File.ReadAllBytes(path));
        Assert.Equal('Q', a["Gear1"].Key); Assert.Equal('W', a["Gear2"].Key);
        w = new(dir);
        w.Reset(Scope.Car("a"), "Gear2");
        Assert.Equal("Gear2", Assert.Single(Assert.Single(w.Plan()).Changes).Control);
    }

    [Fact]
    public void ConflictsRespectContext()
    {
        var w = Open(); var b = Binding.ForKey('A', 0);
        w.Set(Scope.Main, "Gear1", b); w.Set(Scope.Main, "Gear2", b); w.Set(Scope.Main, "CamInsert", b);
        Assert.Equal(["Gear2"], w.Conflicts(Scope.Main, "Gear1", b));
        Assert.Empty(w.Conflicts(Scope.Main, "CamInsert", b));
    }

    [Fact]
    public void InheritedConflictsFindClashesInGroupsAndCars()
    {
        Car("a"); Car("b"); Car("c"); var w = Open(); w.AddGroup("G", ["a", "b"]);
        var b = Binding.ForButton(Wheel, Product, 3);
        w.Set(Scope.Group("G"), "Gear2", b);
        w.Set(Scope.Car("b"), "Throttle", Binding.ForKey('T', 0));  // customized, but only the group's clash
        w.Set(Scope.Car("c"), "Gear2", b);
        Assert.Empty(w.Conflicts(Scope.Main, "Gear1", b));
        Assert.Equal([Scope.Group("G"), Scope.Car("c")], w.InheritedConflicts(Scope.Main, "Gear1", b).Select(x => x.Scope));
        w.Set(Scope.Car("c"), "Gear1", Binding.ForKey('Q', 0));     // no longer inherits it
        Assert.Equal([Scope.Group("G")], w.InheritedConflicts(Scope.Main, "Gear1", b).Select(x => x.Scope));
    }

    [Fact]
    public void UsesMatchesButtonsCombinationsAndAxes()
    {
        var b3 = Binding.ForButton(Wheel, Product, 3);
        Assert.True((b3 with { Buttons = 0b11000 }).Uses(b3));
        Assert.False(Binding.ForButton(Wheel, Product, 30).Uses(b3));
        Assert.False(Binding.ForButton(Old, Product, 3).Uses(b3));
        Assert.True(Binding.ForAxis(Wheel, Product, 3, true).Uses(Binding.ForAxis(Wheel, default, 3, false)));
        Assert.False(Binding.ForAxis(Wheel, Product, 3, true).Uses(b3));
        Assert.False(Binding.None.Uses(b3));
    }

    [Fact]
    public void ReplaceDeviceMovesMainAndCars()
    {
        Car("a"); var w = Open();
        w.Set(Scope.Main, "Gear1", Binding.ForButton(Old, default, 1));
        w.Set(Scope.Car("a"), "Gear1", Binding.ForButton(Old, default, 2));
        Assert.Equal(2, w.ReplaceDevice(Old, Wheel, Product));
        Assert.Equal(Wheel, w.Get(Scope.Main, "Gear1").Device);
        Assert.Equal(Wheel, w.Get(Scope.Car("a"), "Gear1").Device);
        Assert.False(w.DeviceUse().ContainsKey(Old));
    }

    [Fact]
    public void RefusesToOverwriteOutsideChanges()
    {
        var w = Open();
        w.Set(Scope.Main, "Gear1", Binding.ForKey('A', 0));
        var other = Build(8, All); other[20] = 1;
        File.WriteAllBytes(w.MainPath, other);
        Assert.Throws<ControlsFileException>(() => Save(w));
        Assert.Equal(other, File.ReadAllBytes(w.MainPath));
    }

    static ControlsFile Read(string path) => new(File.ReadAllBytes(path));

    [Fact]
    public void GroupBindingsReachMembersOnly()
    {
        string a = Car("a"), b = Car("b"), c = Car("c");
        var w = Open();
        w.AddGroup("GT3", ["a", "b"]);
        w.Set(Scope.Group("GT3"), "Gear1", Binding.ForKey('G', 0));
        w.Set(Scope.Group("GT3"), "Gear2", Binding.ForKey('H', 0));
        w.Set(Scope.Car("b"), "Gear2", Binding.None); // cleared for one car, although the group sets it
        Save(w);
        var group = ProfilePath("GT3");
        Assert.Equal('G', Read(group)["Gear1"].Key); Assert.Equal('H', Read(group)["Gear2"].Key);
        Assert.Equal('G', Read(b)["Gear1"].Key); Assert.Equal(Binding.None, Read(b)["Gear2"]);
        Assert.False(File.Exists(a)); Assert.False(File.Exists(c));
        Assert.Equal(Binding.None, Read(w.MainPath)["Gear1"]);

        w = new(dir);
        Assert.Empty(w.Plan());
        Assert.Equal(["GT3", "b", "Baseline"], new[] { "a", "b", "c" }.Select(x => w.ProfileFor(Scope.Car(x))));
        Assert.Equal(1, w.OverrideCount(Scope.Car("b")));
        w.Set(Scope.Main, "Gear1", Binding.ForKey('M', 0));
        w.Set(Scope.Main, "Throttle", Binding.ForKey('T', 0));
        Save(w);
        Assert.Equal('G', Read(group)["Gear1"].Key); Assert.Equal('T', Read(group)["Throttle"].Key); Assert.Equal('T', Read(b)["Throttle"].Key);
    }

    [Fact]
    public void ProfileChangedInIRacingWinsOverStoredGroup()
    {
        Car("a"); var w = Open(); w.AddGroup("G", ["a"]);
        w.Set(Scope.Group("G"), "Gear1", Binding.ForKey('G', 0));
        Save(w);
        var f = Read(ProfilePath("G")); f["Gear1"] = Binding.ForKey('N', 0); WriteProfile("G", f.ToBytes());
        w = new(dir);
        Assert.Equal('N', w.Get(Scope.Car("a"), "Gear1").Key);
        Assert.Empty(w.Plan());
    }

    [Fact]
    public void NewProfileGetsCalibrationAndTakesOverAnExistingOne()
    {
        var f = new ControlsFile(Build(8, All)); f["Gear2"] = Binding.ForKey('E', 0); WriteProfile("Mine", f.ToBytes());
        var w = Open(); File.WriteAllText(Path.Combine(dir, "profiles", "controls", "Baseline", "joyCalib.yaml"), "x");
        w.AddGroup("mine", []); w.AddGroup("New", []);
        Assert.Equal('E', w.Get(Scope.Group("mine"), "Gear2").Key);
        w.Set(Scope.Group("New"), "Gear1", Binding.ForKey('G', 0));
        Save(w);
        Assert.Equal("x", File.ReadAllText(Path.Combine(dir, "profiles", "controls", "New", "joyCalib.yaml")));
        Assert.All(["Baseline", "a/b", "x.", "..", "a;b"], n => Assert.NotNull(w.NameProblem(n)));
        Assert.Null(w.NameProblem("Visor tear-offs (no wipers)"));
    }

    string Ini => Path.Combine(dir, "app.ini");
    const string IniText = "[A]\r\nx=1 ; caf\u00e9\r\n\r\n[ControlProfiles]\r\nGlobal=Baseline\r\nc=Other\r\nd=Baseline\r\n\r\n[B]\r\ny=2\r\n";

    [Fact]
    public void CarsGetTheirProfileAsDefault()
    {
        foreach (var c in new[] { "a", "b b", "c", "d", "e", "plain" }) Car(c);
        File.WriteAllText(Ini, IniText, Encoding.Latin1);
        var w = Open(); var g = w.AddGroup("G (x)", ["a", "b b", "c", "d"]);
        w.Set(Scope.Group("G (x)"), "Gear1", Binding.ForKey('G', 0));
        w.Set(Scope.Car("e"), "Gear1", Binding.ForKey('E', 0));
        Assert.Equal(["Other", "Baseline", null], new[] { "c", "d", "a" }.Select(w.OwnChoice));
        var plan = w.Plan();
        File.WriteAllText(Ini, IniText.Replace("y=2", "y=3"), Encoding.Latin1); // iRacing ran in between
        Workspace.Commit(plan, Path.Combine(dir, "backup"));
        var expected = IniText.Replace("y=2", "y=3").Replace("d=Baseline\r\n", "d=Baseline\r\na=G (x)\r\nb b=G (x)\r\ne=e\r\n");
        Assert.Equal(expected, File.ReadAllText(Ini, Encoding.Latin1));

        w = new(dir);
        Assert.Empty(w.Plan());
        g = w.Groups.Single(); w.RenameGroup(g, "H"); w.MoveCar("a", null);
        Save(w);
        Assert.Equal(expected.Replace("a=G (x)\r\n", "").Replace("G (x)", "H"), File.ReadAllText(Ini, Encoding.Latin1));
        w = new(dir); w.DeleteGroup(w.Groups.Single()); Save(w);
        Assert.Equal(expected.Replace("a=G (x)\r\nb b=G (x)\r\n", ""), File.ReadAllText(Ini, Encoding.Latin1));
        Assert.Empty(new Workspace(dir).Plan());
    }

    [Fact]
    public void IniWithoutSectionGetsOne()
    {
        var set = new Dictionary<string, string?> { ["a"] = "G", ["b"] = null };
        Assert.Equal("[A]\nx=1\n[ControlProfiles]\na=G\n", Encoding.Latin1.GetString(AppIni.Set("[A]\nx=1"u8.ToArray(), set)));
        Assert.Equal("[ControlProfiles]\r\na=G\r\n", Encoding.Latin1.GetString(AppIni.Set([], set)));
        Assert.Equal("[ControlProfiles]\nA=G\n", Encoding.Latin1.GetString(AppIni.Set("[ControlProfiles]\nb=X\nA=Y"u8.ToArray(), new Dictionary<string, string?> { ["A"] = "G", ["b"] = null })));
    }

    [Fact]
    public void CarProfilesUseRealNames()
    {
        Car("formulavee"); Car("bmwm4gt3"); File.WriteAllText(Ini, IniText, Encoding.Latin1);
        WriteProfile("bmwm4gt3", Build(8, All)); // named after the folder, as from iRacing or an earlier version
        var w = Open();
        Assert.NotNull(w.NameProblem("formula vee"));
        foreach (var c in new[] { "formulavee", "bmwm4gt3" }) w.Set(Scope.Car(c), "Gear1", Binding.ForKey('V', 0));
        Save(w);
        Assert.Equal('V', Read(ProfilePath("Formula Vee"))["Gear1"].Key);
        Assert.Equal('V', Read(ProfilePath("bmwm4gt3"))["Gear1"].Key);
        Assert.Equal(["Baseline", "bmwm4gt3", "Formula Vee"], Directory.GetDirectories(Path.Combine(dir, "profiles", "controls")).Select(d => Path.GetFileName(d)!).Order(StringComparer.OrdinalIgnoreCase));
        Assert.Equal("Formula Vee", AppIni.Read(File.ReadAllBytes(Ini))["formulavee"]);
        w = new(dir);
        Assert.Empty(w.Plan());
        Assert.True(w.IsOverridden(Scope.Car("formulavee"), "Gear1"));
        File.WriteAllText(ProfilePath("Formula Vee"), "broken");
        w = new(dir);
        Assert.NotNull(w.Unreadable(Scope.Car("formulavee")));
        Assert.Empty(w.Plan());
    }

    [Fact]
    public void CatalogProfileNamesAreValidAndUnique()
    {
        using var s = typeof(CarCatalog).Assembly.GetManifestResourceStream("cars.json")!;
        var names = System.Text.Json.JsonDocument.Parse(s).RootElement.EnumerateObject().Select(c => CarCatalog.ProfileName(c.Name)).ToList();
        Assert.All(names, n => Assert.Matches("^[^<>|/\"\\\\:*?+;=\\[\\]]+$", n));
        Assert.Equal(names.Count, names.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Contains("Lamborghini Hurac\u00e1n GT3 EVO", names);
    }

    [Fact]
    public void AccentedNamesAreStoredAsUtf8()
    {
        Car("lamborghinievogt3"); File.WriteAllText(Ini, IniText, Encoding.Latin1); // IniText has a lone Latin-1 byte
        var w = Open(); w.Set(Scope.Car("lamborghinievogt3"), "Gear1", Binding.ForKey('V', 0));
        Save(w);
        var bytes = File.ReadAllBytes(Ini);
        Assert.True(bytes.AsSpan().IndexOf(Encoding.UTF8.GetBytes("lamborghinievogt3=Lamborghini Hurac\u00e1n GT3 EVO\r\n")) > 0);
        Assert.Contains("caf\u00e9", Encoding.Latin1.GetString(bytes));
        Assert.True(File.Exists(ProfilePath("Lamborghini Hurac\u00e1n GT3 EVO")));
        Assert.Empty(new Workspace(dir).Plan());
    }

    [Fact]
    public void ExplainsMissingProfiles() => Assert.Contains("Season 3", Assert.Throws<ControlsFileException>(() => new Workspace(dir)).Message);

    [Fact]
    public void CarCanOptOutOfItsGroupsOnlyBinding()
    {
        var a = Car("a"); var w = Open();
        w.AddGroup("GT3", ["a"]);
        w.Set(Scope.Group("GT3"), "Gear1", Binding.ForKey('G', 0));
        w.Set(Scope.Car("a"), "Gear1", Binding.None); // now identical to main
        Save(w);
        Assert.Equal(Binding.None, Read(a)["Gear1"]);
        w = new(dir);
        Assert.Empty(w.Plan());
        Assert.True(w.IsOverridden(Scope.Car("a"), "Gear1"));
    }

    [Fact]
    public void EmptyGroupCreatesNoProfiles()
    {
        var a = Car("a"); var w = Open();
        w.AddGroup("GT3", ["a"]);
        Assert.True(Assert.Single(w.Plan()).IsGroupFile);
        Save(w);
        Assert.False(File.Exists(a)); Assert.False(File.Exists(ProfilePath("GT3")));
        Assert.Equal("GT3", new Workspace(dir).GroupOf("a")!.Name);
    }

    [Fact]
    public void MovingAndDeletingKeepsCarBindings()
    {
        var a = Car("a"); var w = Open();
        var x = w.AddGroup("X", ["a"]); var y = w.AddGroup("Y", []);
        w.Set(Scope.Group("X"), "Gear1", Binding.ForKey('X', 0));
        w.Set(Scope.Group("Y"), "Gear1", Binding.ForKey('Y', 0));
        w.Set(Scope.Car("a"), "Gear2", Binding.ForKey('O', 0));
        w.SetCars(y, ["a"]);
        Assert.Empty(x.Cars);
        Assert.Equal('Y', w.Get(Scope.Car("a"), "Gear1").Key);
        w.RenameGroup(y, "Z");
        Assert.Throws<ControlsFileException>(() => w.RenameGroup(y, "x"));
        Save(w);
        w = new(dir);
        w.DeleteGroup(w.Groups.Single(g => g.Name == "Z"));
        Save(w);
        Assert.Equal(Binding.None, Read(a)["Gear1"]); Assert.Equal('O', Read(a)["Gear2"].Key);
        Assert.Empty(new Workspace(dir).Plan());
    }

    [Fact]
    public void GroupFileRoundTripsAllBindingKindsAndMissingCars()
    {
        var g = new CarGroup { Name = "G" };
        g.Cars.Add("not installed");
        g.Bindings["Throttle"] = Binding.ForAxis(Wheel, Product, 6, true);
        g.Bindings["Gear1"] = Binding.ForButton(Wheel, Product, Binding.HatBase + 3);
        g.Bindings["Gear2"] = Binding.ForKey('A', Keys.Ctrl);
        g.Bindings["CamInsert"] = Binding.None;
        var r = Assert.Single(GroupStore.Read(GroupStore.Write([g])));
        Assert.Equal(g.Bindings, r.Bindings);
        Assert.Contains("not installed", r.Cars);
        Assert.Throws<ControlsFileException>(() => GroupStore.Read("{ oops"u8.ToArray()));
    }

    [Fact]
    public void ReplaceDeviceNeverCreatesClashes()
    {
        Car("a"); Car("b"); var w = Open(); w.AddGroup("G", ["b"]);
        w.Set(Scope.Main, "Gear1", Binding.ForButton(Old, default, 1));
        w.Set(Scope.Main, "Gear2", Binding.ForButton(Wheel, Product, 1));          // same button on the new device
        w.Set(Scope.Main, "CamInsert", Binding.ForButton(Old, default, 1));        // other context, so no clash
        w.Set(Scope.Main, "Throttle", Binding.ForButton(Old, default, 5));
        w.Set(Scope.Car("a"), "Gear2", Binding.ForButton(Wheel, Product, 5));      // clashes only in this car
        w.Set(Scope.Group("G"), "Gear1", Binding.ForButton(Old, default, 7));      // free

        var clashes = w.FindMoveClashes(Old, Wheel).OrderBy(c => c.Control).ToList();
        Assert.Equal(["Gear1", "Throttle"], clashes.Select(c => c.Control));
        Assert.All(clashes, c => { Assert.Equal(Scope.Main, c.Scope); Assert.Equal(["Gear2"], c.Others); });

        Assert.Equal(2, w.ReplaceDevice(Old, Wheel, Product));
        Assert.Equal(Old, w.Get(Scope.Main, "Gear1").Device);
        Assert.Equal(Old, w.Get(Scope.Main, "Throttle").Device);
        Assert.Equal(Wheel, w.Get(Scope.Main, "CamInsert").Device);
        Assert.Equal(Wheel, w.Get(Scope.Car("b"), "Gear1").Device);
        foreach (var s in new[] { Scope.Main, Scope.Group("G"), Scope.Car("a"), Scope.Car("b") })
            Assert.All(w.Names, n => Assert.Empty(w.Conflicts(s, n, w.Get(s, n))));
    }

    [Fact]
    public void ReplaceDeviceCoversGroups()
    {
        Car("a"); var w = Open(); w.AddGroup("G", ["a"]);
        w.Set(Scope.Group("G"), "Gear1", Binding.ForButton(Old, default, 1));
        Assert.Equal(1, w.ReplaceDevice(Old, Wheel, Product));
        Assert.Equal(Wheel, w.Get(Scope.Car("a"), "Gear1").Device);
    }

    [Fact]
    public void CatalogNamesAndGroupsCars()
    {
        Assert.Equal("McLaren MP4-12C GT3 (legacy)", CarCatalog.Name("mclarenmp4"));
        Assert.Equal("GT3", CarCatalog.Group("mclarenmp4"));
        Assert.Equal("Porsche Cup", CarCatalog.Group("porsche992cup"));
        Assert.Equal("brandnewgt3", CarCatalog.Name("brandnewgt3"));
        Assert.Equal("GT3", CarCatalog.Group("brandnewgt3"));
        Assert.Null(CarCatalog.Group("mx5 mx52016"));
        Assert.All(["protrucks pro2lite", "formulavee", "dallarair18", "dirtsprint winged 410", "streetstock"],
            c => Assert.Equal("Visor tear-offs (no wipers)", CarCatalog.Group(c)));
    }

    [Fact]
    public void DefaultGroupsNeedNoSaveUntilChanged()
    {
        Car("bmwm4gt3"); Car("mx5 mx52016"); var w = Open();
        var g = Assert.Single(w.Groups);
        Assert.Equal("GT3", g.Name);
        Assert.Empty(w.Plan());
        w.DeleteGroup(g);
        Save(w);
        Assert.Empty(new Workspace(dir).Groups); // deleted for good
    }

    /// <summary>Set IRACING_DIR to check real files: every binding must be understood and re-encode identically.</summary>
    [Fact]
    public void RealFilesRoundTrip()
    {
        var real = Environment.GetEnvironmentVariable("IRACING_DIR");
        if (string.IsNullOrEmpty(real)) return;
        var files = new[] { "profiles", "setups" }.SelectMany(d => Directory.GetFiles(Path.Combine(real, d), "controls.cfg", SearchOption.AllDirectories)).ToList();
        Assert.NotEmpty(files);
        foreach (var p in files)
        {
            var bytes = File.ReadAllBytes(p); var f = new ControlsFile(bytes);
            foreach (var n in f.Names) { Assert.Null(f[n].Raw); f[n] = f[n]; }
            Assert.Equal(bytes, f.ToBytes());
        }
        var w = new Workspace(real);
        Assert.All(w.Plan().Where(c => c.Defaults is null), c => Assert.Null(c.Before)); // opening must not want to change existing files
        Assert.DoesNotContain(w.Cars, c => CarCatalog.Name(c) == c);
    }
}
