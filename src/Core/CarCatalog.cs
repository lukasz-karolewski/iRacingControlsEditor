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

    /// <summary>The car's name in a form iRacing can use for a profile, which cannot contain some symbols.</summary>
    public static string ProfileName(string folder)
    {
        var plain = string.Concat(Name(folder).Normalize()
            .Select(c => Workspace.IsProfileName(c + "x") ? c : '-')).Trim().TrimEnd('.');
        return plain == "" ? folder : plain;
    }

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
