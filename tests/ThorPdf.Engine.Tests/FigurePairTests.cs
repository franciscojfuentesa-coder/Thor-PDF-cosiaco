using ThorPdf.Core.Comparison;
using ThorPdf.Core.Ipc;
using ThorPdf.Core.Pdf;
using ThorPdf.Worker;
using Xunit;
using Xunit.Abstractions;

namespace ThorPdf.Engine.Tests;

/// <summary>
/// Comparar imágenes con PDF de verdad (carpeta Pares, hechos con <c>tools/desarrollo/comparador/figuras.py</c>): ocho figuras inventadas, guardadas por dos programas, con otra
/// calidad, otro tamaño, otra hoja y giradas; y las mismas con un cambio cada una.
/// </summary>
public sealed class FigurePairTests(ITestOutputHelper output)
{
    private static byte[] Pdf(string name) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Pares", name + ".pdf"));

    private static (ComparedText Text, List<FigureLook?> Looks) Read(byte[] pdf)
    {
        using var e = new PdfEngine();
        int pages = e.Open(new OpenDocumentRequest(pdf, null)).PageCount;
        var text = new ComparedText();
        for (int i = 0; i < pages; i++) text.Add(e.GetPageContent(new ExtractTextRequest(i, true)));
        return (text.Finish(), [.. text.Figures.Select(f => (FigureLook?)Look(e, f))]);
    }

    private static FigureLook Look(PdfEngine e, ComparedFigure f) => FigureLook.From(e.RenderPart(f.Request())[MessageCodec.PageBitmapHeaderSize..]);

    private ComparisonResult Compare(byte[] old, byte[] @new)
    {
        var (a, b) = (Read(old), Read(@new));
        var result = FigureComparison.Add(DocumentComparison.Compare(a.Text, b.Text), a.Looks, b.Looks);
        foreach (var c in result.Changes) output.WriteLine($"{c.Kind}: {c.OldPage + 1} → {c.NewPage + 1}, en {c.OldFigures.Count} y {c.NewFigures.Count}");
        output.WriteLine($"{result.Figures}");
        return result;
    }

    [Theory]
    [InlineData("figuras-base", "figuras-iguales-1")]
    [InlineData("figuras-iguales-2", "figuras-base")]
    [InlineData("figuras-iguales-1", "figuras-iguales-2")]
    public void TheSamePicturesSavedByAnotherProgram_AreNotChanges(string old, string @new)
    {
        var result = Compare(Pdf(old), Pdf(@new));
        Assert.Empty(result.Changes);
        Assert.Equal(new FigureTotals(8, 8, 8, 0), result.Figures); // se ven igual, y se dice que no lo son punto por punto
    }

    [Fact]
    public void ACopy_IsIdentical()
    {
        var result = Compare(Pdf("figuras-base"), Pdf("figuras-base"));
        Assert.Empty(result.Changes);
        Assert.Equal(new FigureTotals(8, 8, 0, 0), result.Figures);
    }

    /// <summary>
    /// De las ocho, la séptima cambia una sola cifra en una hoja escaneada: es menos de lo que cambia al guardarla otra vez, así que no se puede señalar. Pero no se da por igual.
    /// </summary>
    [Theory]
    [InlineData("figuras-base", 1)]
    [InlineData("figuras-iguales-1", 1)]
    [InlineData("figuras-iguales-2", 1)]
    public void EveryVisibleChange_IsFound_OnItsPage(string old, int nearly)
    {
        var result = Compare(Pdf(old), Pdf("figuras-cambiadas"));
        Assert.All(result.Changes, c => Assert.Equal(ChangeKind.FigureModified, c.Kind));
        Assert.Equal([0, 1, 2, 3, 4, 5, 7], result.Changes.Select(c => c.NewPage));
        Assert.All(result.Changes, c => Assert.Equal(c.OldPage, c.NewPage));
        Assert.Equal(nearly, result.Figures!.Nearly);
    }

    /// <summary>Una página nueva al medio corre las demás, y un logotipo repetido es una sola cosa.</summary>
    [Fact]
    public void AnInsertedPicture_AndALogoOnEveryPage()
    {
        // Con texto en la hoja: sin él, se compara la página entera.
        byte[] old = Pictures(["foto1", "foto2", "foto3", "foto4"], logo: "azul"), @new = Pictures(["foto1", "nueva", "foto2", "foto3", "foto4"], logo: "azul");
        var added = Only(old, @new);
        Assert.Equal((ChangeKind.FigureAdded, 1), (added.Kind, added.NewPage));
        var removed = Only(@new, old);
        Assert.Equal((ChangeKind.FigureRemoved, 1), (removed.Kind, removed.OldPage));

        var changed = Only(old, Pictures(["foto1", "foto2", "foto3", "foto4"], logo: "rojo"));
        Assert.Equal((ChangeKind.FigureModified, 4, 4), (changed.Kind, changed.OldFigures.Count, changed.NewFigures.Count));

        var moved = Only(old, Pictures(["foto2", "foto3", "foto4", "foto1"], logo: "azul"));
        Assert.Equal((ChangeKind.FigureMoved, 0, 3), (moved.Kind, moved.OldPage, moved.NewPage));

        var missing = Only(old, Pictures(["foto1", "foto2", "foto3", "foto4"], logo: "azul", without: 2));
        Assert.Equal((ChangeKind.FigureRemoved, 2), (missing.Kind, missing.NewPage));
        Assert.Equal([2], missing.Missing);

        DocumentChange Only(byte[] a, byte[] b) => Assert.Single(Compare(a, b).Changes, c => c.IsFigure);
    }

    /// <summary>Una imagen de color liso con una franja, distinta para cada nombre, y un logotipo arriba.</summary>
    private static byte[] Pictures(string[] names, string logo, int without = -1)
    {
        var objects = new List<byte[]> { MiniPdf.Obj("<< /Type /Catalog /Pages 2 0 R >>"), MiniPdf.Obj($"<< /Type /Pages /Kids [{string.Join(' ', names.Select((_, i) => $"{4 + i * 2} 0 R"))}] /Count {names.Length} >>"),
            MiniPdf.Obj("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>") };
        for (int i = 0; i < names.Length; i++)
        {
            int n = names[i].Sum(c => c);
            string color = System.FormattableString.Invariant($"{n * 37 % 100 / 100.0:0.00} {n * 61 % 100 / 100.0:0.00} {n * 83 % 100 / 100.0:0.00} rg");
            string content = $"{color} 100 300 300 200 re f 0 0 0 rg {120 + n % 7 * 30} 320 {20 + n % 5 * 12} 160 re f " + (i == without ? "" : $"{(logo == "azul" ? "0 0 1" : "1 0 0")} rg 480 760 60 40 re f 0 g 500 770 20 20 re f ") + $"BT /F1 12 Tf 100 240 Td (Texto de {names[i]}, con el mismo largo en cada hoja) Tj ET";
            objects.Add(MiniPdf.Obj($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /Font << /F1 3 0 R >> >> /Contents {5 + i * 2} 0 R >>"));
            objects.Add(MiniPdf.Stream("", content));
        }
        return MiniPdf.Build(objects);
    }

    /// <summary>Mirar no exige permiso para copiar; llevarse la imagen, sí.</summary>
    [Fact]
    public void LookingAtARestrictedDocument_IsAllowed()
    {
        using var e = new PdfEngine();
        e.Open(new OpenDocumentRequest(Pdf("figuras-base"), null));
        byte[] locked = e.Protect(new ProtectRequest("", "clave", false, false, false, false, false, false));
        e.Open(new OpenDocumentRequest(locked, null));
        var request = new ComparedFigure(0, 0.2f, 0.2f, 0.4f, 0.3f).Request();
        Assert.True(request.Reading);
        Assert.NotEmpty(e.RenderPart(request));
        Assert.Throws<EngineException>(() => e.RenderPart(request with { Reading = false }));
    }
}
