using ThorPdf.Core.Comparison;
using ThorPdf.Core.Ipc;
using ThorPdf.Worker;
using Xunit;
using Xunit.Abstractions;

namespace ThorPdf.Engine.Tests;

/// <summary>
/// De dónde salen los límites con que se dice «se ve igual»: palabras inventadas, cada una con un signo cambiado, contra la foto de la misma palabra y contra la foto de la cambiada. Si un cambio del
/// código acerca las dos cosas, aquí se nota.
/// </summary>
public sealed class ZoneLookTests(ITestOutputHelper output)
{
    // Los que más se confunden, y los que más importan: cifras, puntuación de una cantidad, moneda, tildes.
    private static readonly (string A, string B)[] Signs =
    [
        ("3", "8"), ("5", "6"), ("0", "8"), ("6", "8"), ("1", "7"), ("0", "6"), ("2", "7"), ("9", "8"), ("0", "9"), ("4", "1"), ("3", "5"), (".", ","), ("n", "ñ"), ("a", "á"), ("o", "ó"), ("O", "0"), ("c", "e"),
        ("$", "S"), ("B", "8"), ("h", "b"), ("K", "k"), ("-", "."), ("%", "&"), ("G", "C"), ("E", "F"), ("P", "R"), ("7", ""), (".", ""), ("-", ""), ("0", "00"), ("", "$"), ("125", "376"),
    ];

    private static readonly double[] Sizes = [9, 10, 11, 12, 14];

    private const int Rows = 45, Columns = 4;

    [Theory]
    [InlineData(150, true, 0)]
    [InlineData(150, false, 12)]
    [InlineData(200, true, 14)]
    [InlineData(300, false, 25)]
    public void AChangedSign_IsToldFromTheSameWord(int dpi, bool a4, int noise)
    {
        var random = new Random(11);
        var words = new List<(double Size, string Font, string Before, string After)>();
        foreach (double size in Sizes)
        {
            foreach (string font in new[] { "F1", "F2" })
            {
                foreach (var (a, b) in Signs)
                {
                    bool digits = (a + b).Any(char.IsDigit) || (a + b).All(c => !char.IsLetter(c));
                    string left = Some(random, digits, 2 + random.Next(3)), right = Some(random, digits, 1 + random.Next(4));
                    words.Add((size, font, left + a + right, left + b + right));
                }
            }
        }
        byte[] same = Page(words.Select(w => (w.Size, w.Font, w.Before))), changed = Page(words.Select(w => (w.Size, w.Font, w.After)));
        byte[] photoSame = ReportPdf.ToPictures(same, dpi, a4, noise), photoChanged = ReportPdf.ToPictures(changed, dpi, a4, noise);
        int pages = (words.Count + Rows * Columns - 1) / (Rows * Columns);
        var (pw, ph) = a4 ? (595.0, 842.0) : (612.0, 792.0);
        double fit = Math.Min(pw / 612, ph / 792);
        var model = Draw(same, pages, 1);
        SheetImage[] first = Draw(photoSame, pages, 1 / fit), second = Draw(photoChanged, pages, 1 / fit);

        var equal = new List<float>();
        var different = new List<(float Score, double Size, string What)>();
        var to = new SheetFit(1, 0, (float)((pw - 612 * fit) / 2 / fit * SheetImage.Dpi / 72), (float)((ph - 792 * fit) / 2 / fit * SheetImage.Dpi / 72));
        for (int i = 0; i < words.Count; i++)
        {
            int page = i / (Rows * Columns);
            var (x, y) = Place(i % (Rows * Columns));
            var (size, _, before, after) = words[i];
            const float K = SheetImage.Dpi / 72f;
            // Lo que ocupa la palabra más larga de las dos, como la caja que da el motor.
            var zone = ((int)(x * K), (int)((792 - y - size * 0.75) * K), (int)((x + Math.Max(before.Length, after.Length) * size * 0.62) * K), (int)((792 - y + size * 0.24) * K));
            equal.Add(ZoneLook.Compare(model[page], zone, first[page], to, 3).Score);
            different.Add((ZoneLook.Compare(model[page], zone, second[page], to, 3).Score, size, $"{before} → {after} ({size} pt)"));
        }
        equal.Sort();
        var closest = different.OrderBy(d => d.Score).Take(6).ToList();
        output.WriteLine(FormattableString.Invariant($"[MEDICION] Mirar {words.Count} palabras en una foto de {dpi} ppp, ruido {noise}: las iguales se apartan {equal[equal.Count / 2]:0} (mediana) y {equal[equal.Count * 95 / 100]:0} (95 %); las cambiadas, desde {closest[0].Score:0}"));
        foreach (var d in closest) output.WriteLine($"  {d.Score:0}: {d.What}");

        // Los límites de ScanReading, por tamaño de letra: ninguna cambiada puede quedar por debajo.
        Assert.All(different, d => Assert.True(d.Score > (d.Size >= 10 ? 48 : 40), $"{d.What} se aparta solo {d.Score:0}."));
        Assert.True(equal[equal.Count * 95 / 100] < 40, $"Las iguales se apartan demasiado: {equal[equal.Count * 95 / 100]:0}.");
    }

    [Fact]
    public void BlankPaper_IsLikeBlankPaper_AndNotLikeInk()
    {
        byte[] ink = Page([(12, "F1", "Total")]), blank = Page([(12, "F1", " ")]);
        SheetImage a = Draw(ink, 1, 1)[0], b = Draw(blank, 1, 1)[0];
        var (x, y) = Place(0);
        var zone = ((int)(x * 200 / 72), (int)((792 - y - 10) * 200 / 72), (int)((x + 30) * 200 / 72), (int)((792 - y + 3) * 200 / 72));
        var still = new SheetFit(1, 0, 0, 0);
        Assert.True(ZoneLook.Compare(a, zone, b, still, 2).Score >= 255);
        Assert.True(ZoneLook.Compare(b, zone, a, still, 2).Score >= 255);
        Assert.InRange(ZoneLook.Compare(b, zone, b, still, 2).Score, 0, 1);
        Assert.InRange(ZoneLook.Compare(a, zone, a, still, 2).Score, 0, 1);
        // Fuera de la hoja no se cae.
        Assert.True(ZoneLook.Compare(a, (-50, -50, -10, -10), b, still, 2).Score >= 255);
        ZoneLook.Compare(a, (a.Width - 5, a.Height - 5, a.Width + 40, a.Height + 40), b, still with { Dx = 9000 }, 2);
    }

    private static string Some(Random random, bool digits, int length) => string.Concat(Enumerable.Range(0, length).Select(_ => digits ? (char)('0' + random.Next(10)) : "abdefgmnoprstuv"[random.Next(15)]));

    private static (double X, double Y) Place(int at) => (50 + 135 * (at % Columns), 740 - 15.5 * (at / Columns));

    private static byte[] Page(IEnumerable<(double Size, string Font, string Text)> words)
    {
        var pages = words.Chunk(Rows * Columns).ToList();
        var objects = new List<byte[]>
        {
            MiniPdf.Obj("<< /Type /Catalog /Pages 2 0 R >>"), MiniPdf.Obj($"<< /Type /Pages /Count {pages.Count} /Kids [{string.Join(' ', pages.Select((_, i) => $"{5 + 2 * i} 0 R"))}] >>"),
            MiniPdf.Obj("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>"), MiniPdf.Obj("<< /Type /Font /Subtype /Type1 /BaseFont /Times-Roman /Encoding /WinAnsiEncoding >>"),
        };
        for (int p = 0; p < pages.Count; p++)
        {
            objects.Add(MiniPdf.Obj($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 3 0 R /F2 4 0 R >> >> /Contents {6 + 2 * p} 0 R >>"));
            objects.Add(MiniPdf.Stream("", string.Concat(pages[p].Select((w, i) => FormattableString.Invariant($"BT /{w.Font} {w.Size} Tf {Place(i).X} {Place(i).Y} Td ({w.Text}) Tj ET\n")))));
        }
        return MiniPdf.Build(objects);
    }

    private static SheetImage[] Draw(byte[] pdf, int pages, double scale)
    {
        using var e = new PdfEngine();
        var info = e.Open(new OpenDocumentRequest(pdf, null));
        return [.. Enumerable.Range(0, pages).Select(i =>
        {
            int w = (int)Math.Round(info.Pages[i].WidthPt * scale * SheetImage.Dpi / 72), h = (int)Math.Round(info.Pages[i].HeightPt * scale * SheetImage.Dpi / 72);
            var page = MessageCodec.DecodePageBitmap(e.RenderPart(new RenderPartRequest(i, 0, 0, 1, 1, w, h, true, true)), new RenderPageRequest(i, w, h, 0));
            return new SheetImage(page.Pixels.AsSpan(page.Offset, w * h * 4), w, h);
        })];
    }
}
