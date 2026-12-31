namespace ControlsEditor.Core;

public static class JoyCalib
{
    public const string FileName = "joyCalib.yaml";

    /// <summary>Instance GUID to device name, from iRacing's joyCalib.yaml.</summary>
    public static Dictionary<Guid, string> ReadNames(string iRacingFolder)
    {
        var names = new Dictionary<Guid, string>();
        var path = Path.Combine(iRacingFolder, Workspace.ProfileFolder, Workspace.MainProfile, FileName);
        if (!File.Exists(path)) return names;
        var name = "";
        foreach (var line in File.ReadLines(path))
        {
            var parts = line.Trim(' ', '-').Split(':', 2);
            if (parts.Length < 2) continue;
            var value = parts[1].Trim().Trim('\'');
            if (parts[0] == "DeviceName") name = value;
            else if (parts[0] == "InstanceGUID" && Guid.TryParse(value, out var g)) names[g] = name;
        }
        return names;
    }
}
