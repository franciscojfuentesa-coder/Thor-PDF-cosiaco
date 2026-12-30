namespace ThorPdf.Core.Comparison;

/// <summary>Cómo se mueven juntos los dos documentos.</summary>
public enum TogetherMode
{
    /// <summary>La misma página, a la misma altura.</summary>
    ByPage,

    /// <summary>El mismo contenido, aunque una hoja agregada o un párrafo nuevo lo haya corrido de página.</summary>
    ByContent,
}

/// <summary>
/// Qué lugar de un documento corresponde a cada lugar del otro. Se calcula de una vez con las palabras que siguen iguales, y solo con las del resultado que se muestra: el texto de una hoja escaneada se
/// rehace al mirarla, y sus palabras ya no son las que se leyeron primero. Buscar en unas con los números de las otras llevaba a decenas de páginas de distancia.
/// </summary>
public sealed class PlaceMap
{
    /// <summary>Palabras en el mismo renglón, y su lugar en el otro documento: <paramref name="To"/> es la página más la parte de ella.</summary>
    private readonly record struct Anchor(double Part, double To);

    /// <summary>De un documento al otro, por cada página de este.</summary>
    private sealed record Way(Anchor[][] Pages, int Here, int There, float[] HeightsHere, float[] HeightsThere);

    private readonly Way _fromOld, _fromNew;

    /// <summary>La manera que conviene si nadie eligió una: por página cuando cada hoja muestra lo mismo que la de su número, y por contenido cuando algo lo corrió.</summary>
    public TogetherMode Suggested { get; }

    /// <param name="oldHeights">El alto de cada página, en puntos.</param>
    public PlaceMap(ComparisonResult result, IReadOnlyList<float> oldHeights, IReadOnlyList<float> newHeights)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(oldHeights);
        ArgumentNullException.ThrowIfNull(newHeights);
        var (old, @new) = (new List<(double At, double To)>[oldHeights.Count], new List<(double At, double To)>[newHeights.Count]);
        foreach (var (a0, a1, b0, b1) in result.Kept)
        {
            for (int a = a0; a < a1; a++)
            {
                // El mismo tramo puede tener otra cantidad de palabras, si una se cortó al final de un renglón.
                int b = b0 + (int)((long)(a - a0) * (b1 - b0) / (a1 - a0));
                var (x, y) = (result.Old.Words[a], result.New.Words[b]);
                if (x.Page >= old.Length || y.Page >= @new.Length) continue;
                var (at, to) = (x.Y + x.H / 2.0, y.Y + y.H / 2.0);
                (old[x.Page] ??= []).Add((at, y.Page + to));
                (@new[y.Page] ??= []).Add((to, x.Page + at));
            }
        }
        int[] partner = [.. result.PagePartners], back = new int[newHeights.Count];
        Array.Fill(back, -1);
        for (int p = 0; p < partner.Length; p++) if (partner[p] >= 0 && partner[p] < back.Length) back[partner[p]] = p;
        foreach (var moved in result.Changes.Where(c => c.Kind == ChangeKind.PageMoved && c.OldPage >= 0 && c.NewPage >= 0))
        {
            // Una hoja que cambió de lugar no está entre lo que sigue en orden.
            (old[moved.OldPage], @new[moved.NewPage]) = (null!, null!);
            (partner[moved.OldPage], back[moved.NewPage]) = (moved.NewPage, moved.OldPage);
        }
        _fromOld = new Way(Anchors(old, partner), oldHeights.Count, newHeights.Count, [.. oldHeights], [.. newHeights]);
        _fromNew = new Way(Anchors(@new, back), newHeights.Count, oldHeights.Count, [.. newHeights], [.. oldHeights]);
        Suggested = result.Unrelated || result.Kept.Count == 0 || Same(_fromOld) ? TogetherMode.ByPage : TogetherMode.ByContent;
    }

    /// <summary>El lugar del otro documento que va con este. Siempre es una página que existe.</summary>
    /// <param name="part">Parte de la página, de 0 a 1; un poco fuera, el espacio entre una hoja y otra.</param>
    public (int Page, double Part) Find(int page, double part, bool fromOld, TogetherMode mode)
    {
        var way = fromOld ? _fromOld : _fromNew;
        if (way.There == 0 || way.Here == 0) return (0, 0);
        page = Math.Clamp(page, 0, Math.Max(0, way.Here - 1));
        // Una página que el otro no tiene: su final.
        if (mode == TogetherMode.ByPage) return page < way.There ? (page, part) : (way.There - 1, 1);
        double to = Content(way, page, part);
        // El borde de abajo es de la hoja que termina ahí, y no de la que sigue: los dos cruzan a la vez el espacio que las separa.
        if (part >= 1 && to >= 1 && to == Math.Floor(to)) return ((int)to - 1, part);
        int there = (int)Math.Clamp(Math.Floor(to), 0, way.There - 1);
        return (there, Math.Clamp(to - there, 0, 1) + (part < 0 ? part : part > 1 ? part - 1 : 0));
    }

    private static double Content(Way way, int page, double part)
    {
        part = Math.Clamp(part, 0, 1);
        var here = way.Pages[page];
        if (here.Length == 0)
        {
            // Esta hoja no está en el otro: se queda donde termina la anterior que sí está.
            for (int p = page - 1; p >= 0; p--) if (way.Pages[p].Length > 0) return Content(way, p, 1);
            for (int p = page + 1; p < way.Here; p++) if (way.Pages[p].Length > 0) return Content(way, p, 0);
            return Math.Min(page + part, way.There);
        }
        int next = Array.FindIndex(here, a => a.Part >= part);
        if (next > 0)
        {
            var (from, to) = (here[next - 1], here[next]);
            return to.Part - from.Part < 1e-6 ? to.To : from.To + (to.To - from.To) * (part - from.Part) / (to.Part - from.Part);
        }
        // Antes del primer renglón o después del último: lo que falta se mide en puntos, porque las hojas pueden tener otro alto.
        var edge = next == 0 ? here[0] : here[^1];
        int there = (int)Math.Clamp(Math.Floor(edge.To), 0, way.There - 1);
        double far = edge.To + (part - edge.Part) * way.HeightsHere[page] / Math.Max(1, way.HeightsThere[there]);
        // Sin pasarse de lo que muestran las hojas vecinas.
        double low = 0, high = way.There;
        for (int p = page - 1; p >= 0 && low == 0; p--) if (way.Pages[p].Length > 0) low = Math.Min(way.Pages[p][^1].To, edge.To);
        for (int p = page + 1; p < way.Here && high == way.There; p++) if (way.Pages[p].Length > 0) high = Math.Max(way.Pages[p][0].To, edge.To);
        return Math.Clamp(far, low, high);
    }

    /// <summary>Un lugar por renglón, y los bordes de la hoja si las dos empiezan y terminan con lo mismo.</summary>
    private static Anchor[][] Anchors(List<(double At, double To)>?[] pairs, int[] partner)
    {
        var pages = new Anchor[pairs.Length][];
        for (int p = 0; p < pairs.Length; p++)
        {
            int there = p < partner.Length ? partner[p] : -1;
            var lines = Lines(pairs[p], there);
            if (there >= 0)
            {
                bool top = lines.Count == 0 || Near(lines[0]), bottom = lines.Count == 0 || Near(lines[^1]);
                if (top) lines.Insert(0, new Anchor(0, there));
                if (bottom) lines.Add(new Anchor(1, there + 1));
                bool Near(Anchor line) => Math.Abs(line.To - there - line.Part) < 0.06;
            }
            pages[p] = [.. lines];
        }
        // Donde el texto pasa de una hoja a otra en lugares distintos, el final de una y el comienzo de la que sigue son el mismo punto.
        for (int p = 0; p + 1 < pages.Length; p++)
        {
            if (pages[p] is not [.., var last] || pages[p + 1] is not [var first, ..] || (last.Part >= 1 && first.Part <= 0) || first.To < last.To || first.To - last.To > 1) continue;
            double blank = 1 - last.Part + first.Part, between = last.To + (first.To - last.To) * (1 - last.Part) / blank;
            if (last.Part < 1) pages[p] = [.. pages[p], new Anchor(1, between)];
            if (first.Part > 0) pages[p + 1] = [new Anchor(0, between), .. pages[p + 1]];
        }
        return pages;
    }

    private static List<Anchor> Lines(List<(double At, double To)>? words, int partner)
    {
        if (words is null) return [];
        words.Sort();
        var lines = new List<(Anchor Line, int Words)>();
        for (int i = 0; i < words.Count;)
        {
            int from = i;
            // Las letras altas y las bajas del mismo renglón no tienen el mismo centro.
            while (i < words.Count && words[i].At - words[from].At < 0.008) i++;
            double[] to = [.. words.Skip(from).Take(i - from).Select(w => w.To).Order()];
            lines.Add((new Anchor(words[from + (i - from) / 2].At, to[to.Length / 2]), i - from));
        }
        return Rising(WithoutStrays(lines, words.Count, partner));
    }

    /// <summary>
    /// Quita los renglones sueltos que apuntan a otra parte: en un programa o una tabla hay muchas palabras repetidas, y una sola que se empareje con la de la hoja siguiente movía la vista media página.
    /// Un párrafo que de verdad pasó a otra hoja tiene más palabras que eso.
    /// </summary>
    private static List<Anchor> WithoutStrays(List<(Anchor Line, int Words)> lines, int all, int partner)
    {
        const int Enough = 6;
        double least = Math.Min(Enough, all * 0.15);
        var kept = new List<Anchor>();
        for (int i = 0; i < lines.Count;)
        {
            int from = i, words = 0;
            do words += lines[i++].Words;
            while (i < lines.Count && Math.Abs(Off(lines[i].Line) - Off(lines[i - 1].Line)) < 0.02);
            bool elsewhere = partner >= 0 && Math.Floor(lines[from].Line.To) != partner;
            if (words >= (elsewhere ? Enough : least)) kept.AddRange(lines.Skip(from).Take(i - from).Select(l => l.Line));
        }
        return kept;

        static double Off(Anchor line) => line.To - line.Part;
    }

    /// <summary>La mayor cantidad de renglones que avanzan en los dos: con columnas o una tabla, alguno puede quedar cruzado, y no se debe retroceder al bajar.</summary>
    private static List<Anchor> Rising(List<Anchor> lines)
    {
        var last = new List<int>();
        int[] previous = new int[lines.Count];
        for (int i = 0; i < lines.Count; i++)
        {
            int low = 0, high = last.Count;
            while (low < high)
            {
                int middle = (low + high) / 2;
                if (lines[last[middle]].To <= lines[i].To) low = middle + 1; else high = middle;
            }
            previous[i] = low > 0 ? last[low - 1] : -1;
            if (low == last.Count) last.Add(i); else last[low] = i;
        }
        var kept = new List<Anchor>();
        for (int i = last.Count > 0 ? last[^1] : -1; i >= 0; i = previous[i]) kept.Add(lines[i]);
        kept.Reverse();
        return kept;
    }

    private static bool Same(Way way)
    {
        if (way.Here != way.There) return false;
        int off = 0, looked = 0;
        for (int p = 0; p < way.Here; p++)
        {
            foreach (double part in new[] { 0.15, 0.5, 0.85 })
            {
                looked++;
                if (Math.Abs(Content(way, p, part) - p - part) > 0.08) off++;
            }
        }
        return off <= looked * 0.05;
    }
}
