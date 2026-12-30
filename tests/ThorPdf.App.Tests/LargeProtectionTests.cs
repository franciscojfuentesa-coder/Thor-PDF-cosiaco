using System.Diagnostics;
using System.IO;
using System.Text;
using ThorPdf.App.Engine;
using ThorPdf.Core.Ipc;
using ThorPdf.Engine.Tests;
using Xunit;

namespace ThorPdf.App.Tests;

/// <summary>
/// Proteger, limpiar, ocultar y comprimir un PDF de más de 400 MB con el motor aislado de verdad y su máximo de 2 GiB. En la 1.3.9 terminaban en «std::bad_alloc»:
/// se vio con uno de 426 MB, y los tres primeros ya fallaban con 300.
/// </summary>
[Collection("Preferencias")] // no a la vez que otras pruebas con motores
public sealed class LargeProtectionTests : IDisposable
{
    private const int Megabytes = 420, Pages = 100;
    private const string Password = "ficticia";
    private readonly string _file = Path.Combine(Path.GetTempPath(), $"thor-grande-{Guid.NewGuid():N}.pdf");
    private string FileWithFields => _file + ".campos.pdf";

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

        // Buscar lo tapado recorre todas las páginas y las dibuja: no puede ir juntando sus fotos.
        await RunAsync("Buscar lo tapado en", async e =>
        {
            for (int page = 0; page < Pages; page++) await e.FindHiddenContentAsync(page, default);
            return [];
        });

        byte[] clean = await RunAsync("Limpiar", async e => (await e.SanitizeAsync(new SanitizeRequest(RemoveComments: true, KeepOutline: true), default)).Pdf);
        Assert.InRange(clean.LongLength, size * 9 / 10, size * 11 / 10);

        byte[] redacted = await RunAsync("Ocultar", async e => (await e.RedactAsync(new RedactRequest([new RedactArea(0, 0.1f, 0.1f, 0.4f, 0.2f)]), default)).Pdf);
        Assert.InRange(redacted.LongLength, size * 9 / 10, size * 11 / 10); // solo una de las cien páginas pasa a imagen

        byte[] small = await RunAsync("Comprimir", async e => (await e.CompressAsync(new CompressRequest(72, 50), default)).Pdf);
        Assert.InRange(small.LongLength, 1, size / 2);

        // Con un campo en cada página y ya leído entero, como queda en la ventana después de crear un formulario o de un OCR: el documento vive en la memoria del motor.
        byte[] withFields = await RunAsync("Crear campos en", async e => await e.AddFormFieldsAsync(Fields(), default));
        await using (var open = await RenderClient.StartAsync(probeDirectory: null, default))
        {
            await StageAsync("Con campos, desde la memoria: abrir", open, () => open.OpenAsync(withFields, null, default));
            Array.Clear(withFields);
            Assert.Equal(Pages, (await StageAsync("Con campos, desde la memoria: leer los campos", open, () => open.ListFormFieldsAsync(default))).Items.Length);
            await RedactTwiceAsync("Con campos, desde la memoria", open, size); // sin cerrarlo entre una y otra
            // Y las demás que lo reescriben, en ese mismo motor y con todo leído.
            long cleaned = (await StageAsync("A continuación: limpiar", open, () => open.SanitizeAsync(new SanitizeRequest(RemoveComments: true, KeepOutline: true), default))).Pdf.LongLength;
            Assert.InRange(cleaned, size * 9 / 10, size * 11 / 10);
            long fixedForm = (await StageAsync("A continuación: limpiar fijando el formulario", open,
                () => open.SanitizeAsync(new SanitizeRequest(RemoveComments: true, KeepOutline: true, FormCleanup.Flatten), default))).Pdf.LongLength;
            Assert.InRange(fixedForm, size * 9 / 10, size * 11 / 10);
            long again = (await StageAsync("A continuación: proteger", open, () => open.ProtectAsync(new ProtectRequest(Password, "", true, false, false, false, false, false), default))).LongLength;
            Assert.InRange(again, size * 9 / 10, size * 11 / 10);
            long another = (await StageAsync("A continuación: crear otro campo", open,
                () => open.AddFormFieldsAsync(new AddFormFieldsRequest([new FormFieldProposal(FormFieldKind.Text, 0.5f, 0.9f, 0.3f, 0.03f, "otro", Page: 0)]), default))).LongLength;
            Assert.InRange(another, size * 9 / 10, size * 11 / 10);
            // Insertarle un formulario de otro archivo (INC-001): siguen los campos de los dos.
            var form = await open.LoadSourceAsync(MiniPdf.FormDocument(), null, default);
            PagePick[] pages = [.. Enumerable.Range(0, 50).Select(i => new PagePick(0, i, 0)), new PagePick(form.SourceId, 0, 0), .. Enumerable.Range(50, 50).Select(i => new PagePick(0, i, 0))];
            byte[] joined = await StageAsync("A continuación: insertar un formulario de otro archivo", open, () => open.BuildDocumentAsync(new BuildDocumentRequest(pages), default));
            Assert.InRange(joined.LongLength, size * 9 / 10, size * 11 / 10);
            await using var reader = await RenderClient.StartAsync(probeDirectory: null, default);
            var info = await StageAsync("Con el formulario insertado: abrir", reader, () => reader.OpenAsync(joined, null, default));
            Assert.Equal((Pages + 1, FormKind.AcroForm), (info.PageCount, info.Form));
            var fields = await StageAsync("Con el formulario insertado: leer los campos", reader, () => reader.ListFormFieldsAsync(default));
            Assert.Equal(Pages + 1, fields.Items.Length);
            Assert.Equal((50, MiniPdf.FieldSecret), fields.Items.Where(f => f.Name == "nombre").Select(f => (f.PageIndex, f.Value)).Single());
        }

        // Un motor por trabajo, como al abrir el documento y elegir la herramienta.
        async Task<byte[]> RunAsync(string name, Func<RenderClient, Task<byte[]>> job)
        {
            await using var engine = await RenderClient.StartAsync(probeDirectory: null, default);
            Assert.Equal(Pages, (await engine.OpenFileAsync(file, size, null, default)).PageCount);
            return await StageAsync($"{name} un PDF de {Megabytes} MB", engine, () => job(engine));
        }
    }

    /// <summary>
    /// Ocultar dos veces el mismo documento, abierto de todas las maneras en que puede estarlo: leído del disco o en la memoria del motor (después de un OCR o de crear campos), con un
    /// formulario o sin él, y con todas sus páginas ya leídas o no. PDFium guarda las fotos de cada página que lee, y por eso el consumo cambia mucho de una a otra.
    /// </summary>
    [Fact]
    public async Task RedactingTwice_FitsInTheEngine_HoweverTheDocumentWasOpened()
    {
        WriteLarge(_file);
        long size = new FileInfo(_file).Length;
        foreach (bool withFields in new[] { false, true })
        {
            if (withFields)
            {
                byte[] made;
                await using (var maker = await RenderClient.StartAsync(probeDirectory: null, default))
                {
                    using var source = File.OpenHandle(_file);
                    await maker.OpenFileAsync(source, size, null, default);
                    made = await maker.AddFormFieldsAsync(Fields(), default);
                }
                await File.WriteAllBytesAsync(FileWithFields, made); // otro archivo: el motor que lo hizo puede estar cerrando todavía el primero
            }
            string path = withFields ? FileWithFields : _file;
            using var file = File.OpenHandle(path);
            long length = new FileInfo(path).Length;
            foreach (bool fromMemory in new[] { false, true })
            {
                foreach (bool listed in new[] { false, true })
                {
                    string name = $"{(withFields ? "Con" : "Sin")} campos, desde {(fromMemory ? "la memoria" : "el disco")}, {(listed ? "todo leído" : "sin leer los campos")}";
                    await using var engine = await RenderClient.StartAsync(probeDirectory: null, default);
                    Assert.Equal(Pages, (await StageAsync($"{name}: abrir", engine,
                        async () => fromMemory ? await engine.OpenAsync(await File.ReadAllBytesAsync(path), null, default) : await engine.OpenFileAsync(file, length, null, default))).PageCount);
                    if (listed)
                    {
                        Assert.Equal(withFields ? Pages : 0, (await StageAsync($"{name}: leer los campos", engine, () => engine.ListFormFieldsAsync(default))).Items.Length);
                    }
                    await RedactTwiceAsync(name, engine, size);
                }
            }
        }
    }

    private static AddFormFieldsRequest Fields() => new([.. Enumerable.Range(0, Pages).Select(i => new FormFieldProposal(FormFieldKind.Text, 0.1f, 0.9f, 0.3f, 0.03f, $"campo{i + 1}", Page: i))]);

    private static async Task RedactTwiceAsync(string name, RenderClient engine, long size)
    {
        for (int page = 0; page < 2; page++)
        {
            int index = page;
            var made = await StageAsync($"{name}: ocultar {(page == 0 ? "la primera" : "la segunda")} vez", engine,
                () => engine.RedactAsync(new RedactRequest([new RedactArea(index, 0.1f, 0.1f, 0.4f, 0.2f)]), default));
            Assert.InRange(made.Pdf.LongLength, size * 9 / 10, size * 11 / 10);
        }
    }

    /// <summary>Una operación, con el momento en que empieza, cómo termina y la memoria del motor antes, durante y después. También si falla: entonces es cuando más hace falta.</summary>
    internal static async Task<T> StageAsync<T>(string name, RenderClient engine, Func<Task<T>> job)
    {
        int id = engine.ProcessId;
        double before = LargeConversionTests.Peak.Committed(id)?.Now ?? 0;
        DocumentNoticesTests.Report($"{name}: empieza con {before:0} MB en el motor.");
        using var peak = new LargeConversionTests.Peak(id);
        var clock = Stopwatch.StartNew();
        string ending = "terminó";
        try
        {
            return await job();
        }
        catch (Exception ex)
        {
            ending = $"FALLÓ, {ex.GetType().Name}{(ex is EngineFaultedException { ExitCode: { } code } ? $" con código 0x{code:X8}" : "")}: {ex.Message} Llevaba";
            throw;
        }
        finally
        {
            clock.Stop();
            double more = peak.Stop().Engine;
            string after = LargeConversionTests.Peak.Committed(id) is { } now ? $"quedan {now.Now:0} MB; lo más comprometido desde que se abrió el motor, {now.Most:0} MB" : "el motor ya no está";
            DocumentNoticesTests.Report($"{name}: {ending} {clock.Elapsed.TotalSeconds:0.0} s; memoria privada de más, {more:0} MB (en total {before + more:0} MB de 2048); {after}.");
        }
    }

    /// <summary>Páginas con una imagen de ruido, que no se puede comprimir, escritas de a una para no armar el archivo en memoria.</summary>
    internal static void WriteLarge(string path, int megabytes = Megabytes)
    {
        const int Width = 1024;
        int Height = megabytes * 1024 / Pages / 3;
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
        foreach (string file in new[] { _file, FileWithFields })
        {
            try { File.Delete(file); } catch (IOException) { }
        }
    }
}
