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
        var d = Directory.CreateDirectory(Path.Combine(dir, "setups", name)).FullName;
        if (cfg is not null) File.WriteAllBytes(Path.Combine(d, "controls.cfg"), cfg);
        return Path.Combine(d, "controls.cfg");
    }

    Workspace Open(byte[]? main = null)
    {
        File.WriteAllBytes(Path.Combine(dir, "controls.cfg"), main ?? Build(8, All));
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
        Assert.Equal(1, w.OverrideCount("a"));
        Assert.False(w.CanEdit("a", "CamInsert"));
        w.Set(null, "Gear1", Binding.ForButton(Wheel, Product, 1));
        w.Set(null, "Gear2", Binding.ForButton(Wheel, Product, 2));
        Save(w);
        var a = new ControlsFile(File.ReadAllBytes(carPath));
        Assert.Equal(BindingType.Button, a["Gear1"].Type);
        Assert.Equal('X', a["Gear2"].Key);
        Assert.False(File.Exists(plain));
        Assert.Equal(carCfg.ToBytes(), File.ReadAllBytes(Path.Combine(dir, "backup", "setups", "a", "controls.cfg")));
        Assert.Empty(new Workspace(dir).Plan());
    }

    [Fact]
    public void NewCarFileIsMainPlusOverrides()
    {
        var path = Car("a");
        var w = Open();
        w.Set(null, "Gear1", Binding.ForKey('Q', 0));
        w.Set("a", "Gear2", Binding.ForKey('W', 0));
        Save(w);
        var a = new ControlsFile(File.ReadAllBytes(path));
        Assert.Equal('Q', a["Gear1"].Key); Assert.Equal('W', a["Gear2"].Key);
        w = new(dir);
        w.Reset("a", "Gear2");
        Assert.Equal("Gear2", Assert.Single(Assert.Single(w.Plan()).Changes).Control);
    }

    [Fact]
    public void ConflictsRespectContext()
    {
        var w = Open(); var b = Binding.ForKey('A', 0);
        w.Set(null, "Gear1", b); w.Set(null, "Gear2", b); w.Set(null, "CamInsert", b);
        Assert.Equal(["Gear2"], w.Conflicts(null, "Gear1", b));
        Assert.Empty(w.Conflicts(null, "CamInsert", b));
    }

    [Fact]
    public void ReplaceDeviceMovesMainAndCars()
    {
        Car("a"); var w = Open();
        w.Set(null, "Gear1", Binding.ForButton(Old, default, 1));
        w.Set("a", "Gear1", Binding.ForButton(Old, default, 2));
        Assert.Equal(2, w.ReplaceDevice(Old, Wheel, Product));
        Assert.Equal(Wheel, w.Get(null, "Gear1").Device);
        Assert.Equal(Wheel, w.Get("a", "Gear1").Device);
        Assert.False(w.DeviceUse().ContainsKey(Old));
    }

    [Fact]
    public void RefusesToOverwriteOutsideChanges()
    {
        var w = Open();
        w.Set(null, "Gear1", Binding.ForKey('A', 0));
        var other = Build(8, All); other[20] = 1;
        File.WriteAllBytes(w.MainPath, other);
        Assert.Throws<ControlsFileException>(() => Save(w));
        Assert.Equal(other, File.ReadAllBytes(w.MainPath));
    }

    /// <summary>Set IRACING_DIR to check real files: every binding must be understood and re-encode identically.</summary>
    [Fact]
    public void RealFilesRoundTrip()
    {
        var real = Environment.GetEnvironmentVariable("IRACING_DIR");
        if (string.IsNullOrEmpty(real)) return;
        var files = Directory.GetFiles(real, "controls.cfg").Concat(Directory.GetDirectories(Path.Combine(real, "setups")).Select(d => Path.Combine(d, "controls.cfg")).Where(File.Exists)).ToList();
        Assert.NotEmpty(files);
        foreach (var p in files)
        {
            var bytes = File.ReadAllBytes(p); var f = new ControlsFile(bytes);
            foreach (var n in f.Names) { Assert.Null(f[n].Raw); f[n] = f[n]; }
            Assert.Equal(bytes, f.ToBytes());
        }
        Assert.Empty(new Workspace(real).Plan());
    }
}
