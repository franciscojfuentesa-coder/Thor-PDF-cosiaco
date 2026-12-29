using System.Security.Cryptography;
using ThorPdf.Core;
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

    /// <summary>
    /// Lo que agotaba la memoria con uno de 420 MB: un campo en cada página, todo leído y dos ocultaciones seguidas. Ninguna puede necesitar otra copia entera. Aquí es pequeño, y lo que
    /// se mira es el camino; la memoria se mide en LargeProtectionTests.
    /// </summary>
    [Fact]
    public void RedactingTwice_WithFieldsAndEverythingRead_NeverNeedsAnotherWholeCopy()
    {
        byte[] pdf = Document(12, pictures: true), withFields;
        using (var e = new PdfEngine())
        {
            e.Open(new OpenDocumentRequest(pdf, null));
            withFields = e.AddFormFields(new AddFormFieldsRequest([.. Enumerable.Range(0, 12).Select(i => new FormFieldProposal(FormFieldKind.Text, 0.1f, 0.8f, 0.3f, 0.03f, $"campo{i}", Page: i))]));
        }
        PdfEngine.WholeCopies.Clear();
        using var engine = new PdfEngine();
        engine.Open(new OpenDocumentRequest(withFields, null));
        Assert.Equal(12, engine.ListFormFields().Items.Length);
        for (int page = 0; page < 2; page++)
        {
            byte[] redacted = engine.Redact(new RedactRequest([new RedactArea(page, 0.05f, 0.05f, 0.9f, 0.3f)])).Pdf;
            Assert.True(redacted.Length > pdf.Length * 10 / 12, "Faltan fotos.");
        }
        _ = engine.Sanitize(new SanitizeRequest(RemoveComments: true, KeepOutline: true));
        _ = engine.Protect(new ProtectRequest("clave", "", true, true, true, true, true, true));
        Assert.Empty(PdfEngine.WholeCopies);
    }

    /// <summary>Con campos, todo leído y nada cambiado, PDFium escribe otra vez el documento entero: no puede quedar dos veces.</summary>
    [Fact]
    public void WithoutChanges_ThePicturesAreNotRepeated_EvenIfEverythingWasRead()
    {
        byte[] pdf = Document(12, pictures: true, fields: true);
        using var e = new PdfEngine();
        e.Open(new OpenDocumentRequest(pdf, null));
        Assert.Equal(12, e.ListFormFields().Items.Length);
        for (int i = 0; i < 12; i++) _ = Seen(e, i);
        byte[] saved = e.SaveWithChanges();
        Assert.True(saved.AsSpan().StartsWith(pdf));
        Assert.InRange(saved.Length - pdf.Length, 0, 10_000); // cada foto son 120.000
    }

    public enum Table { Classic, Stream, Both }

    /// <summary>
    /// Un PDF puede escribir una sola vez, para todas sus páginas, las fuentes, las fotos y el tamaño de la hoja. Al fijar los campos, PDFium no lo miraba: las demás páginas quedaban sin
    /// texto ni fotos y en tamaño carta.
    /// </summary>
    [Theory]
    [InlineData(Table.Classic, false)]
    [InlineData(Table.Classic, true)]
    [InlineData(Table.Stream, false)]
    [InlineData(Table.Stream, true)]
    [InlineData(Table.Both, false)]
    [InlineData(Table.Both, true)]
    public void FixingTheFields_KeepsWhatThePagesInherit(Table table, bool sanitize)
    {
        const int Pages = 5;
        byte[] pdf = Document(Pages, pictures: true, table, fields: true), copy;
        _ = QpdfDump.Uncompressed(pdf, null, strict: true);
        var before = new List<byte[]>();
        using (var e = new PdfEngine())
        {
            e.Open(new OpenDocumentRequest(pdf, null));
            Assert.Equal(Pages, e.ListFormFields().Items.Length);
            for (int i = 0; i < Pages; i++) before.Add(Seen(e, i));
            copy = sanitize
                ? e.Sanitize(new SanitizeRequest(RemoveComments: false, KeepOutline: true, FormCleanup.Flatten)).Pdf
                : e.Redact(new RedactRequest([new RedactArea(0, 0.05f, 0.05f, 0.9f, 0.3f)])).Pdf;
            for (int i = 0; i < Pages; i++) Assert.True(before[i].AsSpan().SequenceEqual(Seen(e, i)), "El documento abierto cambió.");
        }
        _ = QpdfDump.Uncompressed(copy, null, strict: true);
        using var made = new PdfEngine();
        var info = made.Open(new OpenDocumentRequest(copy, null));
        Assert.Equal(Pages, info.PageCount);
        Assert.Empty(made.ListFormFields().Items);
        for (int i = sanitize ? 0 : 1; i < Pages; i++)
        {
            Assert.Equal((500, 700), (info.Pages[i].WidthPt, info.Pages[i].HeightPt));
            Assert.Contains($"Hoja{i + 1}ficticia", made.ExtractText(new ExtractTextRequest(i)).Text);
            byte[] after = Seen(made, i);
            Assert.InRange(Enumerable.Range(0, after.Length).Count(k => Math.Abs(after[k] - before[i][k]) > 40), 0, after.Length / 100);
        }
    }

    private static byte[] Seen(PdfEngine e, int page) => e.RenderToPayload(new RenderPageRequest(page, 250, 350, 0)).AsSpan(0, MessageCodec.PageBitmapHeaderSize + 250 * 350 * 4).ToArray();

    /// <summary>El disco deja de responder con el documento abierto: PDFium omite lo que no pudo leer sin avisar, y la copia salía incompleta.</summary>
    [Fact]
    public async Task IfTheOriginalStopsBeingReadable_NoCopyIsDelivered()
    {
        byte[] pdf = Document(12, pictures: true);
        string path = Path.Combine(Path.GetTempPath(), $"thor-cortado-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(path, pdf);
        try
        {
            using var toEngine = new System.IO.Pipes.AnonymousPipeServerStream(System.IO.Pipes.PipeDirection.Out);
            using var fromEngine = new System.IO.Pipes.AnonymousPipeServerStream(System.IO.Pipes.PipeDirection.In);
            using var input = new System.IO.Pipes.AnonymousPipeClientStream(System.IO.Pipes.PipeDirection.In, toEngine.ClientSafePipeHandle);
            using var output = new System.IO.Pipes.AnonymousPipeClientStream(System.IO.Pipes.PipeDirection.Out, fromEngine.ClientSafePipeHandle);
            var loop = Task.Run(() => EngineLoop.RunAsync(input, output, new WorkerHello(MessageCodec.ProtocolVersion, [], []), () => throw new NotSupportedException()));
            Assert.Equal(MessageType.Hello, (await FrameIO.ReadAsync(fromEngine, Limits.MaxResponsePayloadBytes, default))!.Value.Type);

            byte[] redact = MessageCodec.Encode(new RedactRequest([new RedactArea(0, 0.05f, 0.05f, 0.9f, 0.3f)]));
            byte[] protect = MessageCodec.Encode(new ProtectRequest("clave", "", true, true, true, true, true, true));
            Assert.Equal(MessageType.DocumentInfo, (await OpenAsync()).Type);
            Assert.Equal(MessageType.RedactedDocument, (await AskAsync(MessageType.Redact, redact)).Type); // mientras se pueda leer, todo sigue igual

            Assert.Equal(MessageType.DocumentInfo, (await OpenAsync()).Type);
            using (var cut = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete)) cut.SetLength(pdf.Length / 3);
            foreach (var (type, request) in new[] { (MessageType.Redact, redact), (MessageType.Protect, protect), (MessageType.SaveDocument, MessageCodec.Encode(new SaveDocumentRequest())) })
            {
                var (answer, payload) = await AskAsync(type, request);
                Assert.True(answer == MessageType.Error, $"{type}: {answer} de {payload.Length} bytes");
            }
            await FrameIO.WriteAsync(toEngine, MessageType.Shutdown, ReadOnlyMemory<byte>.Empty, default);
            Assert.Equal(0, await loop);

            async Task<(MessageType Type, byte[] Payload)> AskAsync(MessageType type, byte[] payload)
            {
                await FrameIO.WriteAsync(toEngine, type, payload, default);
                return (await FrameIO.ReadAsync(fromEngine, Limits.MaxResponsePayloadBytes, default))!.Value;
            }
            Task<(MessageType Type, byte[] Payload)> OpenAsync()
            {
                var file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                long raw = file.DangerousGetHandle();
                file.SetHandleAsInvalid(); // ahora es del motor, como el que duplica la ventana
                return AskAsync(MessageType.OpenFileHandle, MessageCodec.Encode(new OpenFileHandleRequest(raw, pdf.Length, null)));
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static byte[] Document(int pages, bool pictures = false, Table table = Table.Classic, bool fields = false)
    {
        int first = 4 + 3 * pages; // los campos y sus dibujos, después de las fotos
        var objects = new List<byte[]>
        {
            MiniPdf.Obj(fields ? $"<< /Type /Catalog /Pages 2 0 R /AcroForm << /DA (/F1 12 Tf 0 g) /DR << /Font << /F1 3 0 R >> >> /Fields [{string.Join(' ', Enumerable.Range(0, pages).Select(i => $"{first + 2 * i} 0 R"))}] >> >>" : "<< /Type /Catalog /Pages 2 0 R >>"),
            MiniPdf.Obj($"<< /Type /Pages /Count {pages} /Kids [{string.Join(' ', Enumerable.Range(0, pages).Select(i => $"{4 + 2 * i} 0 R"))}] /MediaBox [0 0 {(fields ? "500 700" : "595 842")}] /Resources << /Font << /F1 3 0 R >> /XObject << {(pictures ? string.Join(' ', Enumerable.Range(0, pages).Select(i => $"/Im{i} {4 + 2 * pages + i} 0 R")) : "")} >> >> >>"),
            MiniPdf.Obj("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>"),
        };
        for (int i = 0; i < pages; i++)
        {
            objects.Add(MiniPdf.Obj($"<< /Type /Page /Parent 2 0 R /Contents {5 + 2 * i} 0 R {(fields ? $"/Annots [{first + 2 * i} 0 R] " : "")}>>"));
            objects.Add(MiniPdf.Stream("", $"BT /F1 14 Tf 72 760 Td (Hoja{i + 1}ficticia) Tj ET{(pictures ? $" q 400 0 0 400 72 200 cm /Im{i} Do Q" : "")}"));
        }
        for (int i = 0; i < pages && pictures; i++)
        {
            objects.Add(MiniPdf.Stream("/Type /XObject /Subtype /Image /Width 200 /Height 200 /ColorSpace /DeviceRGB /BitsPerComponent 8", RandomNumberGenerator.GetBytes(200 * 200 * 3)));
        }
        for (int i = 0; i < pages && fields; i++)
        {
            objects.Add(MiniPdf.Obj($"<< /Type /Annot /Subtype /Widget /FT /Tx /T (campo{i}) /V (Valor{i}) /F 4 /P {4 + 2 * i} 0 R /Rect [72 100 300 130] /DA (/F1 12 Tf 0 g) /AP << /N {first + 2 * i + 1} 0 R >> >>"));
            objects.Add(MiniPdf.Stream("/Type /XObject /Subtype /Form /BBox [0 0 228 30] /Resources << /Font << /F1 3 0 R >> >>", $"/Tx BMC BT /F1 12 Tf 4 10 Td (Valor{i}) Tj ET EMC"));
        }
        byte[] pdf = MiniPdf.Build(objects);
        if (table == Table.Classic) return pdf;

        // La misma tabla en un flujo, como desde PDF 1.5; «las dos» es la que se escribía para que también la leyeran los programas de antes.
        int start = pdf.AsSpan().LastIndexOf("\nxref\n"u8) + 1, count = objects.Count + 1;
        byte[] rows = new byte[(count + 1) * 7];
        for (int i = 0; i <= count; i++)
        {
            int offset = i == 0 ? 0 : i == count ? start : pdf.AsSpan().IndexOf(System.Text.Encoding.ASCII.GetBytes($"\n{i} 0 obj\n")) + 1;
            rows[i * 7] = (byte)(i == 0 ? 0 : 1);
            System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(rows.AsSpan(i * 7 + 1), offset);
        }
        byte[] stream = [.. MiniPdf.Obj($"{count} 0 obj\n"), .. MiniPdf.Stream($"/Type /XRef /W [1 4 2] /Size {count + 1} /Root 1 0 R", rows), .. MiniPdf.Obj("\nendobj\n")];
        if (table == Table.Stream) return [.. pdf[..start], .. stream, .. MiniPdf.Obj($"startxref\n{start}\n%%EOF\n")];
        string classic = System.Text.Encoding.Latin1.GetString(pdf[start..]);
        classic = classic[..classic.IndexOf("startxref", StringComparison.Ordinal)].Replace("/Root 1 0 R", $"/Root 1 0 R /XRefStm {start}", StringComparison.Ordinal).Replace($"/Size {count}", $"/Size {count + 1}", StringComparison.Ordinal);
        return [.. pdf[..start], .. stream, .. MiniPdf.Obj($"{classic}startxref\n{start + stream.Length}\n%%EOF\n")];
    }
}
