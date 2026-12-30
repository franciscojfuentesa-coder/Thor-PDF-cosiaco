using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace ThorPdf.Core.Pdf;

/// <summary>Una letra ya elegida de una fuente: su dibujo, el texto que representa y cuánto avanza, en las unidades de la hoja.</summary>
/// <param name="Text">Vacío si es parte del dibujo de la letra anterior: al copiar no agrega nada visible.</param>
public readonly record struct PdfGlyph(ushort Glyph, string Text, double Advance, double Dx = 0, double Dy = 0);

/// <summary>Una fuente TrueType para incrustar. Las medidas van en milésimas del tamaño de la letra.</summary>
/// <param name="Program">El archivo, que puede traer solo las letras usadas mientras conserve su numeración.</param>
/// <param name="Width">Cuánto avanza cada dibujo.</param>
public sealed record PdfFont(string Name, Func<IReadOnlyCollection<ushort>, byte[]> Program, Func<ushort, int> Width, int Ascent, int Descent, int CapHeight, bool Bold, bool Italic);

/// <summary>
/// Escribe un PDF nuevo solo con texto y líneas, para los informes de THOR. No abre ni interpreta ninguno: solo agrega, y por eso no necesita al motor. El texto es texto, con sus fuentes
/// incrustadas: se busca, se copia y se ve igual en otro equipo. Las hojas se miden como en pantalla, con el origen arriba a la izquierda y 96 puntos por pulgada.
/// </summary>
public sealed class TextPdf(double width, double height, string title, string language)
{
    private const double Scale = 72.0 / 96;

    /// <summary>El primer número de letra que se usa: el 0 es «no existe».</summary>
    private const int FirstCode = 1;

    private sealed class Font(PdfFont source)
    {
        public PdfFont Source { get; } = source;

        // El mismo dibujo puede ser dos letras distintas (el espacio y el espacio duro): cada pareja tiene su número, y al copiar sale la que era.
        public Dictionary<(ushort Glyph, string Text), int> Codes { get; } = [];
        public List<(ushort Glyph, string Text)> Letters { get; } = [];

        public int Code(ushort glyph, string text)
        {
            if (Codes.TryGetValue((glyph, text), out int code)) return code;
            if (Letters.Count + FirstCode > ushort.MaxValue) return 0; // más de 65.000 letras distintas de una fuente: no hay fuente que las tenga
            Codes[(glyph, text)] = code = Letters.Count + FirstCode;
            Letters.Add((glyph, text));
            return code;
        }
    }

    private readonly List<byte[]> _pages = [];
    private readonly List<Font> _fonts = [];
    private readonly Dictionary<PdfFont, int> _known = [];
    private StringBuilder? _page;

    public int PageCount => _pages.Count + (_page is null ? 0 : 1);

    public void NewPage()
    {
        ClosePage();
        _page = new StringBuilder().Append(N(Scale)).Append(" 0 0 ").Append(N(Scale)).Append(" 0 0 cm\n");
    }

    private void ClosePage()
    {
        if (_page is null) return;
        _pages.Add(Deflate(Encoding.ASCII.GetBytes(_page.ToString())));
        _page = null;
    }

    /// <summary>Un renglón, o parte de él, que empieza en ese punto de su línea de base y avanza hacia la derecha.</summary>
    public void Text(PdfFont font, double size, double x, double y, IReadOnlyList<PdfGlyph> glyphs, int rgb = 0)
    {
        ArgumentNullException.ThrowIfNull(font);
        ArgumentNullException.ThrowIfNull(glyphs);
        var page = _page ?? throw new InvalidOperationException("Falta la hoja.");
        if (size <= 0 || glyphs.Count == 0) return;
        if (!_known.TryGetValue(font, out int index))
        {
            _known[font] = index = _fonts.Count;
            _fonts.Add(new Font(font));
        }
        var used = _fonts[index];
        page.Append("BT ");
        Color(page, rgb, "rg");
        page.Append("/F").Append(index).Append(' ').Append(N(size)).Append(" Tf ");
        bool open = false;
        double pen = x, shown = 0; // «shown»: dónde quedaría la siguiente letra si no se corrige
        foreach (var glyph in glyphs)
        {
            bool moved = glyph.Dx != 0 || glyph.Dy != 0;
            if (open && !moved)
            {
                double fix = (shown - pen) / size * 1000;
                if (Math.Abs(fix) >= 0.5) { page.Append('>').Append(N(fix)).Append('<'); shown = pen; }
            }
            else
            {
                if (open) page.Append(">] TJ ");
                page.Append("1 0 0 1 ").Append(N(pen + glyph.Dx)).Append(' ').Append(N(height - y + glyph.Dy)).Append(" Tm [<");
                (open, shown) = (true, pen + glyph.Dx);
            }
            page.Append(used.Code(glyph.Glyph, glyph.Text).ToString("X4", CultureInfo.InvariantCulture));
            shown += font.Width(glyph.Glyph) * size / 1000;
            pen += glyph.Advance;
            if (moved)
            {
                page.Append(">] TJ ");
                open = false;
            }
        }
        if (open) page.Append(">] TJ ");
        page.Append("ET\n");
    }

    /// <summary>Un rectángulo relleno; una línea es uno muy bajo.</summary>
    public void Fill(double x, double y, double w, double h, int rgb)
    {
        var page = _page ?? throw new InvalidOperationException("Falta la hoja.");
        Color(page, rgb, "rg");
        page.Append(N(x)).Append(' ').Append(N(height - y - h)).Append(' ').Append(N(w)).Append(' ').Append(N(h)).Append(" re f\n");
    }

    /// <summary>Una figura cerrada, con curvas: la letra de una fuente que no se deja incrustar se dibuja así.</summary>
    /// <param name="path">Pasos «m», «l», «c» y «h» con sus puntos.</param>
    public void Shape(IEnumerable<(char Step, double[] Points)> path, int rgb, bool evenOdd)
    {
        ArgumentNullException.ThrowIfNull(path);
        var page = _page ?? throw new InvalidOperationException("Falta la hoja.");
        Color(page, rgb, "rg");
        foreach (var (step, points) in path)
        {
            for (int i = 0; i + 1 < points.Length; i += 2) page.Append(N(points[i])).Append(' ').Append(N(height - points[i + 1])).Append(' ');
            page.Append(step).Append('\n');
        }
        page.Append(evenOdd ? "f*\n" : "f\n");
    }

    private static void Color(StringBuilder page, int rgb, string set)
    {
        for (int shift = 16; shift >= 0; shift -= 8) page.Append(N((rgb >> shift & 255) / 255.0)).Append(' ');
        page.Append(set).Append(' ');
    }

    public byte[] Build()
    {
        ClosePage();
        if (_pages.Count == 0) throw new InvalidOperationException("El documento no tiene hojas.");
        var file = new MemoryStream();
        var offsets = new List<long>();
        void Raw(string text) => file.Write(Encoding.Latin1.GetBytes(text));
        int Begin()
        {
            offsets.Add(file.Position);
            Raw($"{offsets.Count} 0 obj\n");
            return offsets.Count;
        }
        int Object(string body)
        {
            int number = Begin();
            Raw(body + "\nendobj\n");
            return number;
        }
        int Data(string entries, byte[] packed)
        {
            int number = Begin();
            Raw($"<< {entries}/Filter /FlateDecode /Length {packed.Length} >>\nstream\n");
            file.Write(packed);
            Raw("\nendstream\nendobj\n");
            return number;
        }

        Raw("%PDF-1.7\n%\u00e2\u00e3\u00cf\u00d3\n");
        // El 1 es el catálogo y el 2, el árbol de hojas: se escriben al final, cuando ya se conocen los demás.
        offsets.AddRange([0, 0]);
        var resources = new StringBuilder("<< /Font << ");
        for (int i = 0; i < _fonts.Count; i++) resources.Append(CultureInfo.InvariantCulture, $"/F{i} {WriteFont(_fonts[i], i, Object, Data)} 0 R ");
        int shared = Object(resources.Append(">> >>").ToString());
        var kids = new StringBuilder();
        foreach (byte[] content in _pages)
        {
            int data = Data("", content);
            int page = Object($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {N(width * Scale)} {N(height * Scale)}] /Resources {shared} 0 R /Contents {data} 0 R >>");
            kids.Append(page).Append(" 0 R ");
        }
        int info = Object($"<< /Title {Hex(title)} /Producer {Hex("THOR PDF")} >>");
        void At(int number, string body)
        {
            offsets[number - 1] = file.Position;
            Raw($"{number} 0 obj\n{body}\nendobj\n");
        }
        At(1, $"<< /Type /Catalog /Pages 2 0 R /Lang {Hex(language)} /ViewerPreferences << /DisplayDocTitle true >> >>");
        At(2, $"<< /Type /Pages /Count {_pages.Count} /Kids [{kids}] >>");
        long xref = file.Position;
        Raw($"xref\n0 {offsets.Count + 1}\n0000000000 65535 f \n");
        foreach (long offset in offsets) Raw($"{offset:D10} 00000 n \n");
        Raw($"trailer\n<< /Size {offsets.Count + 1} /Root 1 0 R /Info {info} 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return file.ToArray();
    }

    private static int WriteFont(Font font, int index, Func<string, int> write, Func<string, byte[], int> data)
    {
        var source = font.Source;
        byte[] program = source.Program([.. font.Letters.Select(l => l.Glyph).Distinct()]);
        // Seis letras delante del nombre dicen que la fuente no viene completa.
        string name = $"{(char)('A' + index / 676 % 26)}{(char)('A' + index / 26 % 26)}{(char)('A' + index % 26)}THR+" + string.Concat(source.Name.Where(char.IsAsciiLetterOrDigit).DefaultIfEmpty('F'));
        int packed = data($"/Length1 {program.Length} ", Deflate(program));
        int flags = 4 | (source.Italic ? 64 : 0) | (source.Bold ? 1 << 18 : 0);
        int descriptor = write($"<< /Type /FontDescriptor /FontName /{name} /Flags {flags} /FontBBox [-1000 {source.Descent} 3000 {source.Ascent}] /ItalicAngle {(source.Italic ? -12 : 0)} " +
            $"/Ascent {source.Ascent} /Descent {source.Descent} /CapHeight {source.CapHeight} /StemV {(source.Bold ? 140 : 80)} /FontFile2 {packed} 0 R >>");

        byte[] map = new byte[(font.Letters.Count + FirstCode) * 2];
        var widths = new StringBuilder();
        for (int i = 0; i < font.Letters.Count; i++)
        {
            ushort glyph = font.Letters[i].Glyph;
            (map[(i + FirstCode) * 2], map[(i + FirstCode) * 2 + 1]) = ((byte)(glyph >> 8), (byte)glyph);
            widths.Append(source.Width(glyph)).Append(' ');
        }
        int glyphs = data("", Deflate(map));
        int descendant = write($"<< /Type /Font /Subtype /CIDFontType2 /BaseFont /{name} /CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >> /FontDescriptor {descriptor} 0 R " +
            $"/DW 0 /W [{FirstCode} [{widths}]] /CIDToGIDMap {glyphs} 0 R >>");
        int unicode = data("", Deflate(Encoding.ASCII.GetBytes(ToUnicode(font))));
        return write($"<< /Type /Font /Subtype /Type0 /BaseFont /{name} /Encoding /Identity-H /DescendantFonts [{descendant} 0 R] /ToUnicode {unicode} 0 R >>");
    }

    private static string ToUnicode(Font font)
    {
        var text = new StringBuilder("/CIDInit /ProcSet findresource begin\n12 dict begin\nbegincmap\n/CIDSystemInfo << /Registry (Adobe) /Ordering (UCS) /Supplement 0 >> def\n" +
            "/CMapName /Adobe-Identity-UCS def\n/CMapType 2 def\n1 begincodespacerange\n<0000> <FFFF>\nendcodespacerange\n");
        var letters = font.Letters.Select((l, i) => (Code: i + FirstCode, l.Text)).ToList();
        foreach (var part in letters.Chunk(100)) // el formato no admite más por vez
        {
            text.Append(part.Length).Append(" beginbfchar\n");
            foreach (var (code, shown) in part)
            {
                text.Append('<').Append(code.ToString("X4", CultureInfo.InvariantCulture)).Append("> <").Append(Convert.ToHexString(Encoding.BigEndianUnicode.GetBytes(shown.Length > 0 ? shown : "\u200B"))).Append(">\n"); // sin texto, un lector inventaría una letra
            }
            text.Append("endbfchar\n");
        }
        return text.Append("endcmap\nCMapName currentdict /CMap defineresource pop\nend\nend\n").ToString();
    }

    private static byte[] Deflate(byte[] data)
    {
        var result = new MemoryStream();
        using (var zlib = new ZLibStream(result, CompressionLevel.Optimal, leaveOpen: true)) zlib.Write(data);
        return result.ToArray();
    }

    private static string Hex(string text) => "<FEFF" + Convert.ToHexString(Encoding.BigEndianUnicode.GetBytes(text)) + ">";

    private static string N(double value) => Math.Round(value, 3).ToString("0.###", CultureInfo.InvariantCulture) is "-0" ? "0" : Math.Round(value, 3).ToString("0.###", CultureInfo.InvariantCulture);
}
