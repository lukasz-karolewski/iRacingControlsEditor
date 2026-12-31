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
            if (Split(lines[i]) is var (key, value) && !key.Equals("Global", StringComparison.OrdinalIgnoreCase)) found[key] = value;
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
        var left = new Dictionary<string, string?>(cars, StringComparer.OrdinalIgnoreCase);
        for (int i = end - 1; i >= start; i--)
        {
            if (Split(lines[i]) is not var (key, _) || !cars.Keys.Contains(key, StringComparer.OrdinalIgnoreCase)) continue;
            if (left.Remove(key, out var profile) && profile is not null) lines[i] = $"{key}={profile}{eol}";
            else { lines.RemoveAt(i); end--; } // removed, or a repeated line
        }
        while (end > start && lines[end - 1].Trim() == "") end--;
        if (!lines[end - 1].EndsWith('\n')) lines[end - 1] += eol;
        lines.InsertRange(end, left.Where(c => c.Value is not null).OrderBy(c => c.Key, StringComparer.OrdinalIgnoreCase).Select(c => $"{c.Key}={c.Value}{eol}"));
        return Encoding.Latin1.GetBytes(string.Concat(lines));
    }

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
