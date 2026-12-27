namespace HDRPeakLock;

static class Edid
{
    public static double? Peak(byte[]? data)
    {
        if (data is not { Length: >= 128 } ||
            !data.AsSpan(0, 8).SequenceEqual(new byte[] {0,255,255,255,255,255,255,0}) ||
            data.Length % 128 != 0) return null;

        int? code = null;
        for (int i = 0; i <= data[126] && i < data.Length / 128; i++)
        {
            var block = data.AsSpan(i * 128, 128);
            if (!Valid(block)) return null;
            if (block[0] == 2 && block[2] is >= 4 and <= 127)
            {
                if (!Scan(block[4..block[2]], ref code)) return null;
            }
            else if (block[0] == 0x70)
            {
                int end = 5 + block[2];
                if (end > 126 || !Valid(block.Slice(1, end))) return null;
                for (int pos = 5; pos < end;)
                {
                    if (!block[pos..end].ContainsAnyExcept((byte)0)) break;
                    if (pos + 3 > end) return null;
                    int size = block[pos + 2];
                    if (pos + 3 + size > end) return null;
                    if (block[pos] == 0x81 && !Scan(block.Slice(pos + 3, size), ref code)) return null;
                    pos += size + 3;
                }
            }
        }
        return code is int c ? 50 * Math.Pow(2, c / 32d) : null;
    }

    static bool Valid(ReadOnlySpan<byte> bytes)
    {
        int sum = 0;
        foreach (byte b in bytes) sum += b;
        return sum % 256 == 0;
    }

    static bool Scan(ReadOnlySpan<byte> bytes, ref int? code)
    {
        while (!bytes.IsEmpty)
        {
            int len = bytes[0] & 31;
            if (len >= bytes.Length) return false;
            // CTA extended tag 6, ST 2084, desired content max luminance.
            if (bytes[0] >> 5 == 7 && len >= 4 && bytes[1] == 6 &&
                (bytes[2] & 4) != 0 && bytes[4] != 0)
            {
                if (code != null && code != bytes[4]) return false;
                code = bytes[4];
            }
            bytes = bytes[(len + 1)..];
        }
        return true;
    }
}
