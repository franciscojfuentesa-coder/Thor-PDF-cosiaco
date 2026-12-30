using System.Globalization;

namespace ThorPdf.Core.Comparison;

/// <summary>Un renglón que se repite arriba o abajo de las páginas: encabezado, pie o numeración.</summary>
/// <param name="Text">Como se ve la primera vez.</param>
/// <param name="Pattern">Igual en todas las páginas: el número de página va como una marca.</param>
/// <param name="Places">En qué páginas está, y sus palabras en <see cref="ComparedText.RunningWords"/>.</param>
public sealed record RunningLine(string Text, string Pattern, bool Top, float Y, IReadOnlyList<(int Page, WordSpan Span)> Places);

/// <summary>
/// Encuentra los encabezados y pies. En el PDF están en medio del texto que sigue de una página a otra: si un párrafo nuevo corre el texto, el pie queda entre otras dos frases y
/// parecería cambiado en cada página. Por eso se comparan aparte. Se reconocen por lo único que los distingue: se repiten en el mismo lugar.
/// </summary>
internal static class RunningText
{
    /// <summary>Parte de la hoja, arriba y abajo, en la que puede haber un encabezado o un pie.</summary>
    internal const float Margin = 0.15f;

    /// <summary>Diferencia de altura entre dos renglones que ocupan el mismo lugar.</summary>
    internal const float SamePlace = 0.006f;
    private const int LinesPerEdge = 3, MostNumbers = 4;

    /// <summary>Un renglón de los bordes de una página, con las posiciones de sus palabras.</summary>
    internal sealed record Candidate(int Page, bool Top, float Y, string Text, int[] Words);

    /// <summary>Los renglones de los bordes de una página: hasta tres arriba y tres abajo.</summary>
    internal static IEnumerable<Candidate> Edges(int page, List<(int Index, string Text, float X, float Y, float Size)> words)
    {
        foreach (bool top in new[] { true, false })
        {
            var lines = new List<List<(int Index, string Text, float X, float Y, float Size)>>();
            foreach (var word in words.Where(w => top ? w.Y < Margin : w.Y > 1 - Margin).OrderBy(w => w.Y))
            {
                if (lines.Count > 0 && word.Y - lines[^1][^1].Y <= 0.45f * Math.Max(word.Size, lines[^1][^1].Size)) lines[^1].Add(word);
                else lines.Add([word]);
            }
            foreach (var line in top ? lines.Take(LinesPerEdge) : lines.TakeLast(LinesPerEdge))
            {
                line.Sort(static (a, b) => a.X.CompareTo(b.X));
                yield return new Candidate(page, top, line[0].Y, string.Join(' ', line.Select(w => w.Text)), [.. line.Select(w => w.Index)]);
            }
        }
    }

    /// <summary>Los que se repiten. Un número que avanza con las páginas es la numeración; otro cualquiera, como un importe, es parte del texto.</summary>
    internal static List<(string Pattern, List<Candidate> Lines)> Repeated(List<Candidate> candidates, int pages)
    {
        int enough = pages <= 3 ? 2 : 3;
        var found = new Dictionary<(string, bool, int), List<Candidate>>();
        var keys = new List<(string, bool, int)>[candidates.Count];
        for (int i = 0; i < candidates.Count; i++)
        {
            keys[i] = [];
            var line = candidates[i];
            foreach (string pattern in Patterns(line.Text, line.Page + 1))
            {
                // El mismo lugar, con una tolerancia de medio centímetro: cada altura cae en dos franjas y sirve cualquiera.
                int band = (int)(line.Y * 60);
                foreach (int b in new[] { band, band + 1 })
                {
                    var key = (pattern, line.Top, b);
                    keys[i].Add(key);
                    if (!found.TryGetValue(key, out var list)) found[key] = list = [];
                    if (list.Count == 0 || list[^1].Page != line.Page) list.Add(line);
                }
            }
        }
        var alone = new List<Candidate>();
        var chosen = new Dictionary<(string, bool), List<Candidate>>();
        for (int i = 0; i < candidates.Count; i++)
        {
            string? best = null;
            int most = enough - 1;
            // De la más literal a la que tiene más números de página: una sola marca de más solo si reúne más páginas.
            foreach (var key in keys[i])
            {
                if (found[key].Count > most) (best, most) = (key.Item1, found[key].Count);
            }
            if (best is null)
            {
                alone.Add(candidates[i]);
                continue;
            }
            if (!chosen.TryGetValue((best, candidates[i].Top), out var list)) chosen[(best, candidates[i].Top)] = list = [];
            list.Add(candidates[i]);
        }
        // «Resultado: rechazado» donde las demás páginas dicen «Resultado: aprobado»: es el mismo renglón, con otro dato. Va con ellas, para poder decir qué cambió.
        foreach (var line in alone)
        {
            if (!chosen.Any(c => c.Key.Item2 == line.Top && Math.Abs(c.Value[0].Y - line.Y) < SamePlace && Alike(c.Value[0].Text, line.Text) && !c.Value.Exists(v => v.Page == line.Page))) continue;
            if (!chosen.TryGetValue((line.Text, line.Top), out var list)) chosen[(line.Text, line.Top)] = list = [];
            list.Add(line);
        }
        return [.. chosen.Select(c => (c.Key.Item1, c.Value))];
    }

    private static bool Alike(string x, string y)
    {
        string[] a = x.Split(' ');
        var b = y.Split(' ').ToList();
        int total = a.Length + b.Count;
        return 2 * a.Count(b.Remove) >= 0.5 * total;
    }

    /// <summary>El renglón tal cual y, si tiene números, cada manera de leerlos como número de página.</summary>
    private static IEnumerable<string> Patterns(string text, int page)
    {
        yield return text;
        var numbers = new List<(int At, int Length, int Value)>();
        for (int i = 0; i < text.Length; i++)
        {
            if (!char.IsAsciiDigit(text[i])) continue;
            int start = i;
            while (i < text.Length && char.IsAsciiDigit(text[i])) i++;
            if (i - start <= 5 && numbers.Count < MostNumbers) numbers.Add((start, i - start, int.Parse(text.AsSpan(start, i - start), CultureInfo.InvariantCulture)));
        }
        foreach (int which in Enumerable.Range(1, (1 << numbers.Count) - 1).OrderBy(int.PopCount))
        {
            var sb = new System.Text.StringBuilder();
            int at = 0;
            for (int n = 0; n < numbers.Count; n++)
            {
                if ((which & (1 << n)) == 0) continue;
                var (start, length, value) = numbers[n];
                sb.Append(text, at, start - at).Append(CultureInfo.InvariantCulture, $"\u0001{value - page}\u0002");
                at = start + length;
            }
            yield return sb.Append(text, at, text.Length - at).ToString();
        }
    }

    /// <summary>
    /// Dos renglones dicen lo mismo aunque el documento tenga otra cantidad de páginas («Página 3 de 20» y «Página 3 de 21») o la numeración empiece en otro lugar.
    /// </summary>
    internal static bool Same(string x, int xPages, string y, int yPages) => x == y || General(x, xPages) == General(y, yPages);

    private static string General(string pattern, int pages)
    {
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < pattern.Length;)
        {
            if (pattern[i] == '\u0001')
            {
                i = pattern.IndexOf('\u0002', i) + 1;
                sb.Append('\u0001');
                continue;
            }
            int start = i;
            while (i < pattern.Length && char.IsAsciiDigit(pattern[i])) i++;
            if (i == start)
            {
                // «Página 1 de 4» y «Página 1de 4»: como en el texto, la separación no es un cambio.
                if (pattern[i] != ' ') sb.Append(pattern[i]);
                i++;
            }
            else if (pattern.AsSpan(start, i - start).SequenceEqual(pages.ToString(CultureInfo.InvariantCulture))) sb.Append('\u0003');
            else sb.Append(pattern, start, i - start);
        }
        return sb.ToString();
    }
}
