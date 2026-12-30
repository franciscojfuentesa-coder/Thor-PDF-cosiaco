using System.Numerics;

namespace ThorPdf.Core.Comparison;

/// <summary>Qué se ve en el mismo lugar de dos hojas.</summary>
public enum SameZone
{
    /// <summary>Lo mismo: si un OCR leyó otra cosa, se equivocó.</summary>
    Yes,

    /// <summary>Se parece, pero no lo bastante para afirmarlo.</summary>
    Unsure,
    No,
}

/// <summary>
/// Una página dibujada, en grises y un poco suavizada, para mirar si dos hojas dicen lo mismo en un lugar. Sirve para comparar un PDF digital con su foto: la letra es la misma, aunque una venga
/// nítida y la otra borrosa, más clara o corrida un punto. No lee nada: solo dice si se ven igual.
/// </summary>
public sealed class SheetImage
{
    /// <summary>Puntos por pulgada a que se dibujan: bajo 150, un «3» y un «8» de letra chica ya se confunden.</summary>
    public const int Dpi = 200;

    private readonly byte[] _light;

    public int Width { get; }
    public int Height { get; }

    /// <param name="pixels">4 bytes por punto: azul, verde, rojo y opacidad.</param>
    public SheetImage(ReadOnlySpan<byte> pixels, int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        ArgumentOutOfRangeException.ThrowIfNotEqual(pixels.Length, width * height * 4);
        (Width, Height) = (width, height);
        var light = new byte[width * height];
        for (int y = 0, at = 0, i = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++, at += 4, i++)
            {
                int o = pixels[at + 3], b = pixels[at], g = pixels[at + 1], r = pixels[at + 2];
                if (o < 255) (b, g, r) = (b * o / 255 + 255 - o, g * o / 255 + 255 - o, r * o / 255 + 255 - o);
                light[i] = (byte)((r * 77 + g * 150 + b * 29) >> 8);
            }
        }
        _light = Smooth(light, width, height);
    }

    internal int LightAt(int x, int y) => (uint)x < (uint)Width && (uint)y < (uint)Height ? _light[y * Width + x] : 255;

    /// <summary>Cada punto con sus ocho vecinos. Acerca una letra nítida a la misma letra fotografiada, y quita el grano del escáner.</summary>
    private static byte[] Smooth(byte[] from, int width, int height)
    {
        // Con pesos 1-2-1 en los dos sentidos.
        var across = new ushort[from.Length];
        for (int y = 0; y < height; y++)
        {
            int row = y * width;
            for (int x = 0; x < width; x++) across[row + x] = (ushort)(from[row + Math.Max(0, x - 1)] + 2 * from[row + x] + from[row + Math.Min(width - 1, x + 1)]);
        }
        var to = new byte[from.Length];
        for (int y = 0; y < height; y++)
        {
            int up = Math.Max(0, y - 1) * width, row = y * width, down = Math.Min(height - 1, y + 1) * width;
            for (int x = 0; x < width; x++) to[row + x] = (byte)((across[up + x] + 2 * across[row + x] + across[down + x] + 8) >> 4);
        }
        return to;
    }
}
