using System.Buffers.Binary;

namespace Hp20.Core;

/// <summary>Function codes understood by the HP20.</summary>
public enum Function : byte
{
    Register = 0x00,
    Version = 0x02,
    SetPresetTemperature = 0x03,
    GetPresetTemperatures = 0x04,
    SelectPreset = 0x05,
    SetReflow = 0x06,
    GetReflow = 0x07,
    SetName = 0x08,
    GetName = 0x09,
    Status = 0x0A,
}

/// <summary>
/// One protocol frame: flag, device id (u16 LE), function, length, data, checksum.
/// The checksum makes the sum of every byte in the frame a multiple of 256.
/// </summary>
public sealed record Frame(byte Flag, ushort Device, byte Function, byte[] Data)
{
    public const byte FromHost = 0xAF;
    public const byte FromDevice = 0xDF;
    public const int HeaderLength = 5;

    public byte[] ToBytes()
    {
        if (Data.Length > byte.MaxValue)
            throw new ArgumentException("Frame data cannot exceed 255 bytes.");
        var bytes = new byte[HeaderLength + Data.Length + 1];
        bytes[0] = Flag;
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(1), Device);
        bytes[3] = Function;
        bytes[4] = (byte)Data.Length;
        Data.CopyTo(bytes, HeaderLength);
        bytes[^1] = Checksum(bytes.AsSpan(0, bytes.Length - 1));
        return bytes;
    }

    public static byte Checksum(ReadOnlySpan<byte> bytes)
    {
        byte sum = 0;
        foreach (var b in bytes)
            sum = unchecked((byte)(sum + b));
        return unchecked((byte)-sum);
    }
}

/// <summary>Rebuilds frames from notification packets, which may split or join them.</summary>
public sealed class FrameParser(byte flag)
{
    // A lost packet must not make the parser wait forever for the rest of a frame.
    private static readonly TimeSpan StaleAfter = TimeSpan.FromMilliseconds(500);

    private readonly List<byte> _buffer = [];
    private long _lastPacket;

    public IReadOnlyList<Frame> Add(ReadOnlySpan<byte> packet) =>
        Add(packet, System.Diagnostics.Stopwatch.GetTimestamp());

    internal IReadOnlyList<Frame> Add(ReadOnlySpan<byte> packet, long timestamp)
    {
        if (_buffer.Count > 0 &&
            System.Diagnostics.Stopwatch.GetElapsedTime(_lastPacket, timestamp) > StaleAfter)
            _buffer.Clear();
        _lastPacket = timestamp;
        _buffer.AddRange(packet);

        var frames = new List<Frame>();
        while (true)
        {
            var start = _buffer.IndexOf(flag);
            if (start < 0)
            {
                _buffer.Clear();
                return frames;
            }
            _buffer.RemoveRange(0, start);
            if (_buffer.Count < Frame.HeaderLength)
                return frames;
            var total = Frame.HeaderLength + _buffer[4] + 1;
            if (_buffer.Count < total)
                return frames;

            var raw = _buffer.GetRange(0, total).ToArray();
            if (Frame.Checksum(raw.AsSpan(0, total - 1)) != raw[^1])
            {
                // Not a real frame start: skip this byte and look for the next flag.
                _buffer.RemoveAt(0);
                continue;
            }
            _buffer.RemoveRange(0, total);
            frames.Add(new Frame(raw[0], BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(1)),
                raw[3], raw[Frame.HeaderLength..^1]));
        }
    }
}
