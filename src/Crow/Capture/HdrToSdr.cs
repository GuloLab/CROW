using System.Runtime.InteropServices;

namespace Crow.Capture;

/// <summary>Conversion scRGB flottant vers sRGB 8 bits : le blanc SDR de l'écran devient 255 (ARCH § 4.3).</summary>
public sealed class HdrToSdr
{
    readonly float white;
    readonly short limit;
    readonly byte[] table = new byte[65536]; // une entrée par valeur Half : évite une puissance par composante

    /// <param name="white">Blanc SDR en unités scRGB, 1 = 80 nits.</param>
    public HdrToSdr(float white)
    {
        this.white = white;
        limit = BitConverter.HalfToInt16Bits((Half)white);
        // Les négatifs (bit de signe) sont hors de l'espace sRGB et restent à 0.
        for (int i = 0; i <= short.MaxValue; i++) table[i] = Encode((float)BitConverter.Int16BitsToHalf((short)i) / white);
    }

    /// <summary>Convertit une ligne de pixels RVBA flottants en pixels BGRA opaques.</summary>
    public void Convert(ReadOnlySpan<Half> rgba, Span<uint> bgra)
    {
        var bits = MemoryMarshal.Cast<Half, short>(rgba);
        for (int x = 0; x < bgra.Length; x++)
        {
            var px = bits.Slice(x * 4, 4);
            // Sur des Half, comparer les bits signés revient à comparer les valeurs.
            bgra[x] = px[0] <= limit && px[1] <= limit && px[2] <= limit
                ? Pack(table[(ushort)px[0]], table[(ushort)px[1]], table[(ushort)px[2]])
                : KeepHue(rgba[x * 4], rgba[x * 4 + 1], rgba[x * 4 + 2]);
        }
    }

    // Plus lumineux que le blanc SDR : tout est divisé par la composante la plus forte, un orange reste orange.
    uint KeepHue(Half red, Half green, Half blue)
    {
        static float Finite(Half v) => Half.IsNaN(v) ? 0 : Math.Clamp((float)v, 0, (float)Half.MaxValue);
        float r = Finite(red), g = Finite(green), b = Finite(blue), max = Math.Max(white, Math.Max(r, Math.Max(g, b)));
        return Pack(Encode(r / max), Encode(g / max), Encode(b / max));
    }

    static uint Pack(byte r, byte g, byte b) => 0xFF000000 | (uint)r << 16 | (uint)g << 8 | b;

    static byte Encode(float v) => float.IsNaN(v) ? (byte)0 :
        (byte)MathF.Round(255 * (v >= 1 ? 1 : v <= 0.0031308f ? 12.92f * v : 1.055f * MathF.Pow(v, 1 / 2.4f) - 0.055f));
}
