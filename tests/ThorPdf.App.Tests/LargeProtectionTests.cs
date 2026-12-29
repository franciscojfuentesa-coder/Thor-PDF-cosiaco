using System.Diagnostics;
using System.IO;
using System.Text;
using ThorPdf.App.Engine;
using ThorPdf.Core.Ipc;
using Xunit;

namespace ThorPdf.App.Tests;

/// <summary>
/// Proteger, limpiar, ocultar y comprimir un PDF de más de 400 MB con el motor aislado de verdad y su máximo de 2 GiB. En la 1.3.9 terminaban en «std::bad_alloc»:
/// se vio con uno de 426 MB, y los tres primeros ya fallaban con 300.
/// </summary>
public sealed class LargeProtectionTests : IDisposable
{
    private const int Megabytes = 420, Pages = 100;
    private const string Password = "ficticia";
    private readonly string _file = Path.Combine(Path.GetTempPath(), $"thor-grande-{Guid.NewGuid():N}.pdf");

    [Fact]
    public async Task AVeryLargeDocument_CanBeProtected_Cleaned_Redacted_AndCompressed()
    {
        WriteLarge(_file);
        long size = new FileInfo(_file).Length;
        using var file = File.OpenHandle(_file);

        byte[] locked = await RunAsync("Proteger", async e => await e.ProtectAsync(new ProtectRequest(Password, "", true, false, false, false, false, false), default));
        await using (var reader = await RenderClient.StartAsync(probeDirectory: null, default))
        {
            var info = await reader.OpenAsync(locked, Password, default);
            Assert.True(info.IsEncrypted && !info.CanCopy);
            Assert.Equal(Pages, info.PageCount);
        }

        byte[] clean = await RunAsync("Limpiar", async e => (await e.SanitizeAsync(new SanitizeRequest(RemoveComments: true, KeepOutline: true), default)).Pdf);
        Assert.InRange(clean.LongLength, size * 9 / 10, size * 11 / 10);

        byte[] redacted = await RunAsync("Ocultar", async e => (await e.RedactAsync(new RedactRequest([new RedactArea(0, 0.1f, 0.1f, 0.4f, 0.2f)]), default)).Pdf);
        Assert.InRange(redacted.LongLength, size * 9 / 10, size * 11 / 10); // solo una de las cien páginas pasa a imagen

        byte[] small = await RunAsync("Comprimir", async e => (await e.CompressAsync(new CompressRequest(72, 50), default)).Pdf);
        Assert.InRange(small.LongLength, 1, size / 2);

        // Con un campo en cada página y ya leído entero, como queda en la ventana después de crear un formulario o de un OCR: el documento vive en la memoria del motor.
        byte[] withFields = await RunAsync("Crear campos en", async e => await e.AddFormFieldsAsync(new AddFormFieldsRequest(
            [.. Enumerable.Range(0, Pages).Select(i => new FormFieldProposal(FormFieldKind.Text, 0.1f, 0.9f, 0.3f, 0.03f, $"campo{i + 1}", Page: i))]), default));
        await using (var open = await RenderClient.StartAsync(probeDirectory: null, default))
        {
            await open.OpenAsync(withFields, null, default);
            Array.Clear(withFields);
            Assert.Equal(Pages, (await open.ListFormFieldsAsync(default)).Items.Length);
            using var peak = new LargeConversionTests.Peak(open.ProcessId);
            for (int page = 0; page < 2; page++) // sin cerrarlo entre una y otra
            {
                var made = await open.RedactAsync(new RedactRequest([new RedactArea(page, 0.1f, 0.1f, 0.4f, 0.2f)]), default);
                Assert.InRange(made.Pdf.LongLength, size * 9 / 10, size * 11 / 10);
            }
            DocumentNoticesTests.Report($"Ocultar dos veces en un PDF de {Megabytes} MB con un campo en cada página, abierto desde la memoria: memoria privada de más en el motor, {peak.Stop().Engine:0} MB.");
            // Y las demás que lo reescriben, en ese mismo motor y con todo leído.
            using var others = new LargeConversionTests.Peak(open.ProcessId);
            Assert.InRange((await open.SanitizeAsync(new SanitizeRequest(RemoveComments: true, KeepOutline: true), default)).Pdf.LongLength, size * 9 / 10, size * 11 / 10);
            Assert.InRange((await open.ProtectAsync(new ProtectRequest(Password, "", true, false, false, false, false, false), default)).LongLength, size * 9 / 10, size * 11 / 10);
            Assert.InRange((await open.AddFormFieldsAsync(new AddFormFieldsRequest([new FormFieldProposal(FormFieldKind.Text, 0.5f, 0.9f, 0.3f, 0.03f, "otro", Page: 0)]), default)).LongLength, size * 9 / 10, size * 11 / 10);
            DocumentNoticesTests.Report($"Limpiar, proteger y crear otro campo a continuación, sin cerrarlo: memoria privada de más en el motor, {others.Stop().Engine:0} MB.");
        }

        // Un motor por trabajo, como al abrir el documento y elegir la herramienta.
        async Task<byte[]> RunAsync(string name, Func<RenderClient, Task<byte[]>> job)
        {
            await using var engine = await RenderClient.StartAsync(probeDirectory: null, default);
            Assert.Equal(Pages, (await engine.OpenFileAsync(file, size, null, default)).PageCount);
            using var peak = new LargeConversionTests.Peak(engine.ProcessId);
            var clock = Stopwatch.StartNew();
            byte[] result = await job(engine);
            clock.Stop();
            DocumentNoticesTests.Report($"{name} un PDF de {Megabytes} MB: {clock.Elapsed.TotalSeconds:0.0} s; memoria privada de más en el motor, {peak.Stop().Engine:0} MB.");
            return result;
        }
    }

    /// <summary>Páginas con una imagen de ruido, que no se puede comprimir, escritas de a una para no armar el archivo en memoria.</summary>
    private static void WriteLarge(string path)
    {
        const int Width = 1024, Height = Megabytes * 1024 / Pages / 3;
        var noise = new byte[Width * Height * 3];
        var random = new Random(20261229);
        var offsets = new List<long>();
        using var output = File.Create(path);
        void Write(string text) => output.Write(Encoding.Latin1.GetBytes(text));
        void Add(string dictionary, byte[]? stream = null)
        {
            offsets.Add(output.Position);
            Write($"{offsets.Count} 0 obj\n{dictionary}\n");
            if (stream is not null) { Write("stream\n"); output.Write(stream); Write("\nendstream\n"); }
            Write("endobj\n");
        }
        Write("%PDF-1.7\n");
        Add("<</Type/Catalog/Pages 2 0 R>>");
        Add($"<</Type/Pages/Count {Pages}/Kids[{string.Join(' ', Enumerable.Range(0, Pages).Select(i => $"{4 + 3 * i} 0 R"))}]>>");
        Add("<</Type/Font/Subtype/Type1/BaseFont/Helvetica>>");
        for (int i = 0; i < Pages; i++)
        {
            byte[] content = Encoding.Latin1.GetBytes($"q 500 0 0 700 50 50 cm /I Do Q BT /F 12 Tf 80 720 Td (Dato ficticio {i + 1}) Tj ET");
            Add($"<</Type/Page/Parent 2 0 R/MediaBox[0 0 595 842]/Contents {5 + 3 * i} 0 R/Resources<</Font<</F 3 0 R>>/XObject<</I {6 + 3 * i} 0 R>>>>>>");
            Add($"<</Length {content.Length}>>", content);
            random.NextBytes(noise);
            Add($"<</Type/XObject/Subtype/Image/Width {Width}/Height {Height}/BitsPerComponent 8/ColorSpace/DeviceRGB/Length {noise.Length}>>", noise);
        }
        long table = output.Position;
        Write($"xref\n0 {offsets.Count + 1}\n0000000000 65535 f \n");
        foreach (long offset in offsets) Write($"{offset:D10} 00000 n \n");
        Write($"trailer\n<</Size {offsets.Count + 1}/Root 1 0 R>>\nstartxref\n{table}\n%%EOF\n");
    }

    public void Dispose()
    {
        try { File.Delete(_file); } catch (IOException) { }
    }
}
