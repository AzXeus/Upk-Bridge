namespace UpkBridge;

/// <summary>Unpacks LZO1X data, which XCOM's cooked packages use and UELib does not unpack.</summary>
static class Lzo
{
    public static byte[] Decompress(ReadOnlySpan<byte> src, int size)
    {
        var dst = new byte[size];
        int ip = 0, op = 0, state = 0;

        if (src[0] > 17)    // a first run of literals with its own length code
        {
            int n = src[ip++] - 17;
            Literals(src, dst, ref ip, ref op, n);
            state = Math.Min(n, 4);
        }
        while (true)
        {
            int t = src[ip++], length, distance, next;
            if (t < 16 && state == 0)
            {
                Literals(src, dst, ref ip, ref op, (t == 0 ? 15 + Extend(src, ref ip) : t) + 3);
                state = 4;
                continue;
            }
            if (t < 16)
            {
                distance = (t >> 2) + (src[ip++] << 2) + (state == 4 ? 2049 : 1);
                length = state == 4 ? 3 : 2;
                next = t & 3;
            }
            else if (t >= 64)
            {
                length = (t >> 5) + 1;
                distance = 1 + ((t >> 2) & 7) + (src[ip++] << 3);
                next = t & 3;
            }
            else
            {
                bool far = t < 32;
                int mask = far ? 7 : 31;
                length = 2 + ((t & mask) == 0 ? mask + Extend(src, ref ip) : t & mask);
                int v = src[ip] | src[ip + 1] << 8;
                ip += 2;
                distance = (v >> 2) + (far ? 16384 + ((t & 8) << 11) : 1);
                next = v & 3;
                if (far && distance == 16384)
                {
                    if (op != size) throw new InvalidDataException($"LZO block gave {op} bytes, expected {size}.");
                    return dst;
                }
            }
            if (distance > op || op + length > size) throw new InvalidDataException("Damaged LZO block.");
            for (; length > 0; length--, op++) dst[op] = dst[op - distance];    // may overlap, so byte by byte
            Literals(src, dst, ref ip, ref op, next);
            state = next;
        }
    }

    static void Literals(ReadOnlySpan<byte> src, byte[] dst, ref int ip, ref int op, int n)
    {
        src.Slice(ip, n).CopyTo(dst.AsSpan(op, n));
        ip += n;
        op += n;
    }

    static int Extend(ReadOnlySpan<byte> src, ref int ip)
    {
        int n = 0;
        while (src[ip] == 0) { n += 255; ip++; }
        return n + src[ip++];
    }
}
