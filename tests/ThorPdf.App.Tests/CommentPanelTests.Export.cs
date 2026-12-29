using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using ThorPdf.App.Engine;
using ThorPdf.App.ViewModels;
using ThorPdf.Core;
using ThorPdf.Core.Ipc;
using ThorPdf.Engine.Tests;
using Xunit;

namespace ThorPdf.App.Tests;

/// <summary>Llevarse los comentarios a Excel, CSV o un PDF: están todos, dicen lo mismo y nada se ejecuta.</summary>
public sealed partial class CommentPanelTests
{
    /// <summary>El texto de un PDF, leído por un motor nuevo: prueba que abre y que se puede buscar.</summary>
    internal static string TextOf(string path) => WithEngine(client =>
    {
        var info = WpfThread.Wait(client.OpenAsync(File.ReadAllBytes(path), null, CancellationToken.None));
        return string.Join("\n", Enumerable.Range(0, info.PageCount).Select(i => WpfThread.Wait(client.ExtractTextAsync(i, CancellationToken.None)))).ReplaceLineEndings("\n");
    });

    private static T WithEngine<T>(Func<RenderClient, T> work)
    {
        T made = default!;
        if (Application.Current?.Dispatcher.CheckAccess() == true) Work(); // ya se está en el hilo de la ventana
        else WpfThread.Run(Work);
        return made;

        void Work()
        {
            var client = WpfThread.Wait(RenderClient.StartAsync(probeDirectory: null, CancellationToken.None));
            try
            {
                made = work(client);
            }
            finally
            {
                WpfThread.Wait(client.DisposeAsync().AsTask());
            }
        }
    }

    private static CommentEntry Said(int index, string text, string author = "Ana", int replyTo = -1) =>
        new(new AnnotationInfo(0, index, 1, -1, text, new HitRect(0, 0, 0, 0, 0)) { Author = author, Modified = "D:20260110101500-03'00'", ReplyTo = replyTo });

    /// <summary>Una página con muchas notas.</summary>
    private static byte[] Crowded(int notes) => MiniPdf.Build(
    [
        MiniPdf.Obj("<< /Type /Catalog /Pages 2 0 R >>"),
        MiniPdf.Obj($"<< /Type /Pages /Count 10 /Kids [{string.Join(' ', Enumerable.Range(3, 10).Select(i => $"{i} 0 R"))}] >>"),
        .. Enumerable.Range(0, 10).Select(p => MiniPdf.Obj($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Annots [{string.Join(' ', Enumerable.Range(0, notes / 10).Select(i => $"{13 + p * (notes / 10) + i} 0 R"))}] >>")),
        .. Enumerable.Range(0, notes).Select(i => MiniPdf.Obj(Note(20 + i % 780, $"Nota {i} del revisor", "Ana", "20260110101500"))),
    ]);

    [Fact]
    public void Exporting_TakesEveryComment_EvenTheOnesThePanelHides() => WithSample((w, doc) =>
    {
        string told = "";
        w.Converted = what => told += what;
        w.ChooseTarget = _ => throw new InvalidOperationException("El destino ya se dio.");
        doc.CommentFilter = CommentFilter.Resolved;
        WpfThread.PumpUntil(() => Roots(doc) is ["Cinco"]);
        byte[] original = File.ReadAllBytes(doc.FilePath);

        string book = Path.Combine(_dir, "lista.xlsx");
        Assert.True(Result(w.ExportCommentsAsync(doc, book)));
        using (var zip = ZipFile.OpenRead(book))
        using (var reader = new StreamReader(zip.GetEntry("xl/worksheets/sheet1.xml")!.Open()))
        {
            string sheet = reader.ReadToEnd();
            foreach (string text in new[] { "Uno", "Respuesta a uno", "Dos", "Tres", "Cuatro", "Cinco", "Beatriz Soto", "Álvaro", "Completado", "Luis" }) Assert.Contains(text, sheet, StringComparison.Ordinal);
            Assert.DoesNotContain("<f>", sheet, StringComparison.Ordinal);
        }

        var threads = Result(doc.ListAllCommentsAsync(CancellationToken.None));
        var rows = CommentExport.Rows(threads);
        Assert.Equal([(1, 1, "Uno", 0), (2, 1, "Respuesta a uno", 1), (3, 1, "Dos", 0), (4, 2, "Tres", 0), (5, 4, "Cuatro", 0), (6, 4, "Cinco", 0)], rows.Select(r => (r.Number, r.Page, r.Text, r.ReplyTo)));
        Assert.Null(rows[2].Date);
        Assert.Equal("", rows[2].Author);
        Assert.Equal("Completado", rows[5].State);
        Assert.StartsWith("Luis", rows[5].StateBy, StringComparison.Ordinal);

        string pdf = Path.Combine(_dir, "lista.pdf");
        Assert.True(Result(w.ExportCommentsAsync(doc, pdf)));
        string page = TextOf(pdf);
        foreach (string text in new[] { "Comentarios de «Comentarios.pdf»", "Respuesta a uno", "Álvaro", "Página 4", "Resumen de comentarios · 1 de 1" }) Assert.Contains(text, page, StringComparison.Ordinal);

        // El documento y lo que muestra el panel, iguales.
        Assert.Equal(original, File.ReadAllBytes(doc.FilePath));
        Assert.False(doc.HasUnsavedChanges);
        Assert.Equal(["Cinco"], Roots(doc));
        Assert.Equal("", told);
    });

    /// <summary>Un CSV lo abre Excel sin preguntar: lo que empieza como una fórmula tiene que quedar como texto.</summary>
    [Fact]
    public void ACsv_KeepsAccentsQuotesAndLines_AndRunsNothing()
    {
        WpfThread.Run(() =>
        {
            CommentThread[] threads = [.. CommentThread.Build([Said(0, "=cmd|' /C calc'!A1").Info, Said(1, "Año; «ñandú»\ny \"comillas\"", "@Suma(1)").Info, Said(2, "  +1", "José", replyTo: 1).Info])];
            byte[] csv = CommentExport.Csv(CommentExport.Rows(threads), ";");
            Assert.Equal(Encoding.UTF8.GetPreamble(), csv[..3]);
            string text = Encoding.UTF8.GetString(csv[3..]);
            string[] lines = text.Split("\r\n");
            Assert.StartsWith("N.º;Página;Tipo;Autor;Fecha;Comentario;Estado;", lines[0], StringComparison.Ordinal);
            Assert.Contains(";'=cmd|' /C calc'!A1;", lines[1], StringComparison.Ordinal);
            Assert.Contains(";'@Suma(1);", lines[2], StringComparison.Ordinal);
            Assert.Contains(";\"Año; «ñandú»\ny \"\"comillas\"\"\";", lines[2], StringComparison.Ordinal);
            Assert.Contains(";'  +1;", lines[3], StringComparison.Ordinal);
            Assert.EndsWith(";2", lines[3], StringComparison.Ordinal);
            Assert.StartsWith("N.º,Página,", Encoding.UTF8.GetString(CommentExport.Csv([], "\t"))[1..], StringComparison.Ordinal);

            // Un comentario más largo que una celda sigue en la fila de abajo, sin perder nada ni cortar un emoji por la mitad.
            string longest = new string('a', CommentExport.MostChars - 1) + "😀" + new string('b', 40_000);
            var sheet = CommentExport.Table(CommentExport.Rows([.. CommentThread.Build([Said(0, longest).Info])]));
            var parts = sheet.Cells.Where(c => c.Column == 5 && c.Row > 0).OrderBy(c => c.Row).Select(c => c.Value.Text).ToArray();
            Assert.Equal(3, parts.Length);
            Assert.All(parts, p => Assert.True(p.Length <= CommentExport.MostChars && !char.IsHighSurrogate(p[^1])));
            Assert.Equal(longest, string.Concat(parts));
        });
    }

    [Fact]
    public void ThePdf_KeepsOtherAlphabets_AndSplitsTheLongOnes()
    {
        string path = Path.Combine(_dir, "alfabetos.pdf");
        string longest = string.Join(' ', Enumerable.Range(1, 3000).Select(i => $"palabra{i}"));
        WpfThread.Run(() =>
        {
            CommentThread[] threads = [.. CommentThread.Build([Said(0, "Ñandú, café y 25 % — «así»").Info, Said(1, "Привет, Ελλάδα").Info, Said(2, longest).Info])];
            File.WriteAllBytes(path, CommentExport.Write(CommentFormat.Pdf, threads, "Prueba", new Size(816, 1056)));
        });
        string text = TextOf(path);
        foreach (string part in new[] { "Ñandú, café y 25 % — «así»", "Привет, Ελλάδα", "palabra1 ", "palabra1500 ", "palabra3000" }) Assert.Contains(part, text.Replace('\n', ' '), StringComparison.Ordinal);
        Assert.Contains("· 2 de ", text, StringComparison.Ordinal);
    }

    [Fact]
    public void ARestrictedDocument_DoesNotGiveItsComments()
    {
        byte[] locked = WithEngine(client =>
        {
            WpfThread.Wait(client.OpenAsync(Sample(), null, CancellationToken.None));
            return WpfThread.Wait(client.ProtectAsync(new ProtectRequest("", "permisos", true, false, true, true, true, true), CancellationToken.None));
        });
        WithSample((w, doc) =>
        {
            string told = "", target = Path.Combine(_dir, "no.xlsx");
            w.Converted = what => told = what;
            Assert.False(doc.CanCopy);
            Assert.False(All<Button>(w).Single(b => b.Name == "CommentsExport").IsEnabled);
            Assert.False(Result(w.ExportCommentsAsync(doc, target)));
            Assert.Contains("no permite copiar", told, StringComparison.Ordinal);
            Assert.False(File.Exists(target));
        }, pdf: locked);
    }

    [Fact]
    public void WithoutComments_ItSaysSo_AndSavesNothing() => WithSample((w, doc) =>
    {
        string told = "", target = Path.Combine(_dir, "vacio.xlsx");
        w.Converted = what => told = what;
        Assert.False(Result(w.ExportCommentsAsync(doc, target)));
        Assert.Equal("Este documento no tiene comentarios.", told);
        Assert.False(File.Exists(target));
    }, panel: false, pdf: Crowded(0));

    [Fact]
    public void TenThousandNotes_AreAllThere_AndCancellingLeavesNoFile() => WithSample((w, doc) =>
    {
        w.Converted = what => throw new InvalidOperationException(what);
        string csv = Path.Combine(_dir, "muchos.csv"), pdf = Path.Combine(_dir, "muchos.pdf");
        var clock = Stopwatch.StartNew();
        Assert.True(Result(w.ExportCommentsAsync(doc, csv)));
        DocumentNoticesTests.Report($"Exportar 10.000 comentarios a CSV: {clock.ElapsedMilliseconds.ToString(CultureInfo.InvariantCulture)} ms");
        Assert.Equal(10_001, File.ReadAllLines(csv).Length);

        // Cancelar con el primer aviso: el motor sigue vivo y no queda ni el archivo ni un temporal.
        string[] before = Directory.GetFiles(_dir);
        var timer = new DispatcherTimer(DispatcherPriority.Send) { Interval = TimeSpan.FromMilliseconds(1) };
        bool cancelled = false;
        timer.Tick += (_, _) =>
        {
            if (!w.WorkBar.IsRunning) return;
            timer.Stop();
            cancelled = true;
            w.WorkBar.Cancel();
        };
        timer.Start();
        try
        {
            Assert.False(Result(w.ExportCommentsAsync(doc, pdf)));
        }
        finally
        {
            timer.Stop();
        }
        Assert.True(cancelled, "Terminó antes de poder cancelar.");
        Assert.Equal(before, Directory.GetFiles(_dir));
        Assert.StartsWith("Exportación cancelada", Named<TextBlock>(w, "StatusText").Text, StringComparison.Ordinal);
        Assert.False(doc.Client!.IsFaulted);
        Assert.Equal(10_000, Result(doc.ListAllCommentsAsync(CancellationToken.None)).Count);
    }, panel: false, pdf: Crowded(10_000));
}
