using System.Diagnostics;
using ThorPdf.Core.Comparison;
using ThorPdf.Core.Ipc;
using ThorPdf.Core.Pdf;
using ThorPdf.Worker;
using Xunit;
using Xunit.Abstractions;

namespace ThorPdf.Engine.Tests;

/// <summary>
/// El comparador con PDF de verdad (carpeta Pares, hechos con <c>tools/desarrollo/comparador/pares.py</c>): un mismo contrato inventado, escrito por LibreOffice, reportlab y PyMuPDF
/// con otra letra, otros márgenes, dos columnas y palabras cortadas, y el mismo con seis cambios sembrados.
/// </summary>
public sealed class ComparisonPairTests(ITestOutputHelper output)
{
    private static ComparedText Read(string name) => Read(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Pares", name + ".pdf")));

    private static ComparedText Read(byte[] pdf)
    {
        using var e = new PdfEngine();
        int pages = e.Open(new OpenDocumentRequest(pdf, null)).PageCount;
        var text = new ComparedText();
        // «Reading»: mirar no exige permiso para copiar.
        for (int i = 0; i < pages; i++) text.Add(e.GetPageContent(new ExtractTextRequest(i, true)));
        return text.Finish();
    }

    private ComparisonResult Compare(string old, string @new)
    {
        var result = DocumentComparison.Compare(Read(old), Read(@new));
        output.WriteLine($"{old} ({result.Old.PageCount} pág., {result.Old.Running.Count} encabezados) → {@new} ({result.New.PageCount} pág., {result.New.Running.Count}): {result.Changes.Count} cambios");
        foreach (var c in result.Changes) output.WriteLine($"  {c.Kind}: «{Short(result.Old, c.Old)}{c.OldRunning?.Text}» → «{Short(result.New, c.New)}{c.NewRunning?.Text}»");
        return result;
    }

    private static string Text(ComparedText text, WordSpan span) => string.Join(' ', text.Words.Skip(span.Start).Take(span.Length).Select(w => w.Text));

    private static string Short(ComparedText text, WordSpan span) => Text(text, span) is { Length: > 120 } s ? s[..60] + " … " + s[^50..] : Text(text, span);

    [Theory]
    [InlineData("base-otros-margenes")]
    [InlineData("base-columnas")]
    [InlineData("base-reportlab")]
    [InlineData("base-pymupdf")]
    public void TheSameTextFromAnotherProgram_HasNoDifferences(string other)
    {
        Assert.Empty(Compare("base-libreoffice", other).Changes);
        Assert.Empty(Compare(other, "base-libreoffice").Changes);
    }

    [Theory]
    [InlineData("base-libreoffice", "cambiada-libreoffice")]
    [InlineData("base-reportlab", "cambiada-reportlab")]
    [InlineData("base-columnas", "cambiada-columnas")]
    [InlineData("base-reportlab", "cambiada-libreoffice")]
    [InlineData("base-pymupdf", "cambiada-columnas")]
    public void TheSixPlantedChanges_AreFound_AndNothingElse(string old, string @new)
    {
        var result = Compare(old, @new);
        var by = result.Changes.ToLookup(c => c.Kind);
        Assert.Contains(by[ChangeKind.Modified], c => Text(result.New, c.New) == "PALABRANUEVA");
        Assert.Contains(by[ChangeKind.Modified], c => Text(result.New, c.New) == "9.999");
        Assert.Contains(by[ChangeKind.Modified], c => Text(result.New, c.New).Contains("lista escrito de nuevo", StringComparison.Ordinal));
        Assert.StartsWith("Este párrafo es nuevo", Text(result.New, Assert.Single(by[ChangeKind.Added]).New), StringComparison.Ordinal);
        Assert.InRange(Assert.Single(by[ChangeKind.Removed]).Old.Length, 32, 80);
        Assert.InRange(Assert.Single(by[ChangeKind.Moved]).Old.Length, 32, 80);
        Assert.Equal(6, result.Changes.Count);
    }

    [Fact]
    public void ReadingTwoThousandPages_IsMeasured()
    {
        var clock = Stopwatch.StartNew();
        var text = Read(TestDocument.Build(2000));
        output.WriteLine($"[MEDICION] Leer para comparar 2.000 páginas: {clock.ElapsedMilliseconds} ms, {text.Words.Count:N0} palabras");
        Assert.Equal(2000, text.PageCount);
    }
}
