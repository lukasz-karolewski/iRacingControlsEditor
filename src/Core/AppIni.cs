using System.Text;

namespace ControlsEditor.Core;

/// <summary>
/// The [ControlProfiles] section of iRacing's app.ini: "car folder=profile", set by iRacing's own option to make a
/// profile the default for a car, plus "Global=profile". Everything else in the file is kept byte for byte.
/// </summary>
public static class AppIni
{
    public const string FileName = "app.ini";
    const string Section = "[ControlProfiles]";

    /// <summary>Car folder to profile name.</summary>
    public static Dictionary<string, string> Read(byte[] ini)
    {
        var found = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var lines = Lines(ini);
        var (start, end) = Find(lines);
        for (int i = start; i < end; i++)
            if (Split(lines[i]) is var (key, value) && !key.Equals("Global", StringComparison.OrdinalIgnoreCase)) found[Decode(key)] = Decode(value);
        return found;
    }

    /// <summary>Set the profile of these cars; null removes the car's line.</summary>
    public static byte[] Set(byte[] ini, IReadOnlyDictionary<string, string?> cars)
    {
        if (cars.Count == 0) return ini;
        var lines = Lines(ini);
        var eol = lines.Any(l => l.EndsWith("\r\n")) || ini.Length == 0 ? "\r\n" : "\n";
        var (start, end) = Find(lines);
        if (start < 0)
        {
            if (lines.Count > 0 && !lines[^1].EndsWith('\n')) lines[^1] += eol;
            lines.Add(Section + eol);
            start = end = lines.Count;
        }
        var left = cars.ToDictionary(c => Encode(c.Key), c => c.Value is null ? null : Encode(c.Value), StringComparer.OrdinalIgnoreCase);
        var all = left.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (int i = end - 1; i >= start; i--)
        {
            if (Split(lines[i]) is not var (key, _) || !all.Contains(key)) continue;
            if (left.Remove(key, out var profile) && profile is not null) lines[i] = $"{key}={profile}{eol}";
            else { lines.RemoveAt(i); end--; } // removed, or a repeated line
        }
        while (end > start && lines[end - 1].Trim() == "") end--;
        if (!lines[end - 1].EndsWith('\n')) lines[end - 1] += eol;
        lines.InsertRange(end, left.Where(c => c.Value is not null).OrderBy(c => c.Key, StringComparer.OrdinalIgnoreCase).Select(c => $"{c.Key}={c.Value}{eol}"));
        return Encoding.Latin1.GetBytes(string.Concat(lines));
    }

    // iRacing sets its locale to UTF-8. The text here is Latin-1 so that all other bytes survive unchanged.
    static string Encode(string s) => Encoding.Latin1.GetString(Encoding.UTF8.GetBytes(s));
    static string Decode(string s) => Encoding.UTF8.GetString(Encoding.Latin1.GetBytes(s));

    /// <summary>Lines with their endings. Latin-1 maps every byte to itself.</summary>
    static List<string> Lines(byte[] ini)
    {
        var lines = Encoding.Latin1.GetString(ini).Split('\n').Select(l => l + "\n").ToList();
        lines[^1] = lines[^1][..^1];
        if (lines[^1] == "") lines.RemoveAt(lines.Count - 1);
        return lines;
    }

    /// <summary>The lines after the section's header, or -1.</summary>
    static (int Start, int End) Find(List<string> lines)
    {
        int header = lines.FindIndex(l => l.Trim().Equals(Section, StringComparison.OrdinalIgnoreCase));
        if (header < 0) return (-1, -1);
        int next = lines.FindIndex(header + 1, l => l.TrimStart().StartsWith('['));
        return (header + 1, next < 0 ? lines.Count : next);
    }

    static (string Key, string Value)? Split(string line)
    {
        int eq = line.IndexOf('=');
        if (eq <= 0 || line.TrimStart().StartsWith(';')) return null;
        return (line[..eq].Trim(), line[(eq + 1)..].Split(';')[0].Trim());
    }
}
