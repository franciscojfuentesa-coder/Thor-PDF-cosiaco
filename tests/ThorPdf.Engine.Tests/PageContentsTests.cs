using System.Runtime.InteropServices;
using ThorPdf.Core.Ipc;
using ThorPdf.Worker;
using Xunit;

namespace ThorPdf.Engine.Tests;

/// <summary>Una copia a la que le falta contenido no se entrega, aunque la página perdida no sea la que se cambió.</summary>
public sealed class PageContentsTests
{
    /// <summary>Las páginas heredan del documento la fuente, la foto y el tamaño de la hoja. Cada una con un campo.</summary>
    private static byte[] Shared(int pages, string mediaBox = "[0 0 300 500]") => MiniPdf.Build(
    [
        MiniPdf.Obj($"<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [{string.Join(' ', Enumerable.Range(0, pages).Select(i => $"{6 + i * 3} 0 R"))}] >> >>"),
        MiniPdf.Obj($"<< /Type /Pages /Count {pages} /MediaBox {mediaBox} /Resources << /Font << /F1 3 0 R >> /XObject << /Im 7 0 R >> >> /Kids [{string.Join(' ', Enumerable.Range(0, pages).Select(i => $"{4 + i * 3 + (i > 0 ? 1 : 0)} 0 R"))}] >>"),
        MiniPdf.Obj("<< /Type /Font /Subtype /Type1 /BaseFont /Times-Roman >>"),
        .. Enumerable.Range(0, pages).SelectMany(i => new[] { Page(i), Content(i), Field(i) }.Concat(i == 0 ? [Photo()] : [])),
    ]);

    private static int First(int i) => 4 + i * 3 + (i > 0 ? 1 : 0);
    private static byte[] Page(int i) => MiniPdf.Obj($"<< /Type /Page /Parent 2 0 R /Contents {First(i) + 1} 0 R /Annots [{First(i) + 2} 0 R] >>");
    private static byte[] Content(int i) => MiniPdf.Stream("", $"BT /F1 18 Tf 20 400 Td (Pagina {i + 1}) Tj ET q 50 0 0 50 20 200 cm /Im Do Q 0 0 10 10 re f");
    private static byte[] Field(int i) => MiniPdf.Obj($"<< /Type /Annot /Subtype /Widget /FT /Tx /T (c{i}) /V (Dato) /F 4 /Rect [20 20 120 40] /P {First(i)} 0 R /AP << /N 7 0 R >> >>");
    private static byte[] Photo() => MiniPdf.Stream("/Type /XObject /Subtype /Image /Width 1 /Height 1 /BitsPerComponent 8 /ColorSpace /DeviceGray", "a");

    private static NativeBuffer Native(byte[] pdf)
    {
        // Con sitio de sobra, como lo aparta el motor para lo que se agrega.
        IntPtr memory = Marshal.AllocHGlobal(pdf.Length + 1_000_000);
        Marshal.Copy(pdf, 0, memory, pdf.Length);
        return new NativeBuffer(memory, (nuint)pdf.Length) { Capacity = (nuint)pdf.Length + 1_000_000 };
    }

    /// <summary>El defecto de la 1.3.9, repuesto a propósito: fijar los campos sin escribir antes en cada página lo que hereda.</summary>
    [Fact]
    public void TheOldDefect_IsStopped()
    {
        using var library = new PdfEngine();
        var pdf = Native(Shared(3));
        var before = PdfEngine.ContentsOf(pdf);
        Assert.All(before, p => Assert.Equal((300f, 500f, 1, 1, 1), (p!.Width, p.Height, p.Texts, p.Images, p.Others)));
        Assert.All(before, p => Assert.Equal(["Times-Roman"], p!.Fonts));

        pdf = PdfEngine.Flattened(pdf, [0, 2]);
        var after = PdfEngine.ContentsOf(pdf);
        var stopped = Assert.Throws<EngineException>(() => PdfEngine.RequireSameContents(before, after));
        Assert.Equal(WorkerErrorCode.VerificationFailed, stopped.Code);
        Assert.Contains("la página 1 ", stopped.Message, StringComparison.Ordinal);
        PdfEngine.RequireSameContents([before[1]], [after[1]]);
        ((IDisposable)pdf).Dispose();
    }

    private static readonly PdfEngine.PageContents Full = new(300, 500, 4, 2, 3, ["A", "B"]);

    public static TheoryData<string, bool, bool> Cases => new()
    {
        { "igual", true, true }, { "más", true, true }, { "un texto menos", false, true }, { "una foto menos", false, true }, { "un dibujo menos", false, true }, { "otra fuente", false, true },
        { "otro tamaño", false, false }, { "sin textos", false, false }, { "sin fotos", false, false }, { "sin dibujos", false, false }, { "ilegible", false, false },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void WhatIsMissing_Counts_AndWhatIsAdded_DoesNot(string what, bool passes, bool passesIfEdited)
    {
        PdfEngine.PageContents? after = what switch
        {
            "igual" => Full with { },
            "más" => Full with { Texts = 5, Others = 9, Fonts = ["A", "B", "C"] },
            "un texto menos" => Full with { Texts = 3 },
            "una foto menos" => Full with { Images = 1 },
            "un dibujo menos" => Full with { Others = 2 },
            "otra fuente" => Full with { Fonts = ["A", "Helvetica"] },
            "otro tamaño" => Full with { Width = 612, Height = 792 },
            "sin textos" => Full with { Texts = 0 },
            "sin fotos" => Full with { Images = 0 },
            "sin dibujos" => Full with { Others = 0 },
            _ => null,
        };
        Check(passes, () => PdfEngine.RequireSameContents([Full, Full], [Full, after]));
        Check(passesIfEdited, () => PdfEngine.RequireSameContents([Full, Full], [Full, after], edited: i => i == 1));
        PdfEngine.RequireSameContents([Full, Full], [Full, after], replaced: i => i == 1);
        PdfEngine.RequireSameContents([Full, null], [Full, after]); // la original tampoco se podía leer
        Assert.Throws<EngineException>(() => PdfEngine.RequireSameContents([Full, Full], [Full]));

        static void Check(bool passes, Action action)
        {
            if (passes) action();
            else Assert.Throws<EngineException>(action);
        }
    }

    /// <summary>Las herramientas de verdad, sobre ese mismo documento: pasan, y ninguna página pierde nada.</summary>
    [Theory]
    [InlineData(3)]
    [InlineData(150)] // más de una parte
    public void EveryTool_KeepsEveryPage(int pages)
    {
        byte[] pdf = Shared(pages);
        using var e = new PdfEngine();
        e.Open(new OpenDocumentRequest(pdf, null));
        string[] texts = [.. Enumerable.Range(0, pages).Select(i => e.ExtractText(new ExtractTextRequest(i)).Text)];
        var copies = new List<byte[]>
        {
            e.Redact(new RedactRequest([new RedactArea(1, 0.05f, 0.1f, 0.9f, 0.5f)])).Pdf,
            e.Sanitize(new SanitizeRequest(true, true, FormCleanup.Flatten)).Pdf,
            e.Sanitize(new SanitizeRequest(true, true, FormCleanup.ClearValues)).Pdf,
            e.BuildDocument(new BuildDocumentRequest([.. Enumerable.Range(0, pages).Select(i => new PagePick(0, i, 0))])),
            e.SaveWithChanges(),
        };
        e.Dispose();
        for (int c = 0; c < copies.Count; c++)
        {
            using var copy = new PdfEngine();
            var info = copy.Open(new OpenDocumentRequest(copies[c], null));
            Assert.Equal(pages, info.Pages.Length);
            foreach (int i in new[] { 0, 2, pages - 1 })
            {
                Assert.Equal((300f, 500f), (info.Pages[i].WidthPt, info.Pages[i].HeightPt));
                Assert.Contains(texts[i].Trim(), copy.ExtractText(new ExtractTextRequest(i)).Text, StringComparison.Ordinal);
            }
        }
    }
}
