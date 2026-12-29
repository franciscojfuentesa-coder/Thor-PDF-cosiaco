using System.Diagnostics;
using System.Text;
using ThorPdf.Core.Ipc;
using ThorPdf.Worker;
using Xunit;

namespace ThorPdf.Engine.Tests;

/// <summary>
/// PDF ficticios dañados al azar, y operaciones al azar sobre ellos: el motor los abre o los rechaza con un error propio. Sin configurar nada hace unos pocos, siempre los mismos.
/// THOR_CAMPANA=segundos lo alarga, THOR_SEMILLA elige otros y THOR_HALLAZGOS dice dónde dejar el que se está probando: si el motor cae, queda ahí.
/// </summary>
public class HostileCampaignTests
{
    private static readonly string[] Words = ["/Type", "/Kids", "/Parent", "/Count", "/Length", "/Contents", "/Resources", "/Font", "/XObject", "/MediaBox", "/Annots", "/AP", "/Filter", "/Rotate", "/Names",
        "/AcroForm", "/OCProperties", "/Encrypt", "/Root", "/Prev", "/Size", "stream", "endstream", "endobj", "obj", " R", "<<", ">>", "[", "]", "(", ")", "null", "-1", "0", "2147483648", "99999999999", "1e38", "xref", "trailer"];

    [Fact]
    public void AnyDocument_OpensOrFailsCleanly()
    {
        int seed = int.TryParse(Environment.GetEnvironmentVariable("THOR_SEMILLA"), out int s) ? s : 20261229;
        double seconds = double.TryParse(Environment.GetEnvironmentVariable("THOR_CAMPANA"), out double c) ? c : 0;
        string? folder = Environment.GetEnvironmentVariable("THOR_HALLAZGOS");
        if (folder is not null) Directory.CreateDirectory(folder);
        var bases = new List<byte[]> { MiniPdf.SecretDocument(), MiniPdf.SecretDocument(true), MiniPdf.FormDocument(), MiniPdf.LayerDocument() };
        foreach (string sub in new[] { "Lectores", "Restringidos" })
            bases.AddRange(Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, sub), "*.pdf").Order(StringComparer.Ordinal).Select(File.ReadAllBytes));

        var clock = Stopwatch.StartNew();
        var found = new SortedDictionary<string, string>(StringComparer.Ordinal);
        int? only = int.TryParse(Environment.GetEnvironmentVariable("THOR_SOLO"), out int o) ? o : null; // para repetir un hallazgo
        int tried = only ?? 0, opened = 0;
        for (; tried < (only + 1 ?? 150) || clock.Elapsed.TotalSeconds < seconds; tried++)
        {
            var random = new Random(HashCode(seed, tried));
            byte[] pdf = Damage(bases[random.Next(bases.Count)], random);
            string id = $"{seed}-{tried}";
            if (folder is not null) File.WriteAllBytes(Path.Combine(folder, $"probando-{seed}.pdf"), pdf);
            var one = Stopwatch.StartNew();
            string doing = "abrir";
            var job = Task.Run(() => Use(pdf, random, name => { doing = name; if (folder is not null) File.WriteAllText(Path.Combine(folder, $"probando-{seed}.txt"), $"{id} {name}"); }));
            try
            {
                if (!job.Wait(TimeSpan.FromSeconds(60))) { Keep("no terminó en 60 s"); break; } // PDFium sigue ocupado: no se puede seguir en este proceso
                if (job.Result) opened++;
                if (one.Elapsed.TotalSeconds > 20) Keep($"tardó {one.Elapsed.TotalSeconds:F0} s");
            }
            catch (AggregateException e)
            {
                Keep($"{e.InnerException!.GetType().Name}: {e.InnerException.StackTrace?.Split('\n').FirstOrDefault(l => l.Contains("ThorPdf", StringComparison.Ordinal))?.Trim()}");
            }

            void Keep(string what)
            {
                if (found.TryAdd($"{doing}: {what}", id) && folder is not null) File.WriteAllBytes(Path.Combine(folder, $"{id}.pdf"), pdf);
            }
        }
        if (folder is not null) File.WriteAllText(Path.Combine(folder, $"resumen-{seed}.txt"), $"{tried} documentos, {opened} abiertos, {clock.Elapsed.TotalMinutes:F1} min\n{string.Join('\n', found.Select(f => $"{f.Value} · {f.Key}"))}\n");
        Assert.True(opened > 0, "Ninguno abrió: la prueba no está mirando nada.");
        Assert.True(found.Count == 0, $"{tried} documentos, semilla {seed}:\n{string.Join('\n', found.Select(f => $"{f.Value} · {f.Key}"))}");
    }

    /// <summary>Hallado por la campaña: una hoja de miles de millones de puntos cerraba el motor al ocultar o al convertirla en imagen.</summary>
    [Fact]
    public void AnEnormousPage_IsNotTurnedIntoAnImage_AndTheEngineGoesOn()
    {
        using var engine = new PdfEngine();
        engine.Open(new OpenDocumentRequest(MiniPdf.Build(
        [
            MiniPdf.Obj("<< /Type /Catalog /Pages 2 0 R >>"),
            MiniPdf.Obj("<< /Type /Pages /Kids [3 0 R] /Count 1 >>"),
            MiniPdf.Obj("<< /Type /Page /Parent 2 0 R /MediaBox [4294967296 0 595 842] >>"),
        ]), null));
        var error = Assert.Throws<EngineException>(() => engine.Redact(new RedactRequest([new RedactArea(0, 0.1f, 0.1f, 0.5f, 0.5f)])));
        Assert.Equal(WorkerErrorCode.PageError, error.Code);
        engine.ExtractText(new ExtractTextRequest(0));
    }

    /// <summary>Hallado por la campaña: con una posición de la tabla fuera del archivo, ocultar o proteger terminaba en un error interno en vez de seguir sin recortar.</summary>
    [Fact]
    public void ATableThatPointsOutsideTheFile_DoesNotStopTheWork()
    {
        byte[] pdf = MiniPdf.Build(
        [
            MiniPdf.Obj("<< /Type /Catalog /Pages 2 0 R >>"),
            MiniPdf.Obj("<< /Type /Pages /Kids [3 0 R] /Count 1 >>"),
            MiniPdf.Obj("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /Font << /F1 5 0 R >> >> /Contents 4 0 R >>"),
            MiniPdf.Stream("", "BT /F1 14 Tf 72 700 Td (Visible) Tj ET"),
            MiniPdf.Obj("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>"),
        ]);
        string text = Encoding.Latin1.GetString(pdf);
        int row = text.IndexOf(" 00000 n", StringComparison.Ordinal);
        row = text.IndexOf(" 00000 n", row + 1, StringComparison.Ordinal) - 10; // la del objeto 2
        "0010000135"u8.CopyTo(pdf.AsSpan(row));
        using var engine = new PdfEngine();
        engine.Open(new OpenDocumentRequest(pdf, null));
        engine.Redact(new RedactRequest([new RedactArea(0, 0.1f, 0.1f, 0.5f, 0.5f)]));
    }

    /// <summary>Un JPEG no admite más de 65.535 puntos por lado: esa imagen queda como está.</summary>
    [Fact]
    public void AnImageTooWideForJpeg_IsLeftAsItIs()
    {
        const int Wide = 70_000;
        var pixels = new byte[Wide * 4 * 3];
        new Random(5).NextBytes(pixels);
        using var engine = new PdfEngine();
        engine.Open(new OpenDocumentRequest(MiniPdf.Build(
        [
            MiniPdf.Obj("<< /Type /Catalog /Pages 2 0 R >>"),
            MiniPdf.Obj("<< /Type /Pages /Kids [3 0 R] /Count 1 >>"),
            MiniPdf.Obj("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /XObject << /Im1 5 0 R >> >> /Contents 4 0 R >>"),
            MiniPdf.Stream("", "q 14000 0 0 40 0 60 cm /Im1 Do Q"),
            MiniPdf.Stream($"/Type /XObject /Subtype /Image /Width {Wide} /Height 4 /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /FlateDecode", MiniPdf.Flate(pixels)),
        ]), null));
        engine.StartCompression(new CompressRequest(400, 60));
        while (engine.ContinueCompression().Result is null) { }
    }

    /// <summary>El mismo número siempre, a diferencia de System.HashCode.</summary>
    private static int HashCode(int seed, int n) => unchecked((seed * 16777619) ^ (n * 486187739));

    private static bool Use(byte[] pdf, Random random, Action<string> doing)
    {
        using var engine = new PdfEngine();
        DocumentInfo info;
        try
        {
            doing("abrir");
            info = engine.Open(new OpenDocumentRequest(pdf, random.Next(2) == 0 ? null : "ficticia"));
        }
        catch (Exception e) when (e is EngineException or ProtocolException) { return false; }

        int pages = Math.Max(1, info.PageCount);
        var actions = new (string Name, Action Do)[]
        {
            ("dibujar", () => engine.RenderToPayload(new RenderPageRequest(random.Next(pages), 200, 280, random.Next(4)))),
            ("texto", () => engine.ExtractText(new ExtractTextRequest(random.Next(pages)))),
            ("contenido", () => engine.GetPageContent(new ExtractTextRequest(random.Next(pages)))),
            ("distribución", () => engine.GetPageLayout(new ExtractTextRequest(random.Next(pages)))),
            ("índice", () => engine.GetOutline()),
            ("propiedades", () => engine.GetProperties()),
            ("vínculos", () => engine.GetLinks(random.Next(pages))),
            ("adjuntos", () => { var list = engine.ListAttachments(); if (list.Items.Length > 0) engine.GetAttachment(0); }),
            ("comentarios", () => engine.ListAnnotations()),
            ("campos", () => engine.ListFormFields()),
            ("nota", () => engine.AddNote(new AddNoteRequest(random.Next(pages), 0.5f, 0.5f, 0xFFE600, "Nota ficticia"))),
            ("sello", () => engine.AddStamp(new AddStampRequest(random.Next(pages), StampKind.Approved, 0xCC0000, 0.4f, 0.4f))),
            ("revisar", () => engine.InspectHidden()),
            ("limpiar", () => engine.Sanitize(new SanitizeRequest(RemoveComments: true, KeepOutline: random.Next(2) == 0))),
            ("ocultar", () => engine.Redact(new RedactRequest([new RedactArea(random.Next(pages), 0.1f, 0.1f, 0.8f, 0.3f)]))),
            ("proteger", () => engine.Protect(new ProtectRequest("ficticia", "", true, false, false, false, false, false))),
            ("armar", () => engine.BuildDocument(new BuildDocumentRequest([new PagePick(0, random.Next(pages), 1)]))),
        };
        for (int n = random.Next(3, 9); n > 0; n--)
        {
            var (name, run) = actions[random.Next(actions.Length)];
            doing(name);
            try { run(); }
            catch (Exception e) when (e is EngineException or ProtocolException) { }
        }
        doing("cerrar");
        return true;
    }

    private static byte[] Damage(byte[] source, Random random)
    {
        var pdf = new List<byte>(source);
        for (int n = random.Next(5) == 0 ? random.Next(3, 40) : random.Next(1, 3); n > 0 && pdf.Count > 40; n--)
        {
            int at = random.Next(pdf.Count), length = Math.Min(random.Next(1, 200), pdf.Count - at);
            switch (random.Next(9))
            {
                case 0: pdf[at] = (byte)random.Next(256); break;
                case 1: pdf[at] ^= (byte)(1 << random.Next(8)); break;
                case 2: pdf.RemoveRange(at, length); break;
                case 3: pdf.InsertRange(random.Next(pdf.Count), pdf.GetRange(at, length)); break;
                case 4: pdf.RemoveRange(at, pdf.Count - at); break;
                case 5: Number(pdf, at, random); break;
                case 6: Number(pdf, at, random); break;
                case 7: pdf.InsertRange(at, Encoding.Latin1.GetBytes(Words[random.Next(Words.Length)])); break;
                default: Swap(pdf, at, random); break;
            }
        }
        return [.. pdf];
    }

    /// <summary>Cambia el número siguiente: referencias, largos, medidas y posiciones son lo que más rompe un PDF sin que deje de parecerlo.</summary>
    private static void Number(List<byte> pdf, int at, Random random)
    {
        while (at < pdf.Count && pdf[at] is < (byte)'0' or > (byte)'9') at++;
        if (at >= pdf.Count) return;
        int end = at;
        while (end < pdf.Count && pdf[end] is >= (byte)'0' and <= (byte)'9') end++;
        pdf.RemoveRange(at, end - at);
        string[] values = [random.Next(12).ToString(), random.Next(12).ToString(), "0", "-1", "65536", "2147483647", "4294967296", "99999999999999999999", "0.00001", random.Next(5000).ToString()];
        pdf.InsertRange(at, Encoding.Latin1.GetBytes(values[random.Next(values.Length)]));
    }

    /// <summary>Cambia una palabra del PDF por otra.</summary>
    private static void Swap(List<byte> pdf, int at, Random random)
    {
        while (at < pdf.Count && pdf[at] != (byte)'/') at++;
        int end = at + 1;
        while (end < pdf.Count && char.IsAsciiLetterOrDigit((char)pdf[end])) end++;
        if (end >= pdf.Count) return;
        pdf.RemoveRange(at, end - at);
        pdf.InsertRange(at, Encoding.Latin1.GetBytes(Words[random.Next(Words.Length)]));
    }
}
