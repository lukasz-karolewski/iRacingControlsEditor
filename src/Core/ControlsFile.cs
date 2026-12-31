using System.Buffers.Binary;
using System.Text;

namespace ControlsEditor.Core;

public sealed class ControlsFileException(string message) : Exception(message);

/// <summary>
/// iRacing controls.cfg. Records are fixed size, so bindings are patched in place and all
/// other bytes are preserved. The layout is described in tools/iracing_cfg.py.
/// </summary>
public sealed class ControlsFile
{
    const int ControlsHeader = 0x9F;
    readonly byte[] data;
    readonly Dictionary<string, (int Offset, uint Mask)> records = [];

    public uint Version { get; }
    public IReadOnlyList<string> Names { get; }

    public ControlsFile(byte[] bytes)
    {
        data = (byte[])bytes.Clone();
        var s = data.AsSpan();
        if (s.Length < ControlsHeader + 12 || !s[..4].SequenceEqual("GFCC"u8) || !s.Slice(ControlsHeader, 4).SequenceEqual("LRTC"u8))
            throw new ControlsFileException("This is not a recognised controls.cfg file.");
        uint U32(int o) => BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(o));
        Version = U32(ControlsHeader + 4);
        if (U32(4) != 20 || Version is not (7 or 8))
            throw new ControlsFileException($"Unsupported controls.cfg version {U32(4)}/{Version}. iRacing may have changed the format.");
        int o = ControlsHeader + 12;
        long end = o + (long)U32(ControlsHeader + 8);
        if (U32(8) != data.Length - 12 || end > data.Length)
            throw new ControlsFileException("The size fields do not match the file; it may be damaged.");
        var names = new List<string>();
        while (o < end)
        {
            int len = s[o..(int)end].IndexOf((byte)0);
            int next = o + len + 13 + Binding.PayloadLength(Version);
            if (len <= 0 || next > end) throw new ControlsFileException("The control records are damaged.");
            var name = Encoding.ASCII.GetString(s.Slice(o, len));
            if (!records.TryAdd(name, (o + len + 9, U32(o + len + 5))))
                throw new ControlsFileException($"Control {name} appears twice.");
            names.Add(name);
            o = next;
        }
        Names = names;
    }

    public bool Has(string name) => records.ContainsKey(name);

    public bool Allows(string name, BindingType type) => (records[name].Mask & (uint)type) == (uint)type;

    public Binding this[string name]
    {
        get => Binding.Decode(data.AsSpan(records[name].Offset, 4 + Binding.PayloadLength(Version)), Version);
        set
        {
            if (value.Raw is null && !Allows(name, value.Type))
                throw new ControlsFileException($"{name} cannot be bound to {value.Type.ToString().ToLowerInvariant()} input.");
            value.Encode(Version).CopyTo(data, records[name].Offset);
        }
    }

    public byte[] ToBytes() => (byte[])data.Clone();
}
