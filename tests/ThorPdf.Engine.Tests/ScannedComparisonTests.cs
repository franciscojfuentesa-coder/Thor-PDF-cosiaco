using ThorPdf.Core.Comparison;
using ThorPdf.Core.Imaging;
using ThorPdf.Core.Ipc;
using ThorPdf.Worker;
using Xunit;
using Xunit.Abstractions;

namespace ThorPdf.Engine.Tests;

/// <summary>El contrato inventado de la carpeta Pares, impreso, escaneado y vuelto a leer: cuántas diferencias falsas deja el reconocimiento de texto.</summary>
public sealed class ScannedComparisonTests(ITestOutputHelper output)
{
    internal static ComparedText Read(PdfEngine e, int pages)
    {
        var text = new ComparedText();
        for (int i = 0; i < pages; i++) text.Add(e.GetPageContent(new ExtractTextRequest(i, true)));
        return text.Finish();
    }

    internal static ComparedText Digital(string name)
    {
        using var e = new PdfEngine();
        return Read(e, e.Open(new OpenDocumentRequest(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Pares", name + ".pdf")), null)).PageCount);
    }

    /// <summary>Como lo dejaría un escáner: a esa resolución, torcido y con ruido.</summary>
    internal static byte[] Scan(string name, int dpi, double degrees, int noise)
    {
        using var e = new PdfEngine();
        var info = e.Open(new OpenDocumentRequest(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Pares", name + ".pdf")), null));
        var objects = new List<byte[]> { MiniPdf.Obj("<< /Type /Catalog /Pages 2 0 R >>"), MiniPdf.Obj($"<< /Type /Pages /Count {info.PageCount} /Kids [{string.Join(' ', Enumerable.Range(0, info.PageCount).Select(i => $"{3 + 3 * i} 0 R"))}] >>") };
        var random = new Random(1);
        for (int i = 0; i < info.PageCount; i++)
        {
            var size = info.Pages[i];
            int w = (int)(size.WidthPt * dpi / 72), h = (int)(size.HeightPt * dpi / 72);
            var request = new RenderPageRequest(i, w, h, 0);
            var page = MessageCodec.DecodePageBitmap(e.RenderToPayload(request), request);
            var gray = new byte[w * h];
            double cos = Math.Cos(degrees * Math.PI / 180), sin = Math.Sin(degrees * Math.PI / 180);
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    double sx = (x - w / 2.0) * cos + (y - h / 2.0) * sin + w / 2.0, sy = -(x - w / 2.0) * sin + (y - h / 2.0) * cos + h / 2.0;
                    int x0 = (int)Math.Floor(sx), y0 = (int)Math.Floor(sy);
                    double fx = sx - x0, fy = sy - y0;
                    double v = At(x0, y0) * (1 - fx) * (1 - fy) + At(x0 + 1, y0) * fx * (1 - fy) + At(x0, y0 + 1) * (1 - fx) * fy + At(x0 + 1, y0 + 1) * fx * fy;
                    gray[y * w + x] = (byte)Math.Clamp(v + (noise == 0 ? 0 : random.Next(-noise, noise + 1)), 0, 255);
                }
            }
            double At(int x, int y) => x < 0 || y < 0 || x >= w || y >= h ? 255 : page.Pixels[page.Offset + (y * w + x) * 4 + 1];
            objects.Add(MiniPdf.Obj($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {size.WidthPt:0} {size.HeightPt:0}] /Resources << /XObject << /Im1 {4 + 3 * i} 0 R >> >> /Contents {5 + 3 * i} 0 R >>"));
            objects.Add(MiniPdf.Stream($"/Type /XObject /Subtype /Image /Width {w} /Height {h} /ColorSpace /DeviceGray /BitsPerComponent 8 /Filter /DCTDecode", JpegEncoder.Encode(gray, w, h, 1, 75)));
            objects.Add(MiniPdf.Stream("", $"q {size.WidthPt:0} 0 0 {size.HeightPt:0} 0 0 cm /Im1 Do Q\n"));
        }
        return MiniPdf.Build(objects);
    }

    internal static ComparedText Recognized(byte[] scan)
    {
        using var e = new PdfEngine();
        int pages = e.Open(new OpenDocumentRequest(scan, null)).PageCount;
        for (int i = 0; i < pages; i++) e.OcrPage(new OcrPageRequest(i, "spa+eng", true));
        return Read(e, pages);
    }

    private static string Text(ComparedText text, WordSpan span) => string.Join(' ', text.Words.Skip(span.Start).Take(Math.Min(14, span.Length)).Select(w => w.Text));

    /// <summary>
    /// Lo que se exige para ofrecerlo: menos de una diferencia falsa cada cien palabras y, sin contar las dudosas, menos de una cada trescientas. Aparte, el orden en que se lee: si se mezclan los
    /// renglones de una hoja torcida, aparecen cientos.
    /// </summary>
    [Theory]
    [InlineData("base-libreoffice", 300, 0, 0)]
    [InlineData("base-libreoffice", 150, 0, 0)]
    [InlineData("base-reportlab", 200, -1.5, 25)]
    [InlineData("base-columnas", 200, 0.7, 12)]
    public void AScan_HasFewFalseDifferences(string name, int dpi, double degrees, int noise)
    {
        var result = Compare(name, dpi, degrees, noise);
        int words = result.Old.Words.Count, sure = result.Changes.Count(c => !c.Doubtful);
        Assert.True(result.Changes.Count * 100 < words, $"{result.Changes.Count} diferencias falsas en {words} palabras.");
        Assert.True(sure * 300 < words, $"{sure} diferencias falsas sin señalar como dudosas, en {words} palabras.");
        Assert.False(result.Complete); // nunca se dice que son iguales
        Assert.Equal(result.New.PageCount, result.New.RecognizedPages);
    }

    [Fact]
    public void ThePlantedChanges_AreFoundInAScan()
    {
        HasThePlantedChanges(Compare("cambiada-libreoffice", 200, 0.7, 12).WithoutDoubtful());
    }

    /// <summary>Los seis cambios del contrato, y pocos más.</summary>
    internal static void HasThePlantedChanges(ComparisonResult result)
    {
        var by = result.Changes.ToLookup(c => c.Kind);
        Assert.Contains(by[ChangeKind.Modified], c => Text(result.New, c.New) == "PALABRANUEVA");
        Assert.Contains(by[ChangeKind.Modified], c => Text(result.New, c.New) == "9.999");
        Assert.Contains(by[ChangeKind.Modified], c => Text(result.New, c.New).Contains("lista escrito de nuevo", StringComparison.Ordinal));
        Assert.Contains(by[ChangeKind.Added], c => Text(result.New, c.New).StartsWith("Este párrafo es nuevo", StringComparison.Ordinal));
        // El párrafo eliminado: puede ir junto con la viñeta que lo seguía, si también se leyó mal.
        Assert.Contains(result.Changes, c => c.Kind is ChangeKind.Removed or ChangeKind.Modified && c.Old.Length >= 32 && c.New.Length <= 1);
        Assert.Contains(by[ChangeKind.Moved], c => c.Old.Length >= 32);
        Assert.InRange(result.Changes.Count, 6, 13);
    }

    private ComparisonResult Compare(string name, int dpi, double degrees, int noise)
    {
        var original = Digital("base-libreoffice");
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var scan = Recognized(Scan(name, dpi, degrees, noise));
        var result = DocumentComparison.Compare(original, scan);
        output.WriteLine(FormattableString.Invariant($"[MEDICION] Comparar un escaneo de {name} a {dpi} ppp, {degrees}°, ruido {noise}: {original.Words.Count} palabras, {result.Changes.Count} cambios, {result.Changes.Count(c => c.Doubtful)} dudosos, {clock.ElapsedMilliseconds} ms"));
        foreach (var c in result.Changes) output.WriteLine($"  {c.Kind}{(c.Doubtful ? "?" : "")}: «{Text(result.Old, c.Old)}{c.OldRunning?.Text}» ({c.Old.Length}) → «{Text(result.New, c.New)}{c.NewRunning?.Text}» ({c.New.Length})");
        return result;
    }
}
