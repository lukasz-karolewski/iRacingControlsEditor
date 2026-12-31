using System.Text.RegularExpressions;

namespace ControlsEditor.Core;

/// <summary>Friendly names and grouping for iRacing's internal control names.</summary>
public static partial class Controls
{
    public static readonly string[] Categories =
        ["Driving", "Car adjustments", "Look and view", "Black boxes", "Chat and audio", "Replay", "Camera editor", "Other"];

    public static string Category(string n)
    {
        bool P(params string[] ps) => ps.Any(p => n.StartsWith(p, StringComparison.Ordinal));
        if (P("AutoChat", "TChat", "VChat", "SPCC", "LFE", "TrueForce", "MasterVolume")) return "Chat and audio";
        if (P("BlackBox", "DashBox", "FuelToEnd")) return "Black boxes";
        if (n.Contains("Rpy") || P("Focus")) return "Replay";
        if (P("Cam", "Group")) return "Camera editor";
        if (P("Look", "DCam", "NextDrivingCam", "PrevDrivingCam", "ToggleVirtualMirror", "ToggleDrivingLine", "Recenter", "ToggleRadar", "ScaleUI", "ToggleUI"))
            return "Look and view";
        if (P("Throttle", "Clutch", "Steer", "Shift", "Gear", "Ignition", "Starter", "PitSpeed", "PushToPass", "DRS", "Handbrake", "Reset",
              "HandUp", "TearOff", "ToggleWindshield", "TriggerWindshield", "HeadlightFlash", "SaveActiveReset", "RunActiveReset") && !P("ThrottleShape")
            || n is "Brake" or "Brake2") return "Driving";
        if (LevelName().IsMatch(n) && !P("IncFFB", "DecFFB") || P("RevLimiter", "TellTale", "TractionControl", "ABS", "RFBrake", "FuelNoCut", "LowFuel", "Hys", "InLap", "FCY"))
            return "Car adjustments";
        return "Other";
    }

    /// <summary>Controls only clash with others that are active at the same time.</summary>
    public static string Context(string n) => Category(n) is "Replay" or "Camera editor" ? Category(n) : "Driving";

    public static string Label(string n)
    {
        var s = Boundary().Replace(n, " ");
        s = Regex.Replace(s, @"\bInc\b", "increase");
        s = Regex.Replace(s, @"\bDec\b", "decrease");
        s = Regex.Replace(s, @"\bRpy\b", "replay");
        return char.ToUpperInvariant(s[0]) + s[1..];
    }

    [GeneratedRegex("(Inc|Dec|Level)$")] private static partial Regex LevelName();
    [GeneratedRegex("(?<=[a-z])(?=[A-Z0-9])|(?<=[A-Z])(?=[A-Z][a-z])|(?<=[0-9])(?=[A-Z])")] private static partial Regex Boundary();
}
