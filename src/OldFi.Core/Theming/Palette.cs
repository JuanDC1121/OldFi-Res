namespace OldFi.Core.Theming;

public readonly record struct Rgb(byte R, byte G, byte B)
{
    /// <summary>Contraste según WCAG, de 1 a 21.</summary>
    public static double Contrast(Rgb a, Rgb b)
    {
        double x = a.Luminance, y = b.Luminance;
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }

    private double Luminance => 0.2126 * Palette.ToLinear(R) + 0.7152 * Palette.ToLinear(G) + 0.0722 * Palette.ToLinear(B);
}

/// <summary>Tono (en radianes) e intensidad del color principal de una imagen.</summary>
public readonly record struct ColorSeed(double Hue, double Chroma);

/// <summary>
/// Colores de la interfaz a partir de una carátula. La luminosidad de cada color es fija (espacio OKLCH)
/// y solo cambia el tono, de modo que el texto se lee igual de bien con cualquier imagen.
/// </summary>
public static class Palette
{
    private static readonly ColorSeed Amber = new(1.22, 0.14);

    public static Dictionary<string, Rgb> Build(bool dark, ColorSeed? cover)
    {
        var seed = cover ?? Amber;
        double h = seed.Hue, vivid = Math.Clamp(seed.Chroma * 1.2, 0.07, 0.16);
        double tint = cover == null ? 0.007 : dark ? 0.028 : 0.018;
        return dark
            ? new()
            {
                ["Bg"] = Oklch(0.155, tint, h), ["Surface"] = Oklch(0.185, tint, h), ["Card"] = Oklch(0.225, tint * 1.1, h),
                ["Hover"] = Oklch(0.265, tint * 1.2, h), ["Line"] = Oklch(0.33, tint * 1.3, h),
                ["Text1"] = Oklch(0.96, 0.008, h), ["Text2"] = Oklch(0.80, 0.018, h), ["Text3"] = Oklch(0.71, 0.02, h),
                ["Accent"] = Oklch(0.79, vivid, h), ["OnAccent"] = Oklch(0.19, 0.03, h), ["Good"] = Oklch(0.78, 0.13, 2.53)
            }
            : new()
            {
                ["Bg"] = Oklch(0.985, tint * 0.5, h), ["Surface"] = Oklch(0.962, tint * 0.8, h), ["Card"] = Oklch(0.935, tint, h),
                ["Hover"] = Oklch(0.905, tint * 1.2, h), ["Line"] = Oklch(0.85, tint * 1.3, h),
                ["Text1"] = Oklch(0.21, 0.015, h), ["Text2"] = Oklch(0.40, 0.02, h), ["Text3"] = Oklch(0.475, 0.02, h),
                ["Accent"] = Oklch(0.47, vivid, h), ["OnAccent"] = Oklch(0.99, 0.004, h), ["Good"] = Oklch(0.45, 0.12, 2.53)
            };
    }

    /// <summary>Color principal de una imagen en BGRA, o null si es prácticamente gris.</summary>
    public static ColorSeed? FromImage(ReadOnlySpan<byte> bgra)
    {
        const int bins = 36;
        Span<double> weight = stackalloc double[bins], sumA = stackalloc double[bins], sumB = stackalloc double[bins], sumC = stackalloc double[bins];
        weight.Clear(); sumA.Clear(); sumB.Clear(); sumC.Clear();
        int pixels = bgra.Length / 4, colored = 0;
        for (int i = 0; i + 3 < bgra.Length; i += 4)
        {
            var (l, a, b) = ToOklab(new Rgb(bgra[i + 2], bgra[i + 1], bgra[i]));
            double c = Math.Sqrt(a * a + b * b);
            if (c < 0.04 || l is < 0.15 or > 0.97) continue;
            colored++;
            int bin = (int)((Math.Atan2(b, a) / (2 * Math.PI) + 1) * bins) % bins;
            double w = c * c; // Los colores vivos pesan más que los fondos apagados.
            weight[bin] += w; sumA[bin] += a * w; sumB[bin] += b * w; sumC[bin] += c * w;
        }
        if (pixels == 0 || colored < pixels * 0.02) return null;

        int best = 0;
        double top = -1;
        for (int i = 0; i < bins; i++)
        {
            double w = weight[i] + 0.6 * (weight[(i + 1) % bins] + weight[(i + bins - 1) % bins]);
            if (w > top) (top, best) = (w, i);
        }
        double ta = 0, tb = 0, tc = 0, tw = 0;
        for (int d = -1; d <= 1; d++)
        {
            int i = (best + d + bins) % bins;
            ta += sumA[i]; tb += sumB[i]; tc += sumC[i]; tw += weight[i];
        }
        return new ColorSeed(Math.Atan2(tb, ta), tc / tw);
    }

    internal static double ToLinear(byte v)
    {
        double c = v / 255.0;
        return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
    }

    private static (double L, double A, double B) ToOklab(Rgb c)
    {
        double r = ToLinear(c.R), g = ToLinear(c.G), b = ToLinear(c.B);
        double l = Math.Cbrt(0.4122214708 * r + 0.5363325363 * g + 0.0514459929 * b);
        double m = Math.Cbrt(0.2119034982 * r + 0.6806995451 * g + 0.1073969566 * b);
        double s = Math.Cbrt(0.0883024619 * r + 0.2817188376 * g + 0.6299787005 * b);
        return (0.2104542553 * l + 0.7936177850 * m - 0.0040720468 * s,
            1.9779984951 * l - 2.4285922050 * m + 0.4505937099 * s,
            0.0259040371 * l + 0.7827717662 * m - 0.8086757660 * s);
    }

    private static Rgb Oklch(double l, double c, double h)
    {
        // Si el color no existe en pantalla se le quita intensidad, sin cambiar tono ni luminosidad.
        for (; ; c *= 0.95)
        {
            double a = c * Math.Cos(h), b = c * Math.Sin(h);
            double x = Cube(l + 0.3963377774 * a + 0.2158037573 * b);
            double y = Cube(l - 0.1055613458 * a - 0.0638541728 * b);
            double z = Cube(l - 0.0894841775 * a - 1.2914855480 * b);
            double r = 4.0767416621 * x - 3.3077115913 * y + 0.2309699292 * z;
            double g = -1.2684380046 * x + 2.6097574011 * y - 0.3413193965 * z;
            double bl = -0.0041960863 * x - 0.7034186147 * y + 1.7076147010 * z;
            if (c < 0.001 || (InRange(r) && InRange(g) && InRange(bl))) return new Rgb(ToByte(r), ToByte(g), ToByte(bl));
        }
    }

    private static double Cube(double v) => v * v * v;
    private static bool InRange(double v) => v is >= -0.0005 and <= 1.0005;

    private static byte ToByte(double v)
    {
        v = Math.Clamp(v, 0, 1);
        return (byte)Math.Round(255 * (v <= 0.0031308 ? 12.92 * v : 1.055 * Math.Pow(v, 1 / 2.4) - 0.055));
    }
}
