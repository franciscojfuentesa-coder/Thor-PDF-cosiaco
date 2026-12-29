using System.Numerics;
using System.Security.Cryptography;
using ThorPdf.Core.Ipc;

namespace ThorPdf.Core.Comparison;

/// <summary>Una imagen, un sello o un dibujo y su lugar: de 0 a 1 dentro de la página.</summary>
public sealed record ComparedFigure(int Page, float X, float Y, float W, float H)
{
    /// <summary>Pide verla sin el texto que tenga encima, que se compara aparte.</summary>
    public RenderPartRequest Request()
    {
        // Una figura muy angosta se pide con algo de lo que la rodea: el motor no amplía tanto.
        var ((x0, x1), (y0, y1)) = (Wide(X, W), Wide(Y, H));
        return new RenderPartRequest(Page, x0, y0, x1, y1, FigureLook.Side, FigureLook.Side, WithText: false, Reading: true);

        static (float From, float To) Wide(float from, float size)
        {
            const float Least = 0.006f;
            float start = size >= Least ? from : Math.Clamp(from - (Least - size) / 2, 0, 1 - Least);
            return (start, Math.Min(1, start + Math.Max(size, Least)));
        }
    }
}

/// <summary>
/// Cómo se ve una figura, en poco espacio y sin importar su tamaño. La misma imagen guardada por otro programa cambia un poco en cada punto; una distinta cambia mucho en alguna parte. Por
/// eso no se suman las diferencias: se busca la mayor, y se acepta que un borde caiga en la casilla de al lado. Los límites se midieron con <c>tools/desarrollo/comparador/figuras.py</c>.
/// </summary>
public sealed class FigureLook
{
    /// <summary>Lado, en píxeles, con que se pide dibujada, sea cual sea su forma.</summary>
    public const int Side = 1024;

    private const int Fine = 64, Coarse = 32, Colors = 3;

    // Medido, de 255. La misma imagen: hasta 13 en las casillas grandes y 52 en las chicas, y no más de unas 20 chicas pasan de 27. Con un cambio a la vista: desde 41 o desde 74. Y dos
    // hojas escaneadas con otro texto, que de lejos se parecen, tienen más de 64 chicas sobre 27.
    private const byte CoarseLimit = 28, FineLimit = 60, ManyLimit = 27;
    private const int Many = 64;

    private readonly byte[] _fine, _coarse, _low, _high;

    private FigureLook(byte[] fine, byte[] coarse, string key)
    {
        (_fine, _coarse, Key) = (fine, coarse, key);
        (_low, _high) = Around(coarse, Coarse);
    }

    /// <summary>Igual solo si las dos se dibujan punto por punto igual.</summary>
    public string Key { get; }

    /// <param name="pixels">La figura dibujada en <see cref="Side"/> × <see cref="Side"/>, de 4 bytes por punto (azul, verde, rojo y opacidad, ya multiplicados o no por ella).</param>
    public static FigureLook From(ReadOnlySpan<byte> pixels)
    {
        ArgumentOutOfRangeException.ThrowIfNotEqual(pixels.Length, Side * Side * 4);
        const int Cell = Side / Fine;
        var sums = new int[Fine * Fine * Colors];
        for (int y = 0, at = 0; y < Side; y++)
        {
            for (int x = 0; x < Side; x++, at += 4)
            {
                int to = (y / Cell * Fine + x / Cell) * Colors, opacity = pixels[at + 3];
                // Lo que no tiene nada dibujado es papel.
                for (int c = 0; c < Colors; c++) sums[to + c] += opacity == 255 ? pixels[at + c] : pixels[at + c] * opacity / 255 + 255 - opacity;
            }
        }
        var fine = new byte[sums.Length];
        for (int i = 0; i < sums.Length; i++) fine[i] = (byte)(sums[i] / (Cell * Cell));
        var coarse = new byte[Coarse * Coarse * Colors];
        for (int y = 0; y < Coarse; y++)
        {
            for (int x = 0; x < Coarse; x++)
            {
                for (int c = 0; c < Colors; c++)
                {
                    int from = (y * 2 * Fine + x * 2) * Colors + c;
                    coarse[(y * Coarse + x) * Colors + c] = (byte)((fine[from] + fine[from + Colors] + fine[from + Fine * Colors] + fine[from + (Fine + 1) * Colors]) / 4);
                }
            }
        }
        return new FigureLook(fine, coarse, Convert.ToHexString(SHA256.HashData(pixels)));
    }

    /// <summary>Se ven igual: lo que las separa puede ser solo la manera de guardarlas.</summary>
    public bool Resembles(FigureLook other)
    {
        ArgumentNullException.ThrowIfNull(other);
        if (Key == other.Key) return true;
        if (Exceeds(_coarse, other._low, other._high, CoarseLimit) || Exceeds(other._coarse, _low, _high, CoarseLimit)) return false;
        var (low, high) = Around(_fine, Fine);
        if (Exceeds(other._fine, low, high, FineLimit) || Beyond(other._fine, low, high) > Many) return false;
        (low, high) = Around(other._fine, Fine);
        return !Exceeds(_fine, low, high, FineLimit) && Beyond(_fine, low, high) <= Many;
    }

    /// <summary>Cuántas casillas se salen, aunque sea poco.</summary>
    private static int Beyond(byte[] cells, byte[] low, byte[] high)
    {
        int count = 0;
        for (int i = 0; i < cells.Length; i += Colors)
        {
            for (int c = i; c < i + Colors; c++)
            {
                if (cells[c] - high[c] <= ManyLimit && low[c] - cells[c] <= ManyLimit) continue;
                count++;
                break;
            }
        }
        return count;
    }

    /// <summary>Alguna casilla se sale, en más del límite, de lo que hay alrededor de su lugar en la otra.</summary>
    private static bool Exceeds(byte[] cells, byte[] low, byte[] high, byte limit)
    {
        var most = new Vector<byte>(limit);
        int i = 0;
        for (; i <= cells.Length - Vector<byte>.Count; i += Vector<byte>.Count)
        {
            Vector<byte> cell = new(cells, i), least = new(low, i), top = new(high, i);
            if (Vector.GreaterThanAny(Vector.Max(cell, top) - top, most) || Vector.GreaterThanAny(least - Vector.Min(cell, least), most)) return true;
        }
        for (; i < cells.Length; i++) if (cells[i] - high[i] > limit || low[i] - cells[i] > limit) return true;
        return false;
    }

    /// <summary>Lo más oscuro y lo más claro de cada casilla y sus ocho vecinas, por color.</summary>
    private static (byte[] Low, byte[] High) Around(byte[] cells, int side)
    {
        byte[] low = new byte[cells.Length], high = new byte[cells.Length];
        for (int y = 0; y < side; y++)
        {
            for (int x = 0; x < side; x++)
            {
                for (int c = 0; c < Colors; c++)
                {
                    byte least = 255, most = 0;
                    for (int v = Math.Max(0, y - 1); v <= Math.Min(side - 1, y + 1); v++)
                    {
                        for (int u = Math.Max(0, x - 1); u <= Math.Min(side - 1, x + 1); u++)
                        {
                            byte cell = cells[(v * side + u) * Colors + c];
                            if (cell < least) least = cell;
                            if (cell > most) most = cell;
                        }
                    }
                    (low[(y * side + x) * Colors + c], high[(y * side + x) * Colors + c]) = (least, most);
                }
            }
        }
        return (low, high);
    }
}
