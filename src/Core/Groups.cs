using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ControlsEditor.Core;

/// <summary>What is being edited: every car, one group, or one car.</summary>
public readonly record struct Scope(ScopeKind Kind, string Name)
{
    public static readonly Scope Main = new(ScopeKind.Main, "");
    public static Scope Group(string name) => new(ScopeKind.Group, name);
    public static Scope Car(string name) => new(ScopeKind.Car, name);
}

public enum ScopeKind { Main, Group, Car }

/// <summary>Cars that share bindings. This is our concept: iRacing only sees the resulting car files.</summary>
public sealed class CarGroup
{
    public required string Name { get; set; }
    public HashSet<string> Cars { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, Binding> Bindings { get; init; } = [];
}

public static class GroupStore
{
    public const string FileName = "controls-editor-groups.json";

    sealed record FileDto(int Version, List<GroupDto> Groups);
    sealed record GroupDto(string Name, List<string> Cars, SortedDictionary<string, BindingDto> Bindings);
    sealed record BindingDto(BindingType Type, Guid Device, Guid Product, ulong Axis, uint Direction, string? Buttons, uint Key, uint Modifiers);

    static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault, Converters = { new JsonStringEnumConverter() },
    };

    public static byte[] Write(IEnumerable<CarGroup> groups) => JsonSerializer.SerializeToUtf8Bytes(new FileDto(1, [.. groups.Select(g =>
        new GroupDto(g.Name, [.. g.Cars.Order(StringComparer.OrdinalIgnoreCase)], new(g.Bindings.ToDictionary(b => b.Key, b => ToDto(b.Value)), StringComparer.Ordinal)))]), Options);

    public static List<CarGroup> Read(byte[] json)
    {
        try
        {
            var file = JsonSerializer.Deserialize<FileDto>(json, Options);
            if (file is not { Version: 1, Groups: not null }) throw new ControlsFileException($"{FileName} has an unsupported version.");
            var groups = new List<CarGroup>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var g in file.Groups)
            {
                if (string.IsNullOrWhiteSpace(g.Name) || groups.Any(x => x.Name.Equals(g.Name, StringComparison.OrdinalIgnoreCase)))
                    throw new ControlsFileException($"{FileName} has an unnamed or repeated group.");
                if ((g.Cars ?? []).FirstOrDefault(c => !seen.Add(c)) is { } twice)
                    throw new ControlsFileException($"{FileName} lists {twice} in more than one place.");
                groups.Add(new()
                {
                    Name = g.Name, Cars = new(g.Cars ?? [], StringComparer.OrdinalIgnoreCase),
                    Bindings = (g.Bindings ?? []).ToDictionary(b => b.Key, b => FromDto(b.Value)),
                });
            }
            return groups;
        }
        catch (Exception e) when (e is JsonException or FormatException or OverflowException)
        {
            throw new ControlsFileException($"{FileName} could not be read: {e.Message}");
        }
    }

    static BindingDto ToDto(Binding b) => new(b.Type, b.Device, b.Product, b.Axis, b.Direction,
        b.Buttons == 0 ? null : b.Buttons.ToString("X", CultureInfo.InvariantCulture), b.Key, b.Modifiers);

    static Binding FromDto(BindingDto d) => new()
    {
        Type = d.Type, Device = d.Device, Product = d.Product, Axis = d.Axis, Direction = d.Direction, Key = d.Key, Modifiers = d.Modifiers,
        Buttons = d.Buttons is null ? 0 : UInt128.Parse(d.Buttons, NumberStyles.HexNumber, CultureInfo.InvariantCulture),
    };

    /// <summary>
    /// Starting points guessed from iRacing's folder names. Names are not always telling
    /// (mclarenmp4 is a GT3 car), so these are meant to be adjusted.
    /// </summary>
    public static IReadOnlyList<CarGroup> Suggest(IEnumerable<string> cars)
    {
        static bool Has(string c, string s) => c.Contains(s, StringComparison.OrdinalIgnoreCase);
        static bool Starts(string c, params string[] s) => s.Any(x => c.StartsWith(x, StringComparison.OrdinalIgnoreCase));
        (string Name, Func<string, bool> Match)[] rules =
        [
            ("GT3", c => Has(c, "gt3") || c == "mclarenmp4"),
            ("GT4", c => Has(c, "gt4")),
            ("GTP", c => c.EndsWith("gtp", StringComparison.OrdinalIgnoreCase) || c is "bmwlmdh" or "ferrari499p"),
            ("GTE", c => c.EndsWith("gte", StringComparison.OrdinalIgnoreCase) || c is "porsche991rsr" or "fordgt2017"),
            ("Stock cars", c => Starts(c, "stockcars ", "stockcars2 ")),
            ("Trucks", c => Starts(c, "trucks ")),
            ("Off-road trucks", c => Starts(c, "protrucks ")),
            ("Supercars", c => Starts(c, "supercars ", "v8supercars ")),
            ("Dirt oval", c => Starts(c, "dirt")),
        ];
        var groups = rules.Select(r => new CarGroup { Name = r.Name }).ToList();
        foreach (var c in cars)
        {
            int i = Array.FindIndex(rules, r => r.Match(c));
            if (i >= 0) groups[i].Cars.Add(c);
        }
        return [.. groups.Where(g => g.Cars.Count > 0)];
    }
}
