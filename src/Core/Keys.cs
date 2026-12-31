namespace ControlsEditor.Core;

/// <summary>iRacing key codes. Only codes seen in real files (or in the community template) are named.</summary>
public static class Keys
{
    public const uint Shift = 0x030000, Ctrl = 0x0C0000, Alt = 0x300000;

    static readonly Dictionary<uint, string> Names = new()
    {
        [0x09] = "Tab", [0x13] = "Pause", [0x20] = "Space", [0x21] = "Page Up", [0x22] = "Page Down",
        [0x26] = "Up", [0x28] = "Down", [0x2C] = "Print Screen", [0x2D] = "Insert", [0x2E] = "Delete",
        [0x6B] = ",", [0x6D] = ".", [0x76] = "]", [0x78] = "[",
    };

    static Keys()
    {
        for (uint c = '0'; c <= '9'; c++) Names[c] = ((char)c).ToString();
        for (uint c = 'A'; c <= 'Z'; c++) Names[c] = ((char)c).ToString();
        for (uint n = 1; n <= 12; n++) Names[0xC4 + n] = $"F{n}";
    }

    public static string Describe(uint key, uint modifiers)
    {
        var s = "";
        if ((modifiers & Ctrl) != 0) s += "Ctrl + ";
        if ((modifiers & Alt) != 0) s += "Alt + ";
        if ((modifiers & Shift) != 0) s += "Shift + ";
        return s + (Names.TryGetValue(key, out var n) ? n : $"Key 0x{key:X2}");
    }

    /// <summary>Windows virtual key to iRacing code, or null when the iRacing code is not known.</summary>
    public static uint? FromVirtualKey(int vk) => vk switch
    {
        >= '0' and <= '9' or >= 'A' and <= 'Z' => (uint)vk,
        >= 0x70 and <= 0x7B => (uint)(vk - 0x70 + 0xC5),
        0x09 or 0x13 or 0x20 or 0x21 or 0x22 or 0x26 or 0x28 or 0x2C or 0x2D or 0x2E => (uint)vk,
        0xBC => 0x6B,
        0xBE => 0x6D,
        0xDB => 0x78,
        0xDD => 0x76,
        _ => null,
    };
}
