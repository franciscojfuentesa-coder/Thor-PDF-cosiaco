using System.Globalization;
using ThorPdf.Core.Imaging;
using ThorPdf.Core.Ipc;
using ThorPdf.Worker;

namespace ThorPdf.Engine.Tests;

/// <summary>
/// Un informe inventado, con lo que más le cuesta a un OCR: índice con puntos, logotipos en el encabezado, tablas con sus rayas, una lámina que es una imagen, y pie con el número de página. Y el mismo
/// informe convertido en imágenes, en hojas de otro tamaño, como lo dejaría quien lo pasó a fotos y después otra vez a PDF.
/// </summary>
internal sealed class ReportPdf
{
    public const int Wide = 612, High = 792;

    /// <summary>Lo que se cambia al escribirlo: el texto de antes y el nuevo.</summary>
    public Dictionary<string, string> Changes { get; init; } = [];

    /// <summary>Páginas (desde 0) en que el logotipo de la derecha es otro.</summary>
    public HashSet<int> OtherLogo { get; init; } = [];

    /// <summary>Páginas sin la figura de la mitad.</summary>
    public HashSet<int> NoFigure { get; init; } = [];

    /// <summary>Páginas con un timbre y una firma encima.</summary>
    public HashSet<int> Stamped { get; init; } = [];

    private static readonly string[] Names = ["Rosario Quilodrán", "Tadeo Marchant", "Elvira Huenchumán", "Ismael Bórquez", "Jacinta Olavarría", "Próspero Ñancupil"];
    private static readonly string[] Words =
    [
        "gestión", "proyecto", "cliente", "análisis", "los", "que", "servicio", "para", "entrega", "equipo", "de", "calidad", "revisión", "técnica", "según", "avance", "del", "informe", "período", "y", "costo",
        "mensual", "la", "compañía", "también", "registra", "cada", "actividad", "con", "responsable", "sus", "plazos", "requisito", "está", "número", "documento", "aprobado", "por", "área", "comercial",
    ];

    public byte[] Build(int pages)
    {
        var objects = new List<byte[]>
        {
            MiniPdf.Obj("<< /Type /Catalog /Pages 2 0 R >>"),
            MiniPdf.Obj($"<< /Type /Pages /Count {pages} /Kids [{string.Join(' ', Enumerable.Range(0, pages).Select(i => $"{8 + 2 * i} 0 R"))}] >>"),
            MiniPdf.Obj("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>"),
            MiniPdf.Obj("<< /Type /Font /Subtype /Type1 /BaseFont /Times-Bold /Encoding /WinAnsiEncoding >>"),
            Picture(240, 100, (x, y) => (x - 50) * (x - 50) + (y - 50) * (y - 50) < 1900 ? (30, 120, 60) : x > 110 && y is > 30 and < 70 && x / 14 % 2 == 0 ? (20, 20, 20) : (255, 255, 255)),
            Picture(240, 100, (x, y) => x < 90 && y is > 10 and < 90 ? (200, 40, 30) : x > 110 && y is > 20 and < 80 && (x + y) / 16 % 2 == 0 ? (20, 20, 20) : (255, 255, 255)),
            Picture(600, 360, (x, y) => y > 330 || x < 12 ? (60, 60, 60) : x / 80 % 2 == 1 && 330 - y < 90 + x * 37 % 200 ? (40 + x / 5, 90, 220 - x / 4) : (250, 250, 250)),
        };
        for (int i = 0; i < pages; i++)
        {
            objects.Add(MiniPdf.Obj($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {Wide} {High}] /Resources << /Font << /F1 3 0 R /F2 4 0 R >> /XObject << /L1 5 0 R /L2 6 0 R /G1 7 0 R >> >> /Contents {9 + 2 * i} 0 R >>"));
            objects.Add(MiniPdf.Stream("", Content(i, pages)));
        }
        return MiniPdf.Build(objects);
    }

    private static byte[] Picture(int w, int h, Func<int, int, (int R, int G, int B)> at)
    {
        var rgb = new byte[w * h * 3];
        for (int y = 0, i = 0; y < h; y++) for (int x = 0; x < w; x++, i += 3) { var (r, g, b) = at(x, y); (rgb[i], rgb[i + 1], rgb[i + 2]) = ((byte)Math.Clamp(r, 0, 255), (byte)g, (byte)Math.Clamp(b, 0, 255)); }
        return MiniPdf.Stream($"/Type /XObject /Subtype /Image /Width {w} /Height {h} /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /FlateDecode", MiniPdf.Flate(rgb));
    }

    private string Say(string text)
    {
        foreach (var (from, to) in Changes) text = text.Replace(from, to, StringComparison.Ordinal);
        return text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("(", "\\(", StringComparison.Ordinal).Replace(")", "\\)", StringComparison.Ordinal);
    }

    private string Line(double x, double y, double size, string text, string font = "F1") => FormattableString.Invariant($"BT /{font} {size} Tf {x} {y} Td ({Say(text)}) Tj ET\n");

    private string Content(int page, int pages)
    {
        string c = "q 90 0 0 38 72 726 cm /L1 Do Q\n";
        c += OtherLogo.Contains(page) ? "q 90 0 0 38 450 726 cm /L1 Do Q\n" : "q 90 0 0 38 450 726 cm /L2 Do Q\n";
        c += Line(220, 738, 10, page < 1 ? "Índice general" : $"Capítulo {1 + page / 5}: Evaluación y control") + "0.8 w 72 718 m 540 718 l S 72 64 m 540 64 l S\n";
        c += Line(72, 50, 10, "Informe ficticio") + Line(490, 50, 10, $"Página {page + 1}");
        c += page == 0 ? Index(pages) : (page % 4) switch { 1 => Paragraphs(page, 700, 34), 2 => Paragraphs(page, 700, 12) + Table(page, 470), 3 => Paragraphs(page, 700, 8) + (NoFigure.Contains(page) ? "" : "q 300 0 0 180 150 380 cm /G1 Do Q\n") + Paragraphs(page + 500, 350, 14), _ => Slide(page) };
        if (Stamped.Contains(page)) c += "q 0.1 0.2 0.7 RG 2 w 380 120 110 46 re S 384 124 102 38 re S 392 134 m 478 134 l 392 142 m 470 142 l 392 150 m 478 150 l S\n1.4 w 120 110 m 140 170 150 90 170 140 c 190 180 180 100 210 130 c 230 150 240 110 270 128 c S Q\n";
        return c;
    }

    private string Index(int pages)
    {
        string c = Line(72, 690, 16, "Índice", "F2");
        for (int i = 0; i < 26; i++)
        {
            string title = $"{1 + i / 6}.{1 + i % 6} {char.ToUpper(Words[i % Words.Length][0], CultureInfo.InvariantCulture)}{Words[i % Words.Length][1..]} de {Words[(i * 7 + 3) % Words.Length]}";
            c += Line(72, 664 - 22 * i, 11, title + new string('.', 96 - title.Length) + (3 + i * pages / 26));
        }
        return c;
    }

    private string Paragraphs(int page, double top, int lines)
    {
        string c = "";
        for (int i = 0; i < lines; i++)
        {
            int seed = page * 131 + i * 17;
            string text = i switch
            {
                0 => $"{1 + page / 5}.{1 + page % 5} Antecedentes del período {page}",
                3 => $"El contrato N° {4100 + page * 7} fue firmado por {Names[page % Names.Length]}, RUT {12 + page % 9}.{345 + page}.{678 - page}-{page % 10}.",
                5 => $"Monto: ${(page * 37 + 215) % 900 + 100}.500 pesos, al {1 + page % 28:00}/0{1 + page % 9}/2026, código AB-{page * 13 + 1007}-X.",
                7 => $"Responsable: {Names[(page + 2) % Names.Length]}. Tasa: {page % 9 + 1},{page * 7 % 90 + 10} % anual, UF {page % 40 + 11},25.",
                _ => string.Join(' ', Enumerable.Range(0, 11).Select(k => Words[(seed + k * (3 + i % 5)) % Words.Length])) + ".",
            };
            c += Line(72, top - 18 * i, i == 0 ? 14 : 11, text, i == 0 ? "F2" : "F1");
        }
        return c;
    }

    private string Table(int page, double top)
    {
        string c = "0.6 w\n";
        const int Rows = 9;
        double[] at = [72, 200, 300, 400, 540];
        for (int r = 0; r <= Rows; r++) c += FormattableString.Invariant($"72 {top - 22 * r} m 540 {top - 22 * r} l S\n");
        foreach (double x in at) c += FormattableString.Invariant($"{x} {top} m {x} {top - 22 * Rows} l S\n");
        for (int r = 0; r < Rows; r++)
        {
            string[] cells = r == 0 ? ["Concepto", "Cantidad", "Precio", "Total"] : [$"Partida {page}-{r}", $"{r * 3 + page}", $"$ {r * 137 + page}.900", $"$ {(r * 137 + page) * 3}.700"];
            for (int k = 0; k < cells.Length; k++) c += Line(at[k] + 4, top - 22 * r - 15, 10, cells[k], r == 0 ? "F2" : "F1");
        }
        return c;
    }

    /// <summary>Una página que casi no tiene texto digital: un gráfico, y poco más.</summary>
    private string Slide(int page) => Line(200, 690, 14, $"Lámina {page}", "F2") + $"q {(NoFigure.Contains(page) ? 1 : 440)} 0 0 264 86 400 cm /G1 Do Q\n" + Line(86, 380, 10, $"Ilustración {page}. Resultados del trimestre {1 + page % 4}");

    /// <summary>
    /// El mismo documento, hecho imágenes: cada página dibujada a esa resolución y puesta en una hoja carta o A4, ajustada y centrada.
    /// </summary>
    /// <param name="noise">Grano, como el de un escáner.</param>
    /// <param name="without">Una página (desde 0) que falta en las imágenes.</param>
    public static byte[] ToPictures(byte[] pdf, int dpi, bool a4, int noise = 0, int quality = 88, int without = -1)
    {
        using var e = new PdfEngine();
        int pages = e.Open(new OpenDocumentRequest(pdf, null)).PageCount;
        int[] order = [.. Enumerable.Range(0, pages).Where(i => i != without)];
        pages = order.Length;
        var (pw, ph) = a4 ? (595.0, 842.0) : (Wide, High);
        double fit = Math.Min(pw / Wide, ph / High);
        var objects = new List<byte[]> { MiniPdf.Obj("<< /Type /Catalog /Pages 2 0 R >>"), MiniPdf.Obj($"<< /Type /Pages /Count {pages} /Kids [{string.Join(' ', Enumerable.Range(0, pages).Select(i => $"{3 + 3 * i} 0 R"))}] >>") };
        var random = new Random(7);
        int w = Wide * dpi / 72, h = High * dpi / 72;
        for (int i = 0; i < pages; i++)
        {
            var request = new RenderPageRequest(order[i], w, h, 0);
            var page = MessageCodec.DecodePageBitmap(e.RenderToPayload(request), request);
            var rgb = new byte[w * h * 3];
            for (int k = 0, s = page.Offset; k < rgb.Length; k += 3, s += 4)
            {
                int grain = noise == 0 ? 0 : random.Next(-noise, noise + 1);
                for (int j = 0; j < 3; j++) rgb[k + j] = (byte)Math.Clamp(page.Pixels[s + 2 - j] + grain, 0, 255);
            }
            objects.Add(MiniPdf.Obj(FormattableString.Invariant($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {pw} {ph}] /Resources << /XObject << /Im1 {4 + 3 * i} 0 R >> >> /Contents {5 + 3 * i} 0 R >>")));
            objects.Add(MiniPdf.Stream($"/Type /XObject /Subtype /Image /Width {w} /Height {h} /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode", JpegEncoder.Encode(rgb, w, h, 3, quality)));
            objects.Add(MiniPdf.Stream("", FormattableString.Invariant($"q {Wide * fit:0.###} 0 0 {High * fit:0.###} {(pw - Wide * fit) / 2:0.###} {(ph - High * fit) / 2:0.###} cm /Im1 Do Q\n")));
        }
        return MiniPdf.Build(objects);
    }
}
