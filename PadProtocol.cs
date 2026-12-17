using System.Buffers.Binary;

namespace WalkingPad;

internal enum PadFamily { Classic, Ftms }

internal readonly record struct SpeedRange(int Min, int Max, int Step)
{
    // Speed is represented as hundredths of a kilometre per hour.
    public static readonly SpeedRange Classic = new(50, 600, 10);

    public bool Accepts(int speed) => speed >= Min && speed <= Max && (speed - Min) % Step == 0;

    public int Fit(int speed)
    {
        int bounded = Math.Clamp(speed, Min, Max);
        return Min + Math.Clamp((bounded - Min + Step / 2) / Step, 0, (Max - Min) / Step) * Step;
    }

    public static SpeedRange? FromFtms(ReadOnlySpan<byte> data)
    {
        if (data.Length != 6) return null;
        int min = BinaryPrimitives.ReadUInt16LittleEndian(data);
        int max = BinaryPrimitives.ReadUInt16LittleEndian(data[2..]);
        int step = BinaryPrimitives.ReadUInt16LittleEndian(data[4..]);
        if (step == 0 || max < min || max > 3000) return null;
        // Zero is a stopped belt, even when it is a valid FTMS target.
        if (min == 0) min = step;
        return min <= max ? new SpeedRange(min, max, step) : null;
    }
}

internal readonly record struct PadSample(int? Speed, int? Steps, int? Metres, int? Kcal, int? Seconds);

internal static class PadProtocol
{
    public static byte[] ClassicCommand(byte command, byte parameter = 0) =>
        [0xF7, 0xA2, command, parameter, unchecked((byte)(0xA2 + command + parameter)), 0xFD];

    public static PadSample? ParseClassic(ReadOnlySpan<byte> bytes)
    {
        // Published Classic captures include both short reports and 20-byte reports.
        if (bytes.Length < 17 || bytes[0] != 0xF8 || bytes[1] != 0xA2)
            return null;
        if (bytes.Length == 20)
        {
            int checksum = 0;
            foreach (byte value in bytes[1..^2]) checksum += value;
            if (bytes[^1] != 0xFD || bytes[^2] != (byte)checksum) return null;
        }
        if (bytes[3] > 100) return null;
        return new(bytes[3] * 10, ReadBig24(bytes[11..]), ReadBig24(bytes[8..]) * 10,
            null, ReadBig24(bytes[5..]));
    }

    public static PadSample? ParseFtms(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 2) return null;
        int flags = BinaryPrimitives.ReadUInt16LittleEndian(bytes);
        if ((flags & 0xE000) != 0) return null;

        int offset = 2;
        int? speed = null, metres = null, energy = null, seconds = null;
        if ((flags & 1) == 0)
        {
            if (offset + 2 > bytes.Length) return null;
            speed = BinaryPrimitives.ReadUInt16LittleEndian(bytes[offset..]);
            if (speed > 3000) return null;
            offset += 2;
        }

        ReadOnlySpan<byte> fieldSizes = [2, 3, 4, 4, 1, 1, 5, 1, 1, 2, 2, 4];
        for (int field = 1; field <= fieldSizes.Length; field++)
        {
            if ((flags & (1 << field)) == 0) continue;
            int size = fieldSizes[field - 1];
            if (offset + size > bytes.Length) return null;

            var value = bytes.Slice(offset, size);
            switch (field)
            {
                case 2:
                    int distance = value[0] | value[1] << 8 | value[2] << 16;
                    if (distance != 0xFFFFFF) metres = distance;
                    break;
                case 7:
                    int kcal = BinaryPrimitives.ReadUInt16LittleEndian(value);
                    if (kcal != 0xFFFF) energy = kcal;
                    break;
                case 10:
                    int elapsed = BinaryPrimitives.ReadUInt16LittleEndian(value);
                    if (elapsed != 0xFFFF) seconds = elapsed;
                    break;
            }
            offset += size;
        }
        return offset == bytes.Length ? new(speed, null, metres, energy, seconds) : null;
    }

    public static byte[] FtmsTargetSpeed(int speed) => [0x02, (byte)(speed & 255), (byte)(speed >> 8)];

    private static int ReadBig24(ReadOnlySpan<byte> data) =>
        data[0] << 16 | data[1] << 8 | data[2];
}
