using System.Diagnostics;
using ThorPdf.Core.Comparison;
using ThorPdf.Core.Ipc;
using ThorPdf.Worker;
using Xunit;
using Xunit.Abstractions;

namespace ThorPdf.Engine.Tests;

/// <summary>
/// Un informe digital contra el mismo convertido en imágenes: que lo que el OCR lee mal no aparezca como cambio, y que todo cambio verdadero aparezca. Las dos cosas a la vez: bajar los avisos
/// falsos dejando pasar uno verdadero no sirve.
/// </summary>
public sealed class ScanReadingTests(ITestOutputHelper output)
{
    private const int Pages = 9;

    private static SheetImage[] Draw(byte[] pdf, IEnumerable<RenderPartRequest> requests)
    {
        using var e = new PdfEngine();
        e.Open(new OpenDocumentRequest(pdf, null));
        return [.. requests.Select(r =>
        {
            var page = MessageCodec.DecodePageBitmap(e.RenderPart(r), new RenderPageRequest(r.PageIndex, r.PixelWidth, r.PixelHeight, 0));
            return new SheetImage(page.Pixels.AsSpan(page.Offset, page.Width * page.Height * 4), page.Width, page.Height);
        })];
    }

    private static (ComparedText Text, List<(float, float)> Sizes, List<FigureLook?> Looks) Read(byte[] pdf, bool ocr)
    {
        using var e = new PdfEngine();
        var info = e.Open(new OpenDocumentRequest(pdf, null));
        if (ocr) for (int i = 0; i < info.PageCount; i++) e.OcrPage(new OcrPageRequest(i, "spa+eng", true));
        var text = ScannedComparisonTests.Read(e, info.PageCount);
        var looks = text.Figures.Select(f =>
        {
            var page = MessageCodec.DecodePageBitmap(e.RenderPart(f.Request()), new RenderPageRequest(f.Page, FigureLook.Side, FigureLook.Side, 0));
            return (FigureLook?)FigureLook.From(page.Pixels.AsSpan(page.Offset, FigureLook.Side * FigureLook.Side * 4));
        }).ToList();
        return (text, [.. info.Pages.Select(p => ((float)p.WidthPt, (float)p.HeightPt))], looks);
    }

    /// <summary>Como lo hace la ventana: primero solo el texto, y después mirando las páginas.</summary>
    private (ComparisonResult Before, ComparisonResult After) Compare(byte[] old, byte[] @new, bool oldIsScan = false, bool newIsScan = true, bool ocr = true, string what = "")
    {
        var (a, b) = (Read(old, ocr && oldIsScan), Read(@new, ocr && newIsScan));
        var first = DocumentComparison.Compare(a.Text, b.Text);
        var clock = Stopwatch.StartNew();
        var result = first;
        foreach (bool readIsNew in new[] { true, false })
        {
            if (ScanReading.Plan(result, readIsNew, a.Sizes, b.Sizes) is not { } plan) continue;
            var (model, read) = readIsNew ? (old, @new) : (@new, old);
            SheetImage[] mine = Draw(model, plan.Pairs.Select(p => p.Model)), other = Draw(read, plan.Pairs.Select(p => p.Read));
            for (int i = 0; i < plan.Pairs.Count; i++) plan.Look(plan.Pairs[i], mine[i], other[i]);
            result = plan.Finish();
        }
        output.WriteLine(FormattableString.Invariant($"[MEDICION] Comparar con una foto, {what}: {first.Changes.Count} cambios solo leyendo, {result.Changes.Count} mirando ({result.Changes.Count(c => c.Doubtful)} dudosos); {result.Checks}; mirar {clock.ElapsedMilliseconds} ms"));
        result = FigureComparison.Add(result, a.Looks, b.Looks);
        foreach (var c in result.Changes) output.WriteLine($"  {c.Kind}{(c.Doubtful ? "?" : "")} pág. {c.OldPage + 1}→{c.NewPage + 1}: {Said(result, c)}");
        return (first, result);
    }

    private static string Text(ComparedText text, WordSpan span) => string.Join(' ', text.Words.Skip(span.Start).Take(span.Length).Select(w => w.Text));
    private static string Said(ComparisonResult r, DocumentChange c) => c.IsFigure ? $"{c.OldFigures.Count} → {c.NewFigures.Count} imágenes" : $"«{Text(r.Old, c.Old)}{c.OldRunning?.Text}» → «{Text(r.New, c.New)}{c.NewRunning?.Text}»";

    [Theory]
    [InlineData(150, true, 0, false)]
    [InlineData(200, false, 14, true)]
    public void TheSameReport_AsPictures_HasAlmostNoDifferences(int dpi, bool a4, int noise, bool scanIsOld)
    {
        byte[] digital = new ReportPdf().Build(Pages), scan = ReportPdf.ToPictures(digital, dpi, a4, noise);
        var (before, after) = scanIsOld ? Compare(scan, digital, true, false, what: $"{dpi} ppp, igual") : Compare(digital, scan, what: $"{dpi} ppp, igual");
        Assert.True(before.Changes.Count >= 15, "El caso ya no reproduce lo que pasaba."); // si no, no prueba nada
        Assert.True(after.Changes.Count <= 3, $"Quedan {after.Changes.Count} cambios falsos.");
        Assert.DoesNotContain(after.Changes, c => c.IsFigure || c.Kind is ChangeKind.PageAdded or ChangeKind.PageRemoved or ChangeKind.Moved);
        Assert.Equal(Pages, after.Checks!.Pages);
        Assert.False(after.Complete); // nunca se dice que son iguales
        Assert.True(after.Figures!.Scanned >= 2 * Pages);
        Assert.Equal(0, after.Figures.Undrawn);
    }

    /// <summary>De a un signo, que es lo que más cuesta: nombres, cantidades, monedas, fechas, RUT, códigos.</summary>
    [Theory]
    [InlineData(150, true)]
    [InlineData(200, false)]
    public void EveryRealChange_IsFound(int dpi, bool a4)
    {
        byte[] digital = new ReportPdf().Build(Pages);
        // Los datos salen del propio informe.
        var (text, _, _) = Read(digital, ocr: false);
        string all = Text(text, new WordSpan(0, text.Words.Count));
        (string From, string To)[] planted =
        [
            ("Tadeo Marchant", "Tadeo Merchant"), ("Elvira Huenchumán", "Elvira Huenchumil"), ("13.346.677-1", "13.346.671-1"), ("4114", "4174"), ("$352.500", "$852.500"),
            ("$426.500", "US$426.500"), ("06/06/2026", "06/08/2026"), ("AB-1072-X", "AB-1012-X"), ("UF 16,25", "UF 16.25"), ("$ 139.900", "$ 189.900"), ("Partida 6-4", "Partida 6-A"), ("20 $ 1", "26 $ 1"),
        ];
        var used = planted.Where(p => all.Contains(p.From, StringComparison.Ordinal) && p.From != "20 $ 1").ToArray();
        Assert.True(used.Length >= 9, "El informe ya no tiene los datos que se cambian: " + string.Join(", ", planted.Except(used).Select(p => p.From)));
        var changed = new ReportPdf { Changes = used.ToDictionary(p => p.From, p => p.To), OtherLogo = [3], NoFigure = [7], Stamped = [5] };
        var (_, after) = Compare(digital, ReportPdf.ToPictures(changed.Build(Pages), dpi, a4), what: $"{dpi} ppp, {used.Length} datos cambiados");
        var sure = after.Changes.Where(c => !c.Doubtful).ToList();
        foreach (var (from, to) in used)
        {
            // La parte que cambia, tal como estaba.
            string old = from.Split(' ').First(p => !to.Split(' ').Contains(p));
            Assert.True(sure.Exists(c => Text(after.Old, c.Old).Contains(old, StringComparison.Ordinal)), $"No se encontró «{from}» → «{to}».");
        }
        Assert.Contains(sure, c => c.Kind == ChangeKind.FigureModified && c.OldPage == 3);
        Assert.Contains(sure, c => c.Kind == ChangeKind.FigureRemoved && c.OldPage == 7);
        Assert.True(sure.Exists(c => c.Kind == ChangeKind.FigureAdded && c.NewPage == 5) || sure.Exists(c => c.Kind == ChangeKind.Added), "No se vio el timbre.");
        Assert.True(after.Changes.Count <= used.Length * 3 + 10, $"Hay {after.Changes.Count} cambios para {used.Length + 3} verdaderos.");
    }

    /// <summary>A las fotos les falta una hoja: se dice cuál, y las que siguen se comparan con la suya y no con la del mismo número.</summary>
    [Fact]
    public void AMissingSheet_IsReported_AndTheRestStillMatch()
    {
        byte[] digital = new ReportPdf().Build(Pages);
        var (_, after) = Compare(digital, ReportPdf.ToPictures(digital, 150, true, without: 4), what: "falta una hoja");
        Assert.Contains(after.Changes, c => !c.Doubtful && c.Kind is ChangeKind.PageRemoved or ChangeKind.Removed && Text(after.Old, c.Old).Contains("Lámina 4", StringComparison.Ordinal));
        Assert.True(after.Changes.Count <= 4, $"Hay {after.Changes.Count} cambios, y falta una sola hoja.");
        Assert.True(after.Figures!.Undrawn > 0); // las imágenes de esa hoja no se pudieron buscar en ninguna parte, y se dice
        Assert.Equal(Pages - 1, after.Checks!.Pages);
    }

    /// <summary>Un contrato torcido, con un párrafo de más, otro de menos y otro en otro lugar: lo que sigue se corre, y mirar en el lugar de siempre no basta.</summary>
    [Fact]
    public void ThePlantedChangesOfATiltedScan_AreStillFound()
    {
        byte[] digital = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Pares", "base-libreoffice.pdf"));
        var (before, after) = Compare(digital, ScannedComparisonTests.Scan("cambiada-libreoffice", 200, 0.7, 12), what: "contrato torcido");
        var text = after.WithoutDoubtful();
        ScannedComparisonTests.HasThePlantedChanges(text);
        Assert.True(text.Changes.Count <= before.WithoutDoubtful().Changes.Count);
    }

    /// <summary>
    /// Lo que decía un OCR anterior, guardado en el archivo, no manda: si la foto muestra otra cosa que el documento digital, es un cambio; y si muestra lo mismo, no, aunque el OCR leyera cualquier cosa.
    /// </summary>
    [Fact]
    public void WhatThePageShows_DecidesOverABadReading()
    {
        string[] shown = [.. ScanPdf.Lines], read = [.. ScanPdf.Lines];
        shown[2] = shown[2].Replace("450000", "480000", StringComparison.Ordinal); // cambió de verdad
        read[2] = read[2].Replace("450000", "4S0OOO", StringComparison.Ordinal);
        read[1] = read[1].Replace("arrendataria", "arrendatana", StringComparison.Ordinal); // solo se leyó mal
        read[4] = read[4].Replace("dos", "clos", StringComparison.Ordinal);
        byte[] picture;
        using (var e = new PdfEngine())
        {
            e.Open(new OpenDocumentRequest(ScanPdf.Document(null, ScanPdf.Text(shown) + "2 w 360 180 150 60 re S 366 186 138 48 re S 380 200 m 490 200 l 380 212 m 480 212 l 380 224 m 490 224 l S\n"), null));
            var request = new RenderPageRequest(0, ScanPdf.Width, ScanPdf.Height, 0);
            picture = ScanPdf.Scan(MessageCodec.DecodePageBitmap(e.RenderToPayload(request), request));
        }
        var (before, after) = Compare(ScanPdf.Document(null, ScanPdf.Text(ScanPdf.Lines)), ScanPdf.Document(picture, ScanPdf.Picture + ScanPdf.Layer(read)), ocr: false, what: "con una mala lectura guardada");
        Assert.True(before.Changes.Count >= 3);
        Assert.Single(after.Changes, c => c.Kind == ChangeKind.FigureAdded); // un timbre que está solo en la foto
        var change = Assert.Single(after.Changes, c => !c.IsFigure);
        Assert.Equal("450000", Text(after.Old, change.Old));
        Assert.False(change.Doubtful);
    }

    /// <summary>Otro documento con las mismas palabras y otra letra no se puede mirar: queda como lo leyó el OCR, sin dar nada por igual.</summary>
    [Fact]
    public void AnotherTypeface_IsNotTakenAsEqual()
    {
        string[] read = [.. ScanPdf.Lines];
        read[2] = read[2].Replace("450000", "480000", StringComparison.Ordinal);
        byte[] serif = MiniPdf.Build(
        [
            MiniPdf.Obj("<< /Type /Catalog /Pages 2 0 R >>"), MiniPdf.Obj("<< /Type /Pages /Count 1 /Kids [3 0 R] >>"),
            MiniPdf.Obj("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /Font << /F1 5 0 R >> >> /Contents 4 0 R >>"),
            MiniPdf.Stream("", ScanPdf.Text(read)), MiniPdf.Obj("<< /Type /Font /Subtype /Type1 /BaseFont /Times-Bold /Encoding /WinAnsiEncoding >>"),
        ]);
        byte[] picture;
        using (var e = new PdfEngine())
        {
            e.Open(new OpenDocumentRequest(serif, null));
            var request = new RenderPageRequest(0, ScanPdf.Width, ScanPdf.Height, 0);
            picture = ScanPdf.Scan(MessageCodec.DecodePageBitmap(e.RenderToPayload(request), request));
        }
        var (_, after) = Compare(ScanPdf.Document(null, ScanPdf.Text(ScanPdf.Lines)), ScanPdf.Document(picture, ScanPdf.Picture + ScanPdf.Layer(read)), ocr: false, what: "otra letra");
        Assert.Contains(after.Changes, c => Text(after.Old, c.Old).Contains("450000", StringComparison.Ordinal) && !c.Doubtful);
    }
}
