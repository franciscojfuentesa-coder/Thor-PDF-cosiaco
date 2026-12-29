using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using ThorPdf.App;
using ThorPdf.App.Engine;
using ThorPdf.App.ViewModels;
using ThorPdf.Core.Ipc;
using Xunit;

namespace ThorPdf.App.Tests;

/// <summary>
/// Las restricciones de un PDF protegido, vistas desde la ventana: atajos, botones, portapapeles, traducción, páginas y lote. Que el motor las cumpla por su cuenta lo comprueban, en
/// todas sus combinaciones, las PermissionTests del motor.
/// </summary>
[Collection("Preferencias")]
public sealed class RestrictionTests : ConversionWindow
{
    private const string Before = "lo que ya estaba en el portapapeles";

    /// <summary>El documento de prueba con esas restricciones, que se abre sin contraseña.</summary>
    private byte[] Restricted(bool print = true, bool copy = true, bool modify = true, bool annotate = true, bool assemble = true, bool fill = true)
    {
        byte[] pdf = [];
        With(Document(3), (_, doc) => pdf = WpfThread.Wait(doc.Client!.ProtectAsync(new ProtectRequest("", "permisos", print, copy, modify, annotate, assemble, fill), CancellationToken.None)));
        return pdf;
    }

    /// <summary>Otro programa puede tener abierto el portapapeles un instante.</summary>
    private static T Clip<T>(Func<T> use)
    {
        for (int i = 0; ; i++)
        {
            try { return use(); }
            catch (COMException) when (i < 20) { Thread.Sleep(50); }
        }
    }

    private static void Put(string text) => Clip(() => { Clipboard.SetText(text); return true; });

    private static string Taken() => Clip(Clipboard.GetText);

    private static void Run(MainWindow w, string handler) =>
        typeof(MainWindow).GetMethod(handler, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(w, [w, new RoutedEventArgs()]);

    private static void SelectFirstPage(DocumentViewModel doc)
    {
        doc.UpdateSelection(doc.Pages[0], 0.02, 0.02, 0.98, 0.98);
        WpfThread.PumpUntil(() => doc is { HasSelection: true, IsSelecting: false }, "No se seleccionó nada.");
    }

    private static TextBox Translation(MainWindow w)
    {
        TextBox? box = null;
        Run(w, "OpenTranslatePanel_Click");
        WpfThread.PumpUntil(() => (box = All<TextBox>(w).FirstOrDefault(t => AutomationProperties.GetName(t) == "Traducción")) is { IsVisible: true }, "No se vio el panel de traducción.");
        return box!;
    }

    [Fact]
    public void WhenCopyingIsForbidden_NothingReachesTheClipboard() => With(Restricted(copy: false), (w, doc) =>
    {
        var told = new List<string>();
        w.Converted = told.Add;
        Put(Before);

        SelectFirstPage(doc);
        Assert.NotEmpty(doc.Pages[0].SelectionHits!); // se ve lo seleccionado, y sirve para resaltar
        Assert.True(doc.HasMarkableSelection);
        Assert.Equal("", doc.SelectedText); // el texto ni siquiera sale del motor
        Assert.True(ApplicationCommands.Copy.CanExecute(null, w)); // para poder explicar por qué no
        ApplicationCommands.Copy.Execute(null, w); // Ctrl+C
        AppCommands.CopyPageText.Execute(null, w); // el botón, con algo seleccionado
        doc.ClearSelection();
        AppCommands.CopyPageText.Execute(null, w); // y con la página entera
        WpfThread.Pump();
        Assert.Equal(3, told.Count);
        Assert.All(told, t => Assert.Contains("no permite copiar", t, StringComparison.Ordinal));
        Assert.All(told, t => Assert.Contains("Quitar contraseña", t, StringComparison.Ordinal));
        Assert.Equal(Before, Taken());

        // La traducción es el mismo texto en otro idioma: se lee, pero no se copia, tampoco con el Ctrl+C del propio cuadro.
        doc.TranslationText = "A fictitious paragraph.";
        var box = Translation(w);
        Assert.Equal(doc.TranslationText, box.Text);
        Run(w, "TranslateCopy_Click");
        Assert.Equal(4, told.Count);
        box.SelectAll();
        box.Copy();
        ApplicationCommands.Copy.Execute(null, box);
        WpfThread.Pump();
        Assert.Equal(Before, Taken());

        // Lo que escribe la persona sí es suyo.
        var typed = (TextBox)w.FindName("PageBox");
        string was = typed.Text;
        typed.Text = "2";
        typed.SelectAll();
        typed.Copy();
        Assert.Equal("2", Taken());
        typed.Text = was;
    });

    /// <summary>Leer, buscar y traducir en pantalla no son copiar.</summary>
    [Fact]
    public void WhenEverythingIsForbidden_ItCanStillBeRead() => With(Restricted(false, false, false, false, false, false), (w, doc) =>
    {
        WpfThread.PumpUntil(() => doc.Pages[0].Image is not null);
        Assert.Equal(1, WpfThread.Wait(doc.Client!.SearchPageAsync(new SearchPageRequest(0, "parrafo", false, false), CancellationToken.None)).MatchCount);
        SelectFirstPage(doc);
        Assert.Contains("parrafo de ejemplo", WpfThread.Wait(doc.SelectionToReadAsync()), StringComparison.Ordinal);
        doc.TranslateDirection = 1;
        Run(w, "TranslatePage_Click");
        WpfThread.PumpUntil(() => doc.TranslationText.Length > 0, "La página no se tradujo.");
        Assert.Contains("paragraph", doc.TranslationText, StringComparison.OrdinalIgnoreCase);
    });

    [Fact]
    public void WhenCopyingIsAllowed_ItStillWorks() => With(Restricted(print: false, modify: false, annotate: false, assemble: false, fill: false), (w, doc) =>
    {
        w.Converted = t => Assert.Fail(t);
        Put(Before);
        SelectFirstPage(doc);
        ApplicationCommands.Copy.Execute(null, w);
        WpfThread.PumpUntil(() => Taken().Contains("parrafo de ejemplo", StringComparison.Ordinal), "No se copió la selección.");
        doc.ClearSelection();
        Put(Before);
        AppCommands.CopyPageText.Execute(null, w);
        WpfThread.PumpUntil(() => Taken().Contains("parrafo de ejemplo", StringComparison.Ordinal), "No se copió la página.");
        doc.TranslationText = "A fictitious paragraph.";
        var box = Translation(w);
        box.SelectAll();
        box.Copy();
        Assert.Equal(doc.TranslationText, Taken());
    });

    /// <summary>
    /// Con una sola restricción puesta, ninguna herramienta que cree un documento nuevo sirve para quitarla. Antes bastaba con que el autor permitiera reorganizar o modificar.
    /// </summary>
    [Theory]
    [InlineData("imprimir")]
    [InlineData("copiar")]
    [InlineData("comentar")]
    [InlineData("reorganizar")]
    public void NoTool_CreatesACopyWithoutTheRestrictions(string forbidden) =>
        With(Restricted(forbidden != "imprimir", forbidden != "copiar", true, forbidden != "comentar", forbidden != "reorganizar", forbidden != "comentar"), (w, doc) =>
        {
            Assert.False(doc.HasFullAccess);
            var told = new List<string>();
            MainWindow.Restricted = told.Add;
            try
            {
                string[] tools = ["OrganizerView_Click", "Organize_Click", "OrganizeDelete_Click", "OrganizeRotate_Click", "OrganizeSplit_Click", "Merge_Click", "Interleave_Click", "Sanitize_Click", "Compress_Click"];
                foreach (string tool in tools)
                {
                    Run(w, tool);
                    WpfThread.Pump();
                    Assert.Empty(w.OwnedWindows);
                }
                Assert.Equal(Enumerable.Repeat(doc.Title, tools.Length), told);
                // Girar la página abierta conserva la protección: depende solo de su propio permiso.
                Assert.Equal(forbidden != "reorganizar", doc.CanAssemble);
                if (doc.CanAssemble) return;
                told.Clear();
                typeof(MainWindow).GetMethod("RotateCurrentPage_Click", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(w, [new Button { Tag = "1" }, new RoutedEventArgs()]);
                Assert.Single(told);
                Assert.False(doc.HasUnsavedChanges);
            }
            finally
            {
                MainWindow.Restricted = null;
            }
        });

    [Fact]
    public void InBatch_ARestrictedFile_IsOnlyRotated()
    {
        byte[] pdf = Restricted(copy: false);
        WpfThread.Run(() =>
        {
            string file = Path.Combine(_dir, "Restringido.pdf"), plain = Path.Combine(_dir, "Simple.pdf"), outDir = Path.Combine(_dir, "salida");
            Directory.CreateDirectory(outDir);
            File.WriteAllBytes(file, pdf);
            File.WriteAllBytes(plain, Document(2));
            foreach (var (op, first) in new[] { ("Copy", file), ("Compress", file), ("Merge", file), ("Rotate", file) })
            {
                var batch = new BatchWindow(op == "Merge" ? [first, plain] : [first]) { AskLosses = _ => true };
                T Get<T>(string field) => (T)typeof(BatchWindow).GetField(field, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(batch)!;
                Get<TextBox>("_output").Text = outDir;
                var operation = Get<ComboBox>("_operation");
                for (int i = 0; ; i++)
                {
                    operation.SelectedIndex = i;
                    if (typeof(BatchWindow).GetProperty("SelectedOperation", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(batch)!.ToString() == op) break;
                }
                WpfThread.Wait((Task)typeof(BatchWindow).GetMethod("RunAsync", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(batch, null)!);
                string[] made = Directory.GetFiles(outDir);
                if (op != "Rotate") Assert.Empty(made);
                else
                {
                    using var client = new Opened(File.ReadAllBytes(made.Single()));
                    Assert.True(client.Info is { IsEncrypted: true, CanCopy: false, CanPrint: true });
                }
                batch.Close();
            }
        }, minutes: 3);
    }

    private sealed class Opened : IDisposable
    {
        private readonly RenderClient _client;
        public DocumentInfo Info { get; }

        public Opened(byte[] pdf)
        {
            _client = WpfThread.Wait(RenderClient.StartAsync(probeDirectory: null, CancellationToken.None));
            Info = WpfThread.Wait(_client.OpenAsync(pdf, null, CancellationToken.None));
        }

        public void Dispose() => WpfThread.Wait(_client.DisposeAsync().AsTask());
    }
}
