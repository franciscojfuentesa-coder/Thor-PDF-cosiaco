using ThorPdf.Core.Conversion;
using ThorPdf.Core.Ipc;

namespace ThorPdf.Core.Comparison;

[Flags]
public enum ComparedWordFlags : byte
{
    None = 0,

    /// <summary>Termina en un guion al final de un renglón: puede ser parte de la palabra o solo un corte.</summary>
    Broken = 1,

    /// <summary>Empieza un párrafo.</summary>
    Paragraph = 2,

    /// <summary>Es la primera de su página.</summary>
    Page = 4,
}

/// <summary>Una palabra y su lugar: <paramref name="X"/>, <paramref name="Y"/>, <paramref name="W"/> y <paramref name="H"/> van de 0 a 1 dentro de la página.</summary>
public readonly record struct ComparedWord(string Text, int Page, float X, float Y, float W, float H, ComparedWordFlags Flags);

/// <summary>
/// El texto de un documento, de corrido y en orden de lectura, con el lugar de cada palabra. Es lo que se ve: lo tapado o invisible no se compara, pero se cuenta para poder decirlo.
/// </summary>
public sealed class ComparedText
{
    /// <summary>Palabras que se guardan de un documento, como máximo. Un libro de 2.000 páginas tiene unas 800.000.</summary>
    public const int MaxWords = 2_000_000;

    private readonly List<ComparedWord> _words = [];
    private readonly List<int> _starts = [];
    private readonly List<int> _silent = [];
    private readonly Dictionary<string, string> _known = new(StringComparer.Ordinal);

    public IReadOnlyList<ComparedWord> Words => _words;

    public int PageCount => _starts.Count;

    /// <summary>Páginas con algo dibujado pero sin texto, como un escaneo: no se pueden comparar. Desde 0.</summary>
    public IReadOnlyList<int> PagesWithoutText => _silent;

    /// <summary>Páginas cuyo texto viene de un reconocimiento (OCR): puede tener errores que parecen cambios.</summary>
    public int RecognizedPages { get; private set; }

    /// <summary>Palabras que están en el archivo pero no se ven.</summary>
    public int Hidden { get; private set; }

    /// <summary>Alguna página, o el documento, tenía más texto del que se lee.</summary>
    public bool Truncated { get; private set; }

    /// <summary>Primera palabra de una página, y la que sigue a su última.</summary>
    public (int Start, int End) PageRange(int page) => (_starts[page], page + 1 < _starts.Count ? _starts[page + 1] : _words.Count);

    /// <summary>Agrega la página que sigue.</summary>
    public void Add(PageContent content)
    {
        ArgumentNullException.ThrowIfNull(content);
        int page = _starts.Count;
        _starts.Add(_words.Count);
        Truncated |= content.Truncated;
        var model = PageReader.Read(content, page);
        Hidden += model.Covered;
        if (model.Kind == PageKind.Recognized) RecognizedPages++;
        if (_words.Count >= MaxWords)
        {
            Truncated = true;
            return;
        }
        bool any = false;
        foreach (var group in Order(content, model)) any |= AddGroup(content, page, group);
        if (!any && model.Kind != PageKind.Blank) _silent.Add(page);
    }

    private bool AddGroup(PageContent content, int page, List<ContentWord> group)
    {
        bool first = true, added = false;
        ContentWord? last = null;
        for (int i = 0; i < group.Count && _words.Count < MaxWords; i++)
        {
            var word = group[i];
            string text = word.Text;
            var (x0, y0, x1, y1) = (word.X0, word.Y0, word.X1, word.Y1);
            // Una palabra partida solo porque cambió su aspecto, como media en negrita, sigue siendo una.
            while (i + 1 < group.Count && group[i + 1].Joined && SameLine(group[i], group[i + 1]))
            {
                var next = group[++i];
                text += next.Text;
                (x0, y0, x1, y1) = (Math.Min(x0, next.X0), Math.Min(y0, next.Y0), Math.Max(x1, next.X1), Math.Max(y1, next.Y1));
            }
            text = Plain(text);
            if (text.Length == 0) continue;
            var flags = ComparedWordFlags.None;
            if (_words.Count == _starts[page]) flags |= ComparedWordFlags.Page;
            if (first) flags |= ComparedWordFlags.Paragraph;
            // El corte puede quedar entre dos columnas o dos páginas: se mira la palabra anterior, esté donde esté.
            if (_words.Count > 0 && (first || !SameLine(last!, word)) && _words[^1] is { Text: [_, .., '-'] } cut) _words[^1] = cut with { Flags = cut.Flags | ComparedWordFlags.Broken };
            last = group[i];
            _words.Add(new ComparedWord(Once(text), page, x0 / content.Width, y0 / content.Height, (x1 - x0) / content.Width, (y1 - y0) / content.Height, flags));
            (first, added) = (false, true);
        }
        return added;
    }

    /// <summary>Las palabras de cada párrafo, en el orden en que se leen. Lo que quedó fuera de los párrafos, como el texto girado, va al final.</summary>
    private static List<List<ContentWord>> Order(PageContent content, PageModel model)
    {
        var blocks = PageModel.Walk(model.Blocks).OfType<ParagraphBlock>().ToList();
        var groups = new List<ContentWord>[blocks.Count];
        var rest = new List<ContentWord>();
        bool recognized = model.Kind == PageKind.Recognized;
        int near = 0;
        foreach (var word in content.Words)
        {
            if (word.Unseen && !recognized) continue;
            float x = (word.X0 + word.X1) / 2, y = word.Baseline - 0.3f * word.Size;
            int at = word.Angle == 0 ? Find(blocks, x, y, near) : -1;
            if (at < 0) rest.Add(word);
            else (groups[at] ??= []).Add(word);
            if (at >= 0) near = at;
        }
        var result = new List<List<ContentWord>>();
        foreach (var group in groups)
        {
            if (group is null) continue;
            result.Add(ByLines(group));
        }
        foreach (var turned in rest.GroupBy(w => w.Angle).OrderBy(g => g.Key)) result.Add(turned.Key == 0 ? ByLines([.. turned]) : [.. turned]);
        return result;
    }

    private static int Find(List<ParagraphBlock> blocks, float x, float y, int near)
    {
        int best = -1;
        float smallest = float.MaxValue;
        // Las palabras vienen casi en orden: primero, el párrafo de la anterior. Solo se acepta si ningún otro más chico la contiene.
        for (int i = 0; i < blocks.Count; i++)
        {
            var box = blocks[i].Box;
            if (!box.Has(x, y)) continue;
            float area = i == near ? box.Area * 0.99f : box.Area;
            if (area >= smallest) continue;
            (best, smallest) = (i, area);
        }
        return best;
    }

    private static bool SameLine(ContentWord a, ContentWord b) => Math.Abs(a.Baseline - b.Baseline) <= 0.45f * Math.Max(a.Size, b.Size);

    private static List<ContentWord> ByLines(List<ContentWord> words)
    {
        // Ordenar de a pares «misma línea» no sirve: con letras voladas no es una relación estable. Se arman las líneas de arriba abajo.
        var sorted = words.Select((w, i) => (Word: w, At: i)).OrderBy(p => p.Word.Baseline).ThenBy(p => p.At).ToList();
        var result = new List<ContentWord>(words.Count);
        for (int i = 0; i < sorted.Count;)
        {
            int j = i + 1;
            while (j < sorted.Count && SameLine(sorted[j - 1].Word, sorted[j].Word) && sorted[j].Word.Baseline - sorted[i].Word.Baseline <= 0.8f * sorted[i].Word.Size) j++;
            result.AddRange(sorted[i..j].OrderBy(p => p.Word.X0).ThenBy(p => p.At).Select(p => p.Word));
            i = j;
        }
        return result;
    }

    /// <summary>
    /// La misma palabra escrita de otra manera por otro programa: las tildes, en una pieza; las letras ligadas, separadas; sin guiones invisibles. Nada que cambie lo que se lee: un
    /// «²» sigue siendo distinto de un «2».
    /// </summary>
    internal static string Plain(string text)
    {
        bool plain = true;
        foreach (char c in text) plain &= c < 0x80 && c > 0x20;
        if (plain) return text;
        var sb = new System.Text.StringBuilder(text.Length + 4);
        foreach (char c in text)
        {
            _ = c switch
            {
                '\uFB00' => sb.Append("ff"),
                '\uFB01' => sb.Append("fi"),
                '\uFB02' => sb.Append("fl"),
                '\uFB03' => sb.Append("ffi"),
                '\uFB04' => sb.Append("ffl"),
                '\uFB05' or '\uFB06' => sb.Append("st"),
                '\u00AD' or '\u200B' or '\u200C' or '\u200D' or '\u2060' or '\uFEFF' => sb,
                '\u2010' or '\u2011' => sb.Append('-'),
                _ when char.IsWhiteSpace(c) || char.IsControl(c) => sb,
                _ => sb.Append(c),
            };
        }
        string clean = sb.ToString();
        try
        {
            return clean.IsNormalized() ? clean : clean.Normalize();
        }
        catch (ArgumentException)
        {
            return clean; // un PDF dañado puede traer medias letras
        }
    }

    /// <summary>Una sola copia de cada palabra: en un libro se repiten cientos de miles de veces.</summary>
    private string Once(string text)
    {
        if (_known.TryGetValue(text, out string? known)) return known;
        _known[text] = text;
        return text;
    }
}
