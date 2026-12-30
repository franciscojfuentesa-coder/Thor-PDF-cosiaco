namespace ThorPdf.Core.Comparison;

/// <summary>
/// Mira si un lugar de una hoja se ve igual que otro de otra hoja. No suma las diferencias: una cifra cambiada dentro de un renglón casi no mueve la suma. Busca la mayor, en un cuadrito del
/// ancho de un trazo, letra por letra, después de igualar el papel, la tinta y el enfoque. Los límites salen de miles de palabras con un signo cambiado; <c>ZoneLookTests</c> los vuelve a medir.
/// </summary>
public static class ZoneLook
{
    /// <summary>Dónde quedó mejor puesto, en puntos de la imagen, y cuánto se aparta en su peor parte, de 0 a 255; 256 si en una de las dos es solo papel.</summary>
    public readonly record struct Fit(float Score, int Dx, int Dy)
    {
        /// <summary>De lo más claro a lo más oscuro que hay ahí, en la que menos tiene, de 0 a 255.</summary>
        internal int Contrast { get; init; }
    }

    /// <summary>Lado del cuadrito en que se busca la mayor diferencia: algo más que un trazo de letra chica.</summary>
    private const int Stroke = 3;

    /// <summary>Menos diferencia que esta entre lo más claro y lo más oscuro es papel liso.</summary>
    private const int Flat = 26;

    /// <summary>Lo que cada letra puede estar corrida por su cuenta: cada programa las coloca a su manera.</summary>
    private const int Loose = 1;

    /// <summary>Lo que se aparta un lugar con tinta de otro que es solo papel: más que cualquier otra diferencia.</summary>
    private const float Paper = 256;

    /// <param name="zone">El lugar en <paramref name="a"/>, en puntos de la imagen.</param>
    /// <param name="to">Dónde cae cada punto de ese lugar en <paramref name="b"/>.</param>
    /// <param name="reach">Cuánto puede estar corrido, en puntos de la imagen, hacia cada lado.</param>
    public static Fit Compare(SheetImage a, (int X0, int Y0, int X1, int Y1) zone, SheetImage b, in SheetFit to, int reach)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        // Con un borde alrededor: lo que cambió puede asomarse, como la cola de una coma.
        int x0 = Math.Max(0, zone.X0) - 2, y0 = Math.Max(0, zone.Y0) - 2, w = Math.Min(a.Width, zone.X1) + 2 - x0, h = Math.Min(a.Height, zone.Y1) + 2 - y0;
        if (w <= 4 || h <= 4) return new Fit(255, 0, 0);
        int[] p = new int[w * h];
        for (int y = 0, i = 0; y < h; y++) for (int x = 0; x < w; x++, i++) p[i] = a.LightAt(x0 + x, y0 + y);
        // Todo lo que se puede necesitar de la otra, ya puesto derecho, una sola vez.
        int margin = reach + Loose + 2;
        var wide = new Patch(w + 2 * margin, h + 2 * margin);
        for (int y = 0, i = 0; y < wide.H; y++) for (int x = 0; x < wide.W; x++, i++) wide.Light[i] = Sample(b, to, x0 + x - margin, y0 + y - margin);

        // Primero, dónde calza mejor en conjunto, del centro hacia afuera; con uno de cada cuatro puntos basta.
        var (dx, dy) = (0, 0);
        long least = long.MaxValue;
        for (int ring = 0; ring <= reach; ring++)
        {
            for (int v = -ring; v <= ring; v++)
            {
                for (int u = -ring; u <= ring; u += Math.Abs(v) == ring ? 1 : 2 * ring)
                {
                    long sum = 0;
                    for (int y = 0; y < h && sum < least; y += 2)
                    {
                        int from = (y + v + margin) * wide.W + u + margin, row = y * w;
                        for (int x = y >> 1 & 1; x < w; x += 2) sum += Math.Abs(p[row + x] - wide.Light[from + x]);
                    }
                    if (sum < least) (least, dx, dy) = (sum, u, v);
                }
            }
        }
        var (lowA, highA) = Range(p, 0, w, 0, h, w);
        var (lowB, highB) = Range(wide.Light, dx + margin, w, dy + margin, h, wide.W);
        bool flatA = highA - lowA < Flat, flatB = highB - lowB < Flat;
        if (flatA && flatB) return new Fit(Math.Abs((highA + lowA) / 2 - (highB + lowB) / 2), dx, dy);
        if (flatA || flatB) return new Fit(Paper, dx, dy);
        var near = new Patch(w, h) { Light = p };
        near.Stretch(lowA, highA);
        wide.Stretch(lowB, highB);

        // La más nítida se suaviza hasta que se parezca más a la otra: lo que queda ya no es el enfoque. Suavizar aclara los trazos, y por eso se vuelve a igualar la tinta.
        for (bool more = true, mine = true; more || mine; mine = !mine)
        {
            long now = Apart(near, wide, dx + margin, dy + margin);
            for (more = false; ;)
            {
                var soft = (mine ? near : wide).Softer();
                var (low, high) = mine ? Range(soft.Light, 0, w, 0, h, w) : Range(soft.Light, dx + margin, w, dy + margin, h, wide.W);
                if (high - low < 40) break;
                soft.Stretch(low, high);
                long then = mine ? Apart(soft, wide, dx + margin, dy + margin) : Apart(near, soft, dx + margin, dy + margin);
                if (then >= now) break;
                (now, more) = (then, true);
                if (mine) near = soft; else wide = soft;
            }
            if (!mine) break;
        }

        var (left, top, right, bottom) = WithoutRules(near, wide, dx + margin, dy + margin);
        if (right - left < 3 || bottom - top < 3) return new Fit(255, dx, dy);
        // Letra por letra, o casi: ventanas del alto del renglón, que se traslapan.
        int tile = Math.Clamp(bottom - top, 14, 48);
        float worst = 0;
        for (int from = left; ; from += tile * 2 / 3)
        {
            int until = Math.Min(right, from + tile);
            if (right - until < tile / 3) until = right;
            worst = Math.Max(worst, Window(near, wide, from, until, top, bottom, dx + margin, dy + margin));
            if (until == right) break;
        }
        return new Fit(worst, dx, dy) { Contrast = Math.Min(highA - lowA, highB - lowB) };
    }

    /// <summary>
    /// Lo mismo para un lugar grande, como una imagen: por pedazos del porte de una palabra, cada uno acomodado por su cuenta. Un pedazo con tinta en una sola de las dos no se cuenta: puede ser un borde
    /// que asoma, y si es más que eso, de lejos ya se ve (<see cref="SheetCells"/>).
    /// </summary>
    internal static float Largest(SheetImage a, (int X0, int Y0, int X1, int Y1) zone, SheetImage b, SheetFit to, int reach)
    {
        const int Wide = 160, High = 48;
        int across = Math.Max(1, (zone.X1 - zone.X0 + Wide / 2) / Wide), down = Math.Max(1, (zone.Y1 - zone.Y0 + High / 2) / High);
        float[] scores = new float[across * down];
        Parallel.For(0, scores.Length, new ParallelOptions { MaxDegreeOfParallelism = ScanReading.Hands }, i =>
        {
            (int y, int x) = Math.DivRem(i, across);
            int w = zone.X1 - zone.X0, h = zone.Y1 - zone.Y0;
            var part = (zone.X0 + w * x / across, zone.Y0 + h * y / down, zone.X0 + w * (x + 1) / across, zone.Y0 + h * (y + 1) / down);
            var look = Compare(a, part, b, to, reach);
            // En un fondo casi parejo, igualar la tinta agranda el grano: ahí cuenta la diferencia que de verdad se ve.
            scores[i] = look.Score == Paper ? 0 : look.Score * Math.Min(1, look.Contrast / 128f);
        });
        return scores.Max();
    }

    /// <summary>Un pedazo de página en la memoria.</summary>
    private sealed class Patch(int w, int h)
    {
        public int W => w;
        public int H => h;
        public int[] Light { get; init; } = new int[w * h];

        public void Stretch(int low, int high)
        {
            for (int i = 0; i < Light.Length; i++) Light[i] = Math.Clamp((Light[i] - low) * 255 / (high - low), 0, 255);
        }

        public Patch Softer()
        {
            var to = new Patch(w, h);
            for (int y = 0; y < h; y++)
            {
                int u = Math.Max(0, y - 1) * w, c = y * w, d = Math.Min(h - 1, y + 1) * w;
                for (int x = 0; x < w; x++)
                {
                    int l = Math.Max(0, x - 1), r = Math.Min(w - 1, x + 1);
                    to.Light[c + x] = (Light[u + l] + 2 * Light[u + x] + Light[u + r] + 2 * Light[c + l] + 4 * Light[c + x] + 2 * Light[c + r] + Light[d + l] + 2 * Light[d + x] + Light[d + r] + 8) >> 4;
                }
            }
            return to;
        }

        public float Between(float x, float y)
        {
            int u = Math.Clamp((int)MathF.Floor(x), 0, w - 2), v = Math.Clamp((int)MathF.Floor(y), 0, h - 2), at = v * w + u;
            float du = Math.Clamp(x - u, 0, 1), dv = Math.Clamp(y - v, 0, 1);
            return (Light[at] * (1 - du) + Light[at + 1] * du) * (1 - dv) + (Light[at + w] * (1 - du) + Light[at + w + 1] * du) * dv;
        }
    }

    private static int Sample(SheetImage b, in SheetFit to, int x, int y)
    {
        var (u, v) = to.Map(x, y);
        int u0 = (int)MathF.Floor(u), v0 = (int)MathF.Floor(v);
        float fu = u - u0, fv = v - v0;
        return (int)(b.LightAt(u0, v0) * (1 - fu) * (1 - fv) + b.LightAt(u0 + 1, v0) * fu * (1 - fv) + b.LightAt(u0, v0 + 1) * (1 - fu) * fv + b.LightAt(u0 + 1, v0 + 1) * fu * fv + 0.5f);
    }

    /// <summary>La tinta y el papel: lo más oscuro y lo más claro, sin contar unos pocos puntos sueltos.</summary>
    private static (int Low, int High) Range(int[] light, int x0, int w, int y0, int h, int stride)
    {
        Span<int> count = stackalloc int[256];
        count.Clear();
        for (int y = 0; y < h; y++) foreach (int l in light.AsSpan((y0 + y) * stride + x0, w)) count[l]++;
        int skip = w * h / 100, low = 0, high = 255;
        for (int seen = 0; low < 255 && (seen += count[low]) <= skip;) low++;
        for (int seen = 0; high > 0 && (seen += count[high]) <= skip;) high--;
        return (low, Math.Max(low, high));
    }

    private static long Apart(Patch p, Patch wide, int dx, int dy)
    {
        long sum = 0;
        for (int y = 0; y < p.H; y++)
        {
            int row = y * p.W, from = (y + dy) * wide.W + dx;
            for (int x = 0; x < p.W; x++) sum += Math.Abs(p.Light[row + x] - wide.Light[from + x]);
        }
        return sum;
    }

    /// <summary>La raya de un pie o el borde de una celda, que asoma por la orilla: no es parte de la palabra, y cada programa la dibuja de otro grosor.</summary>
    private static (int Left, int Top, int Right, int Bottom) WithoutRules(Patch p, Patch wide, int dx, int dy)
    {
        int top = 0, bottom = p.H;
        if (p.W >= 24)
        {
            for (int y = 0; y < p.H / 4; y++) if (Row(y)) top = y + 2;
            for (int y = p.H - 1; y >= p.H - p.H / 5; y--) if (Row(y)) bottom = y - 1;
        }
        if (p.H >= 16)
        {
            // La que separa dos celdas puede quedar en medio, si el OCR juntó lo que hay a los lados. Una letra no llega hasta arriba y hasta abajo del borde que se dejó alrededor.
            for (int x = 0; x < p.W; x++)
            {
                if (!Column(x)) continue;
                for (int c = Math.Max(0, x - 2); c <= Math.Min(p.W - 1, x + 2); c++)
                {
                    for (int y = 0; y < p.H; y++) p.Light[y * p.W + c] = wide.Light[(y + dy) * wide.W + c + dx] = 255;
                }
            }
        }
        return (0, top, p.W, bottom);

        bool Row(int y)
        {
            int a = 0, b = 0;
            for (int x = 0; x < p.W; x++)
            {
                if (p.Light[y * p.W + x] < 170) a++;
                if (wide.Light[(y + dy) * wide.W + x + dx] < 170) b++;
            }
            return a > p.W * 0.92 || b > p.W * 0.92;
        }
        bool Column(int x)
        {
            int a = 0, b = 0;
            for (int y = 0; y < p.H; y++)
            {
                if (p.Light[y * p.W + x] < 170) a++;
                if (wide.Light[(y + dy) * wide.W + x + dx] < 170) b++;
            }
            return a > p.H * 0.98 || b > p.H * 0.98;
        }
    }

    /// <summary>Una letra o dos: se acomoda por su cuenta y se busca dónde más se aparta.</summary>
    private static float Window(Patch p, Patch wide, int left, int right, int top, int bottom, int dx, int dy)
    {
        int w = right - left, h = bottom - top;
        int[] mine = new int[w * h], other = new int[w * h];
        for (int y = 0; y < h; y++) Array.Copy(p.Light, (top + y) * p.W + left, mine, y * w, w);
        float least = float.MaxValue, bx = 0, by = 0;
        for (int v = -Loose; v <= Loose; v++) for (int u = -Loose; u <= Loose; u++) Try(u, v);
        var (cx, cy) = (bx, by);
        for (int v = -2; v <= 2; v++) for (int u = -2; u <= 2; u++) if ((u | v) != 0) Try(cx + u / 4f, cy + v / 4f);
        for (int y = 0, i = 0; y < h; y++) for (int x = 0; x < w; x++, i++) other[i] = (int)(wide.Between(left + x + dx + bx, top + y + dy + by) + 0.5f);
        return Math.Max(Worst(mine, other, w, h), Worst(other, mine, w, h));

        void Try(float u, float v)
        {
            float sum = 0;
            for (int y = 0; y < h && sum < least; y++)
            {
                int row = y * w;
                for (int x = y & 1; x < w; x += 2) sum += Math.Abs(mine[row + x] - wide.Between(left + x + dx + u, top + y + dy + v));
            }
            if (sum < least) (least, bx, by) = (sum, u, v);
        }
    }

    /// <summary>Cuánto se sale <paramref name="p"/> de lo que hay alrededor del mismo punto en <paramref name="q"/>, en el cuadrito donde más se sale.</summary>
    private static float Worst(int[] p, int[] q, int w, int h)
    {
        int[] sums = new int[(w + 1) * (h + 1)];
        for (int y = 0; y < h; y++)
        {
            int row = 0;
            for (int x = 0; x < w; x++)
            {
                int low = 255, high = 0, middle = q[y * w + x];
                for (int v = Math.Max(0, y - 1); v <= Math.Min(h - 1, y + 1); v++)
                {
                    for (int u = Math.Max(0, x - 1); u <= Math.Min(w - 1, x + 1); u++)
                    {
                        int l = q[v * w + u];
                        if (l < low) low = l;
                        if (l > high) high = l;
                    }
                }
                // Un cuarto de punto de holgura: con más, una «í» pasa por «i» y una coma por un punto; con menos, molesta el grano.
                (low, high) = ((low + 3 * middle) / 4, (high + 3 * middle) / 4);
                int here = p[y * w + x];
                row += here > high ? here - high : here < low ? low - here : 0;
                sums[(y + 1) * (w + 1) + x + 1] = sums[y * (w + 1) + x + 1] + row;
            }
        }
        int most = 0;
        for (int y = Stroke; y <= h; y++)
        {
            for (int x = Stroke; x <= w; x++)
            {
                int sum = sums[y * (w + 1) + x] - sums[(y - Stroke) * (w + 1) + x] - sums[y * (w + 1) + x - Stroke] + sums[(y - Stroke) * (w + 1) + x - Stroke];
                if (sum > most) most = sum;
            }
        }
        return most / (float)(Stroke * Stroke);
    }
}

/// <summary>Cómo pasar de un punto de una hoja al mismo punto de la otra: otro tamaño, otro margen y algo torcida.</summary>
public readonly record struct SheetFit(float A, float B, float Dx, float Dy)
{
    // Un giro y una escala: (x, y) → (A·x − B·y + Dx, B·x + A·y + Dy).
    public (float X, float Y) Map(float x, float y) => (A * x - B * y + Dx, B * x + A * y + Dy);

    public (float X, float Y) Back(float x, float y)
    {
        float d = A * A + B * B, u = x - Dx, v = y - Dy;
        return ((A * u + B * v) / d, (A * v - B * u) / d);
    }
}
