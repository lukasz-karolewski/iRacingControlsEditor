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

/// <summary>Cars that share bindings. iRacing sees each group that has bindings as a control profile.</summary>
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
                if (!Workspace.IsProfileName(g.Name)) throw new ControlsFileException($"{FileName}: iRacing cannot use {g.Name} as a profile name.");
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

    /// <summary>The usual groups for these cars, without any bindings.</summary>
    public static IReadOnlyList<CarGroup> Suggest(IEnumerable<string> cars) =>
        [.. cars.Select(c => (Car: c, Group: CarCatalog.Group(c))).Where(x => x.Group is not null).GroupBy(x => x.Group!)
            .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .Select(g => new CarGroup { Name = g.Key, Cars = new(g.Select(x => x.Car), StringComparer.OrdinalIgnoreCase) })];
}
