using System.Buffers.Binary;
using System.Numerics;

namespace ControlsEditor.Core;

[Flags]
public enum BindingType : uint { None = 0, Axis = 1, Button = 2, Keyboard = 4 }

/// <summary>One control's assignment. <see cref="Raw"/> is set when the bytes are not fully understood.</summary>
public sealed record Binding
{
    public static readonly Binding None = new();

    public BindingType Type { get; init; }
    public Guid Device { get; init; }
    public Guid Product { get; init; }
    public ulong Axis { get; init; }
    public uint Direction { get; init; }
    /// <summary>Bit n = button n. Bits 92-95 are the hat: up, right, down, left.</summary>
    public UInt128 Buttons { get; init; }
    public uint Key { get; init; }
    public uint Modifiers { get; init; }
    public string? Raw { get; init; }

    public bool UsesDevice => Raw is null && Type is BindingType.Axis or BindingType.Button;

    public static Binding ForButton(Guid device, Guid product, int bit) =>
        new() { Type = BindingType.Button, Device = device, Product = product, Buttons = UInt128.One << bit };

    public static Binding ForAxis(Guid device, Guid product, int axis, bool increasing) =>
        new() { Type = BindingType.Axis, Device = device, Product = product, Axis = (ulong)axis, Direction = increasing ? 1u : 0u };

    public static Binding ForKey(uint key, uint modifiers) =>
        new() { Type = BindingType.Keyboard, Key = key, Modifiers = modifiers };

    /// <summary>Same assignment, ignoring the product GUID, which older files do not store.</summary>
    public bool SameAs(Binding other) => this with { Product = default } == other with { Product = default };

    /// <summary>True if this uses the pressed button or moved axis, in either direction and also as part of a combination.</summary>
    public bool Uses(Binding input) => UsesDevice && Type == input.Type && Device == input.Device
        && (Type == BindingType.Axis ? Axis == input.Axis : (Buttons & input.Buttons) != 0);

    public string Describe(Func<Guid, string> deviceName)
    {
        if (Raw is not null) return "Unrecognised (kept as is)";
        return Type switch
        {
            BindingType.Axis or BindingType.Button => $"{InputText}  ·  {deviceName(Device)}",
            BindingType.Keyboard => Keys.Describe(Key, Modifiers),
            _ => "",
        };
    }

    /// <summary>The axis or buttons, without the device.</summary>
    public string InputText => Type == BindingType.Axis ? $"Axis {Axis} {(Direction == 1 ? "+" : "−")}" : ButtonText();

    string ButtonText()
    {
        var parts = new List<string>();
        for (int i = 0; i < 128; i++)
            if ((Buttons >> i & 1) != 0)
                parts.Add(i >= HatBase && i < HatBase + 4 ? "Hat " + HatNames[i - HatBase] : $"Button {i}");
        return string.Join(" + ", parts);
    }

    public const int HatBase = 92;
    static readonly string[] HatNames = ["up", "right", "down", "left"];

    internal static int PayloadLength(uint version) => version == 8 ? 56 : 40;

    internal static Binding Decode(ReadOnlySpan<byte> raw, uint version)
    {
        var d = raw[4..];
        uint type = BinaryPrimitives.ReadUInt32LittleEndian(raw);
        bool v8 = version == 8;
        Guid ProductAt(ReadOnlySpan<byte> s, int o) => v8 ? new Guid(s.Slice(o, 16)) : default;
        Binding b = type switch
        {
            1 => new()
            {
                Type = BindingType.Axis, Axis = BinaryPrimitives.ReadUInt64LittleEndian(d),
                Device = new Guid(d.Slice(8, 16)), Product = ProductAt(d, 24),
                Direction = BinaryPrimitives.ReadUInt32LittleEndian(d[(v8 ? 40 : 24)..]),
            },
            2 => new()
            {
                Type = BindingType.Button, Buttons = BinaryPrimitives.ReadUInt128LittleEndian(d),
                Device = new Guid(d.Slice(24, 16)), Product = ProductAt(d, 40),
            },
            4 => new()
            {
                Type = BindingType.Keyboard, Key = BinaryPrimitives.ReadUInt32LittleEndian(d),
                Modifiers = BinaryPrimitives.ReadUInt32LittleEndian(d[4..]),
            },
            _ => None,
        };
        // Never guess: anything that would not be written back identically is kept as raw bytes.
        return b.Encode(version).AsSpan().SequenceEqual(raw) ? b : new() { Raw = Convert.ToHexString(raw) };
    }

    internal byte[] Encode(uint version)
    {
        var raw = new byte[4 + PayloadLength(version)];
        if (Raw is not null)
        {
            var bytes = Convert.FromHexString(Raw);
            if (bytes.Length != raw.Length)
                throw new ControlsFileException("An unrecognised binding cannot be copied between file versions.");
            return bytes;
        }
        var d = raw.AsSpan(4);
        bool v8 = version == 8;
        BinaryPrimitives.WriteUInt32LittleEndian(raw, (uint)Type);
        switch (Type)
        {
            case BindingType.Axis:
                BinaryPrimitives.WriteUInt64LittleEndian(d, Axis);
                Device.TryWriteBytes(d[8..]);
                if (v8) Product.TryWriteBytes(d[24..]);
                BinaryPrimitives.WriteUInt32LittleEndian(d[(v8 ? 40 : 24)..], Direction);
                break;
            case BindingType.Button:
                BinaryPrimitives.WriteUInt128LittleEndian(d, Buttons);
                Device.TryWriteBytes(d[24..]);
                if (v8) Product.TryWriteBytes(d[40..]);
                break;
            case BindingType.Keyboard:
                BinaryPrimitives.WriteUInt32LittleEndian(d, Key);
                BinaryPrimitives.WriteUInt32LittleEndian(d[4..], Modifiers);
                break;
        }
        return raw;
    }
}
