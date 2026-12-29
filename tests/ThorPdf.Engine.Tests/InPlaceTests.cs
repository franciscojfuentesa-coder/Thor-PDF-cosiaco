using System.Security.Cryptography;
using ThorPdf.Core.Ipc;
using ThorPdf.Worker;
using Xunit;

namespace ThorPdf.Engine.Tests;

/// <summary>
/// Ocultar, limpiar, proteger y crear campos agregan los cambios a continuación del documento abierto en vez de copiarlo. Ni una sola parte de lo abierto puede cambiar, y el resultado
/// debe llevar lo último que se hizo.
/// </summary>
public sealed class InPlaceTests
{
    [Fact]
    public void Memory_GrowsWithoutMoving_AndForgetsOnlyWhatWasAdded()
    {
        const int Document = 10_001, Added = 9 * 1024 * 1024;
        var memory = new GrowableMemory(Document, Document + Added);
        try
        {
            IntPtr start = memory.Pointer;
            byte[] original = RandomNumberGenerator.GetBytes(Document);
            System.Runtime.InteropServices.Marshal.Copy(original, 0, start, Document);
            for (int round = 0; round < 3; round++)
            {
                Assert.False(memory.Ensure(Document + Added + 1L));
                Assert.True(memory.Ensure(Document + 5));
                Assert.True(memory.Ensure(Document + Added));
                Bytes(memory, Document, Added).Fill(0xAB);
                memory.Shrink(Document + 100);
                Assert.True(Bytes(memory, Document, 100).IndexOfAnyExcept((byte)0xAB) < 0);
                Assert.True(memory.Ensure(Document + Added));
                Assert.True(Bytes(memory, Document + 100, Added - 100).IndexOfAnyExcept((byte)0) < 0); // lo que se devolvió quedó borrado
                memory.Forget();
                Assert.Equal(start, memory.Pointer);
                Assert.True(Bytes(memory, 0, Document).SequenceEqual(original));
            }
        }
        finally
        {
            memory.Free();
            memory.Free(); // dos veces no hace nada
        }

        static unsafe Span<byte> Bytes(GrowableMemory memory, int from, int length) => new((byte*)memory.Pointer + from, length);
    }

    /// <summary>Una tras otra en el mismo motor, con cambios sin guardar: cada una los lleva, y el documento abierto sigue sirviendo.</summary>
    [Fact]
    public void EveryTool_CarriesTheChanges_AndLeavesTheOpenDocumentAsItWas()
    {
        var results = new List<(byte[] Pdf, string? Password, string[] Notes)>();
        using var e = new PdfEngine();
        e.Open(new OpenDocumentRequest(Document(4), null));
        string[] texts = [.. Enumerable.Range(0, 4).Select(i => e.ExtractText(new ExtractTextRequest(i)).Text)];
        for (int round = 1; round <= 2; round++)
        {
            e.AddNote(new AddNoteRequest(1, 0.5f, 0.5f, 0xFFCC00, $"Nota {round}"));
            var expected = Enumerable.Range(1, round).Select(i => $"Nota {i}").ToArray();
            byte[] redacted = e.Redact(new RedactRequest([new RedactArea(0, 0.05f, 0.05f, 0.9f, 0.3f)])).Pdf;
            byte[] clean = e.Sanitize(new SanitizeRequest(RemoveComments: false, KeepOutline: true)).Pdf;
            byte[] locked = e.Protect(new ProtectRequest("clave", "", true, true, true, true, true, true));
            byte[] fields = e.AddFormFields(new AddFormFieldsRequest([new FormFieldProposal(FormFieldKind.Text, 0.1f, 0.8f, 0.3f, 0.03f, "campo", Page: 2)]));
            Assert.Equal(expected, Notes(e));
            Assert.Equal(texts, Enumerable.Range(0, 4).Select(i => e.ExtractText(new ExtractTextRequest(i)).Text));
            byte[] saved = e.SaveWithChanges();
            results.Add((redacted, null, expected));
            results.Add((clean, null, expected));
            results.Add((locked, "clave", expected));
            results.Add((fields, null, expected));
            results.Add((saved, null, expected));
        }
        e.Dispose(); // dos motores a la vez hacen caer a PDFium
        foreach (var (pdf, password, expected) in results)
        {
            using var copy = new PdfEngine();
            Assert.Equal(4, copy.Open(new OpenDocumentRequest(pdf, password)).PageCount);
            Assert.Equal(expected, Notes(copy));
            Assert.Equal(texts[3], copy.ExtractText(new ExtractTextRequest(3)).Text);
        }

        static string[] Notes(PdfEngine e) => [.. e.ListAnnotations().Items.Where(a => a.Contents.StartsWith("Nota", StringComparison.Ordinal)).Select(a => a.Contents)];
    }

    private static byte[] Document(int pages)
    {
        var objects = new List<byte[]>
        {
            MiniPdf.Obj("<< /Type /Catalog /Pages 2 0 R >>"),
            MiniPdf.Obj($"<< /Type /Pages /Count {pages} /Kids [{string.Join(' ', Enumerable.Range(0, pages).Select(i => $"{4 + 2 * i} 0 R"))}] /MediaBox [0 0 595 842] /Resources << /Font << /F1 3 0 R >> >> >>"),
            MiniPdf.Obj("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>"),
        };
        for (int i = 0; i < pages; i++)
        {
            objects.Add(MiniPdf.Obj($"<< /Type /Page /Parent 2 0 R /Contents {5 + 2 * i} 0 R >>"));
            objects.Add(MiniPdf.Stream("", $"BT /F1 14 Tf 72 760 Td (Hoja{i + 1}ficticia) Tj ET"));
        }
        return MiniPdf.Build(objects);
    }
}
