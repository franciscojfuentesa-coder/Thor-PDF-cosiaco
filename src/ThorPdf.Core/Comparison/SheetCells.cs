namespace ThorPdf.Core.Comparison;

/// <summary>
/// Dos hojas vistas de lejos, en casillas de medio milímetro, una sobre la otra. Para buscar en la foto de una página las imágenes que tiene la digital, y la tinta que solo está en la foto, como un
/// timbre o una firma. Las letras se miran aparte y de cerca, con <see cref="ZoneLook"/>.
/// </summary>
internal sealed class SheetCells
{
    /// <summary>Lado de una casilla, en puntos de la imagen.</summary>
    internal const int Side = 4;

    private readonly byte[] _a, _b;
    private readonly int _across, _down;

    /// <param name="to">Dónde cae cada punto de <paramref name="a"/> en <paramref name="b"/>.</param>
    public SheetCells(SheetImage a, SheetImage b, in SheetFit to)
    {
        (_across, _down) = (a.Width / Side, a.Height / Side);
        (_a, _b) = (new byte[_across * _down], new byte[_across * _down]);
        var map = to;
        Parallel.For(0, _down, new ParallelOptions { MaxDegreeOfParallelism = ScanReading.Hands }, y =>
        {
            for (int x = 0; x < _across; x++)
            {
                int mine = 0, other = 0;
                // Uno de cada cuatro puntos: la hoja ya viene suavizada.
                for (int v = 0; v < Side; v += 2)
                {
                    var (bx, by) = map.Map(x * Side, y * Side + v);
                    mine += a.LightAt(x * Side, y * Side + v) + a.LightAt(x * Side + 2, y * Side + v);
                    other += b.LightAt((int)(bx + 0.5f), (int)(by + 0.5f)) + b.LightAt((int)(bx + 2 * map.A + 0.5f), (int)(by + 2 * map.B + 0.5f));
                }
                (_a[y * _across + x], _b[y * _across + x]) = ((byte)(mine / 4), (byte)(other / 4));
            }
        });
    }

    /// <summary>Cuánto se apartan en su peor parte, de 0 a 255, después de igualar lo claro y lo oscuro de las dos.</summary>
    public float Apart((int X0, int Y0, int X1, int Y1) zone)
    {
        int x0 = Math.Clamp(zone.X0 / Side, 0, _across), y0 = Math.Clamp(zone.Y0 / Side, 0, _down), x1 = Math.Clamp((zone.X1 + Side - 1) / Side, 0, _across), y1 = Math.Clamp((zone.Y1 + Side - 1) / Side, 0, _down);
        if (x1 <= x0 || y1 <= y0) return 255;
        var (lowA, highA) = Range(_a);
        var (lowB, highB) = Range(_b);
        // Una foto algo más clara es la misma; una que perdió casi toda la tinta, no.
        float gain = highA - lowA < 26 || highB - lowB < 26 ? 1 : Math.Clamp((highA - lowA) / (float)(highB - lowB), 0.6f, 1.7f), shift = highA - highB * gain;
        float worst = 0;
        for (int y = y0; y < y1; y++)
        {
            for (int x = x0; x < x1; x++)
            {
                // Un cuadrito de dos por dos que se sale entero, hacia el mismo lado, de lo que hay alrededor en la otra.
                float darker = 255, lighter = 255;
                for (int v = y; v < Math.Min(y1, y + 2); v++)
                {
                    for (int u = x; u < Math.Min(x1, x + 2); u++)
                    {
                        var (low, high) = Around(_a, u, v);
                        float b = _b[v * _across + u] * gain + shift;
                        darker = Math.Min(darker, low - b);
                        lighter = Math.Min(lighter, b - high);
                    }
                }
                worst = Math.Max(worst, Math.Max(darker, lighter));
            }
        }
        return worst;

        (int Low, int High) Range(byte[] cells)
        {
            var all = new List<byte>((x1 - x0) * (y1 - y0));
            for (int y = y0; y < y1; y++) for (int x = x0; x < x1; x++) all.Add(cells[y * _across + x]);
            all.Sort();
            return (all[all.Count / 100], all[all.Count - 1 - all.Count / 100]);
        }
    }

    /// <summary>
    /// La tinta que solo está en la segunda hoja, en manchas seguidas: un timbre, una firma o una nota a mano. En puntos de la imagen de la primera, con las casillas que ocupa cada una.
    /// </summary>
    public List<((int X0, int Y0, int X1, int Y1) Zone, int Cells)> Added()
    {
        var levels = _b.ToArray();
        Array.Sort(levels);
        int paper = levels[levels.Length * 3 / 4]; // más de la mitad de una página corriente es papel
        bool[] ink = new bool[_b.Length];
        for (int y = 2; y < _down - 2; y++)
        {
            for (int x = 2; x < _across - 2; x++)
            {
                int i = y * _across + x;
                if (paper - _b[i] < 45) continue;
                int least = 255;
                for (int v = y - 2; v <= y + 2; v++) for (int u = x - 2; u <= x + 2; u++) least = Math.Min(least, _a[v * _across + u]);
                ink[i] = least > 225; // en la primera, todo papel alrededor
            }
        }
        // Un trazo se corta y sigue: se junta lo que está a menos de tres casillas.
        const int Gap = 3;
        var found = new List<((int, int, int, int), int)>();
        var next = new Stack<int>();
        for (int start = 0; start < ink.Length; start++)
        {
            if (!ink[start]) continue;
            (int x0, int y0, int x1, int y1, int count) = (_across, _down, 0, 0, 0);
            ink[start] = false;
            next.Push(start);
            while (next.TryPop(out int at))
            {
                (int y, int x) = Math.DivRem(at, _across);
                (x0, y0, x1, y1, count) = (Math.Min(x0, x), Math.Min(y0, y), Math.Max(x1, x + 1), Math.Max(y1, y + 1), count + 1);
                for (int v = Math.Max(0, y - Gap); v <= Math.Min(_down - 1, y + Gap); v++)
                {
                    for (int u = Math.Max(0, x - Gap); u <= Math.Min(_across - 1, x + Gap); u++)
                    {
                        int to = v * _across + u;
                        if (!ink[to]) continue;
                        ink[to] = false;
                        next.Push(to);
                    }
                }
            }
            found.Add(((x0 * Side, y0 * Side, x1 * Side, y1 * Side), count));
        }
        return found;
    }

    /// <summary>En la segunda hoja, ahí no hay nada dibujado.</summary>
    public bool OnlyPaper((int X0, int Y0, int X1, int Y1) zone)
    {
        int low = 255, high = 0;
        for (int y = Math.Max(0, zone.Y0 / Side + 1); y < Math.Min(_down, zone.Y1 / Side - 1); y++)
        {
            for (int x = Math.Max(0, zone.X0 / Side + 1); x < Math.Min(_across, zone.X1 / Side - 1); x++) (low, high) = (Math.Min(low, _b[y * _across + x]), Math.Max(high, _b[y * _across + x]));
        }
        return high - low < 30 && high > 180;
    }

    private (int Low, int High) Around(byte[] cells, int x, int y)
    {
        int low = 255, high = 0;
        for (int v = Math.Max(0, y - 1); v <= Math.Min(_down - 1, y + 1); v++)
        {
            for (int u = Math.Max(0, x - 1); u <= Math.Min(_across - 1, x + 1); u++)
            {
                int cell = cells[v * _across + u];
                if (cell < low) low = cell;
                if (cell > high) high = cell;
            }
        }
        return (low, high);
    }
}
