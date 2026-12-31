using System.Text.Json;

namespace ControlsEditor.Core;

/// <summary>Real names and usual groups for iRacing's car folders, from cars.json.</summary>
public static class CarCatalog
{
    sealed record Entry(string Name, string? Group);

    static readonly Dictionary<string, Entry> Cars = Load();

    static Dictionary<string, Entry> Load()
    {
        using var s = typeof(CarCatalog).Assembly.GetManifestResourceStream("cars.json")!;
        return new(JsonSerializer.Deserialize<Dictionary<string, Entry>>(s, JsonSerializerOptions.Web)!, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The car's name, or its folder name if it is newer than the catalog.</summary>
    public static string Name(string folder) => Cars.TryGetValue(folder, out var c) ? c.Name : folder;

    public static string? Group(string folder)
    {
        if (Cars.TryGetValue(folder, out var c)) return c.Group;
        // A car newer than the catalog: go by iRacing's folder naming where that is telling.
        bool Has(string s) => folder.Contains(s, StringComparison.OrdinalIgnoreCase);
        bool Starts(string s) => folder.StartsWith(s, StringComparison.OrdinalIgnoreCase);
        return Has("gt3") ? "GT3" : Has("gt4") ? "GT4" : Starts("trucks ") ? "Trucks" : Starts("stockcars") ? "Stock cars"
            : Starts("supercars ") ? "Supercars" : Starts("dirt") || Starts("formula") ? "Visor tear-offs (no wipers)" : null;
    }
}
