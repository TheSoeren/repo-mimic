using System;

namespace Mimic
{
    /// <summary>8-bit mu-law, so a 6 s clip at 16 kHz is ~96 KB instead of ~384 KB.</summary>
    internal static class MuLaw
    {
        public static byte[] Encode(float[] pcm)
        {
            var o = new byte[pcm.Length];
            for (int i = 0; i < pcm.Length; i++)
            {
                int s = (int)(Math.Max(-1f, Math.Min(1f, pcm[i])) * 32635f);
                int sign = (s >> 8) & 0x80;
                if (sign != 0) s = -s;
                s += 0x84;
                int exp = 7;
                for (int mask = 0x4000; (s & mask) == 0 && exp > 0; mask >>= 1) exp--;
                int mant = (s >> (exp + 3)) & 0x0F;
                o[i] = (byte)~(sign | (exp << 4) | mant);
            }
            return o;
        }

        public static float[] Decode(byte[] data)
        {
            var o = new float[data.Length];
            for (int i = 0; i < data.Length; i++)
            {
                int u = ~data[i] & 0xFF;
                int sign = u & 0x80, exp = (u >> 4) & 0x07, mant = u & 0x0F;
                int s = (((mant << 3) + 0x84) << exp) - 0x84;
                o[i] = (sign != 0 ? -s : s) / 32768f;
            }
            return o;
        }
    }
}
