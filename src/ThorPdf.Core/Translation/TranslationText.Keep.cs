using System.Text;
using System.Text.RegularExpressions;

namespace ThorPdf.Core.Translation;

/// <summary>
/// Lo que el traductor no debe cambiar: correos, enlaces, códigos, RUT y cifras. Primero se traduce tal cual, porque así las frases quedan mejor y casi siempre salen bien. Solo si algo cambió se
/// traduce esa frase otra vez con un número en su lugar, que el traductor respeta, y después se repone. Si tampoco sirve, se traduce lo de antes y lo de después por separado: la frase puede quedar
/// menos fluida, pero el dato es el del original.
/// </summary>
public static partial class TranslationText
{
    /// <summary>Un RUT, o letras mayúsculas con cifras: «F-00123», «AES-256». Dos caracteres no bastan: «A4» y «Q1» son palabras corrientes.</summary>
    [GeneratedRegex(@"(?<![\w.,-])(?:\d{1,2}(?:\.\d{3}){2}-[\dkK]|\d{7,8}-[\dkK]|(?=[\w/-]{3})[A-Z]{1,8}[-/_]?\d[\dA-Z]*(?:[-/_][\dA-Z]+)*)(?![\w-])")]
    private static partial Regex Code();

    /// <summary>Dos palabras seguidas con mayúscula: un nombre y su apellido, casi siempre.</summary>
    [GeneratedRegex(@"(?<!\w)(\p{Lu}\p{Ll}{3,}) (?=(\p{Lu}\p{Ll}{3,})(?!\w))")]
    private static partial Regex Named();

    private readonly record struct Kept(int Start, int Length, bool Exact);

    /// <summary>Cómo se marca el lugar de un dato: un número corriente y, si no, uno con aspecto de código.</summary>
    private static readonly string[] Marks = ["{0}", "X{0}"];

    private static string Trimmed(string address) => address.TrimEnd('.', ',', ';', ':', '!', '?');

    /// <summary>Todo lo que tiene que quedar igual, en orden y sin superponerse.</summary>
    private static List<Kept> Keep(string source)
    {
        var kept = new List<Kept>();
        foreach (Match m in Address().Matches(source)) kept.Add(new Kept(m.Index, Trimmed(m.Value).Length, true));
        foreach (Match m in Code().Matches(source)) Add(m, true);
        foreach (Match m in Number().Matches(source))
        {
            if (m.Value.Count(char.IsAsciiDigit) > 1) Add(m, false);
        }
        kept.Sort((a, b) => a.Start.CompareTo(b.Start));
        return kept;

        void Add(Match m, bool exact)
        {
            if (!kept.Any(k => m.Index < k.Start + k.Length && k.Start < m.Index + m.Length)) kept.Add(new Kept(m.Index, m.Length, exact));
        }
    }

    /// <summary>Lo que ya no está. De una cifra importan sus dígitos: los puntos y las comas cambian entre idiomas.</summary>
    private static List<Kept> Lost(string source, string target, List<Kept> kept)
    {
        var lost = new List<Kept>();
        string rest = target;
        foreach (var k in kept.Where(k => k.Exact).OrderByDescending(k => k.Length))
        {
            string text = source.Substring(k.Start, k.Length);
            int at = rest.IndexOf(text, StringComparison.Ordinal);
            if (at < 0) lost.Add(k);
            else rest = string.Concat(rest.AsSpan(0, at), "\u0001", rest.AsSpan(at + text.Length)); // cada uno cuenta una vez
        }
        var digits = Number().Matches(rest).GroupBy(m => Digits(m.Value)).ToDictionary(g => g.Key, g => g.Count());
        foreach (var k in kept.Where(k => !k.Exact))
        {
            string wanted = Digits(source.Substring(k.Start, k.Length));
            if (digits.GetValueOrDefault(wanted) > 0) digits[wanted]--;
            else lost.Add(k);
        }
        lost.Sort((a, b) => a.Start.CompareTo(b.Start));
        return lost;
    }

    private static string Digits(string s) => string.Concat(s.Where(char.IsAsciiDigit));

    /// <summary>Si algo cambió, la frase otra vez, ahora sin que el traductor lo vea.</summary>
    private static async Task<string> RestoreAsync(string source, string target, Func<string, Task<string>> translate, CancellationToken ct)
    {
        var kept = Keep(source);
        var lost = Lost(source, target, kept);
        if (lost.Count == 0) return Names(source, target);
        foreach (string mark in Marks)
        {
            ct.ThrowIfCancellationRequested();
            if (await MarkedAsync(source, lost, mark, translate).ConfigureAwait(false) is { } marked && Lost(source, marked, kept).Count == 0) return Names(source, marked);
        }
        foreach (var around in new[] { lost, kept })
        {
            ct.ThrowIfCancellationRequested();
            string parted = await PartedAsync(source, around, translate).ConfigureAwait(false);
            if (Lost(source, parted, kept).Count == 0 || around == kept) return Names(source, parted);
        }
        return target;
    }

    private static async Task<string?> MarkedAsync(string source, List<Kept> hidden, string mark, Func<string, Task<string>> translate)
    {
        var numbers = new List<int>();
        for (int n = 701; numbers.Count < hidden.Count; n++)
        {
            if (n > 999) return null;
            if (!source.Contains(n.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)) numbers.Add(n);
        }
        string[] marks = [.. numbers.Select(n => string.Format(System.Globalization.CultureInfo.InvariantCulture, mark, n))];
        string result = Flat(await translate(Replace(source, hidden, marks)).ConfigureAwait(false));
        for (int i = 0; i < hidden.Count; i++)
        {
            var found = Regex.Matches(result, $@"(?<![\w]){Regex.Escape(marks[i])}(?![\w])");
            if (found.Count != 1) return null;
            result = string.Concat(result.AsSpan(0, found[0].Index), $"\u0001{i}\u0002", result.AsSpan(found[0].Index + found[0].Length));
        }
        for (int i = 0; i < hidden.Count; i++) result = result.Replace($"\u0001{i}\u0002", source.Substring(hidden[i].Start, hidden[i].Length), StringComparison.Ordinal);
        return result;
    }

    private static string Replace(string source, List<Kept> hidden, string[] marks)
    {
        var sb = new StringBuilder();
        int from = 0;
        for (int i = 0; i < hidden.Count; i++)
        {
            sb.Append(source, from, hidden[i].Start - from).Append(marks[i]);
            from = hidden[i].Start + hidden[i].Length;
        }
        return sb.Append(source, from, source.Length - from).ToString();
    }

    /// <summary>Traduce lo que hay entre los datos, y ellos quedan en su lugar.</summary>
    private static async Task<string> PartedAsync(string source, List<Kept> fixedParts, Func<string, Task<string>> translate)
    {
        var sb = new StringBuilder();
        int from = 0;
        foreach (var k in fixedParts)
        {
            await Between(source[from..k.Start]).ConfigureAwait(false);
            sb.Append(source, k.Start, k.Length);
            from = k.Start + k.Length;
        }
        await Between(source[from..]).ConfigureAwait(false);
        return sb.ToString();

        async Task Between(string part)
        {
            string core = part.Trim();
            if (!HasWords(core))
            {
                sb.Append(part);
                return;
            }
            int before = part.Length - part.TrimStart().Length;
            sb.Append(part, 0, before);
            // La puntuación de los bordes no se traduce: suelta, el traductor a veces la quita o la repite.
            int start = 0, end = core.Length;
            while (start < end && !char.IsLetterOrDigit(core[start])) start++;
            while (end > start && !char.IsLetterOrDigit(core[end - 1])) end--;
            string said = Flat(await translate(core[start..end]).ConfigureAwait(false)).TrimEnd('.');
            // Un trozo del medio de la frase no empieza con mayúscula.
            if (sb.ToString().Trim().Length > 0 && char.IsLower(core[start]) && said.Length > 1 && char.IsUpper(said[0]) && !char.IsUpper(said[1])) said = char.ToLowerInvariant(said[0]) + said[1..];
            sb.Append(core, 0, start).Append(said).Append(core, end, core.Length - end).Append(part, before + core.Length, part.Length - before - core.Length);
        }
    }

    private static string Flat(string s) => string.Join(' ', s.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));

    /// <summary>
    /// Un nombre que salió con una o dos letras cambiadas («Matlede Araneda») vuelve a ser el del original. Solo si al lado sigue su apellido, o su nombre, intacto: sin eso, un parecido puede ser una
    /// traducción de verdad, como «Abril» y «April».
    /// </summary>
    private static string Names(string source, string target)
    {
        foreach (Match m in Named().Matches(source))
        {
            string first = m.Groups[1].Value, last = m.Groups[2].Value;
            if (target.Contains($"{first} {last}", StringComparison.Ordinal)) continue;
            foreach (Match said in Named().Matches(target))
            {
                string a = said.Groups[1].Value, b = said.Groups[2].Value;
                bool misspelled = b == last ? Near(first, a) : a == first && Near(last, b);
                if (!misspelled) continue;
                target = string.Concat(target.AsSpan(0, said.Index), $"{first} {last}", target.AsSpan(said.Groups[2].Index + b.Length));
                break;
            }
        }
        return target;
    }

    private static bool Near(string a, string b)
    {
        if (a[0] != b[0] || Math.Abs(a.Length - b.Length) > 2) return false;
        var row = Enumerable.Range(0, b.Length + 1).ToArray();
        for (int i = 1; i <= a.Length; i++)
        {
            int corner = row[0];
            row[0] = i;
            for (int j = 1; j <= b.Length; j++)
            {
                int above = row[j];
                row[j] = Math.Min(Math.Min(row[j], row[j - 1]) + 1, corner + (a[i - 1] == b[j - 1] ? 0 : 1));
                corner = above;
            }
        }
        return row[^1] is > 0 and <= 2;
    }
}
