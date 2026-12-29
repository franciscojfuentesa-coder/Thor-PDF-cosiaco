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
using ThorPdf.Core.Pages;
using ThorPdf.Engine.Tests;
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
    private byte[] Restricted(bool print = true, bool copy = true, bool modify = true, bool annotate = true, bool assemble = true, bool fill = true, byte[]? source = null)
    {
        byte[] pdf = [];
        With(source ?? Document(3), (_, doc) => pdf = WpfThread.Wait(doc.Client!.ProtectAsync(new ProtectRequest("", "permisos", print, copy, modify, annotate, assemble, fill), CancellationToken.None)));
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

    private static object? Call(object target, string method, params object?[] args) =>
        target.GetType().GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(target, args);

    private static T Get<T>(object target, string field) => (T)target.GetType().GetField(field, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(target)!;

    private static readonly string[] s_pageTools = ["OrganizerView_Click", "Organize_Click", "OrganizeDelete_Click", "OrganizeRotate_Click", "OrganizeSplit_Click", "Merge_Click", "Interleave_Click"];
    private static readonly string[] s_contentTools = ["Sanitize_Click", "Compress_Click"];

    /// <summary>Con una sola restricción puesta, se apagan las herramientas que dependen de ella y ninguna otra. Rellenar va con comentar: quien puede comentar puede rellenar.</summary>
    [Theory]
    [InlineData("imprimir")]
    [InlineData("copiar")]
    [InlineData("rellenar")]
    [InlineData("comentar")]
    [InlineData("modificar")]
    [InlineData("reorganizar")]
    public void EachTool_DependsOnlyOnItsOwnPermission(string forbidden) =>
        With(Restricted(forbidden != "imprimir", forbidden != "copiar", forbidden != "modificar", forbidden is not ("comentar" or "rellenar"), forbidden != "reorganizar", forbidden != "rellenar"), (w, doc) =>
        {
            Assert.False(doc.HasFullAccess);
            Assert.Equal((forbidden != "reorganizar", forbidden != "modificar"), (doc.CanAssemble, doc.CanModify));
            var told = new List<string>();
            MainWindow.Restricted = told.Add;
            try
            {
                foreach (string tool in (string[])[.. forbidden == "reorganizar" ? s_pageTools : [], .. forbidden == "modificar" ? s_contentTools : []])
                {
                    told.Clear();
                    Run(w, tool);
                    WpfThread.Pump();
                    Assert.Empty(w.OwnedWindows);
                    Assert.Equal(doc.Title, Assert.Single(told));
                }
                // Las demás empiezan: con sus ventanas a la vista se prueban abajo, una por una.
                told.Clear();
                if (doc.CanAssemble) Assert.Same(doc, Call(w, "OrganizableDocument", false));
                if (doc.CanModify) Assert.Same(doc, Call(w, "OrganizableDocument", true));
                Assert.Empty(told);
                if (doc.CanAssemble) return;
                // Girar la página abierta, también.
                Call(w, "RotateCurrentPage_Click", new Button { Tag = "1" }, new RoutedEventArgs());
                Assert.Single(told);
                Assert.False(doc.HasUnsavedChanges);
            }
            finally
            {
                MainWindow.Restricted = null;
            }
        });

    /// <summary>La copia que quedó en el disco: mismas restricciones, y con la contraseña de permisos, todo.</summary>
    private static void AssertStillRestricted(string file, int pages, bool modify = true, bool assemble = true)
    {
        byte[] pdf = File.ReadAllBytes(file);
        using (var plain = new Opened(pdf))
        {
            Assert.True(plain.Info is { IsEncrypted: true, HasFullAccess: false, CanCopy: false, CanPrint: false, CanAnnotate: true }, plain.Info.ToString());
            Assert.Equal((pages, modify, assemble), (plain.Info.PageCount, plain.Info.CanModify, plain.Info.CanAssemble));
        }
        using var owner = new Opened(pdf, "permisos");
        Assert.True(owner.Info.HasFullAccess);
    }

    /// <summary>Organizar, extraer, dividir e intercalar con las ventanas y botones de verdad: lo guardado lleva las mismas restricciones.</summary>
    [Fact]
    public void PagesFromARestrictedDocument_KeepItsRestrictions() => With(Restricted(print: false, copy: false, modify: false), (w, doc) =>
    {
        var asked = new List<string>();
        string target = "";
        w.Created = _ => { };
        w.AskPlainResult = text => { asked.Add(text); return true; };
        w.ChooseTarget = _ => target;
        var told = new List<string>();
        MainWindow.Restricted = told.Add;
        try
        {
            // Organizar: duplicar la primera con copiar y pegar, y girarla. Recortar necesita además poder modificar.
            target = Path.Combine(_dir, "Organizado.pdf");
            bool closed = false;
            Answer<OrganizerWindow>(w, o =>
            {
                o.Closed += (_, _) => closed = true;
                o.List.SelectedItems.Clear();
                o.List.SelectedItems.Add(o.Items[0]);
                Call(o, "ShapeSelected");
                Assert.Null(o.Items[0].Shape);
                Assert.Equal(doc.Title, Assert.Single(told));
                WpfThread.Wait((Task)Call(o, "CopyAsync")!);
                WpfThread.Wait((Task)Call(o, "InsertAsync", Get<OrganizerActions>(o, "_actions").Paste)!);
                Assert.Equal(4, o.Items.Count);
                WpfThread.Wait((Task)Call(o, "SaveAsync")!);
                if (!closed) o.Close();
            });
            Run(w, "OrganizerView_Click");
            WpfThread.PumpUntil(() => closed && File.Exists(target), "No se guardó lo organizado.");
            AssertStillRestricted(target, 4, modify: false);

            target = Path.Combine(_dir, "Extraido.pdf");
            Answer<OrganizeDialog>(w, d => { Get<TextBox>(d, "_range").Text = "3, 1"; Click(d, "Continuar…"); });
            Run(w, "Organize_Click");
            Ready("No se guardó lo extraído.");
            AssertStillRestricted(target, 2, modify: false);

            target = Path.Combine(_dir, "Parte.pdf");
            WpfThread.Wait((Task)Call(w, "SplitAsync", doc, new SplitChoice([new SplitPart(0, 1), new SplitPart(1, 2)], 0))!);
            AssertStillRestricted(Path.Combine(_dir, "Parte 1.pdf"), 1, modify: false);
            AssertStillRestricted(Path.Combine(_dir, "Parte 2.pdf"), 2, modify: false);

            string other = Path.Combine(_dir, "Otro.pdf");
            File.WriteAllBytes(other, Document(1));
            target = Path.Combine(_dir, "Intercalado.pdf");
            WpfThread.Wait(w.InterleaveAsync(doc, other, (_, _) => false));
            AssertStillRestricted(target, 4, modify: false);

            // No se anuncia una pérdida que ya no ocurre.
            Assert.DoesNotContain(asked, t => t.Contains("contraseña", StringComparison.Ordinal));
            Assert.Single(told);

            // Al revés no: dentro de otro documento, las restricciones de este se perderían.
            string locked = Path.Combine(_dir, "Ficticio.pdf"), refused = Path.Combine(_dir, "No.pdf");
            target = refused;
            WpfThread.Wait(w.InterleaveAsync(doc, locked, (_, _) => false));
            Assert.Equal([doc.Title, "Ficticio.pdf"], told);
            Assert.False(File.Exists(refused));

            void Ready(string what) => WpfThread.PumpUntil(() => File.Exists(target) && !Get<bool>(w, "_organizing"), what);
        }
        finally
        {
            MainWindow.Restricted = null;
            CopiedPages.Current = null;
        }
    });

    [Fact]
    public void CompressingOrCleaning_KeepsTheRestrictions()
    {
        string photos = Path.Combine(_dir, "Fotos.pdf");
        EngineMemoryExperiment.WriteIllustrated(photos, 3, withText: true);
        With(Restricted(print: false, copy: false, assemble: false, source: File.ReadAllBytes(photos)), (w, doc) =>
        {
            string target = Path.Combine(_dir, "Liviano.pdf");
            bool compared = false;
            w.Created = _ => { };
            w.AskPlainResult = text => throw new InvalidOperationException(text);
            w.ChooseTarget = _ => target;
            w.AskCompress = _ => new CompressChoice(CompressLevels.Balanced);
            w.ReviewCompressed = window =>
            {
                window.Show();
                WpfThread.Wait(window.Shown);
                compared = window.Sheets.After.Source is not null; // el resultado protegido se pudo abrir para compararlo
                window.Close();
                return true;
            };
            WpfThread.Wait(w.CompressAsync());
            Assert.True(compared);
            Assert.True(new FileInfo(target).Length < doc.FileSize);
            AssertStillRestricted(target, 3, assemble: false);

            target = Path.Combine(_dir, "Limpio.pdf");
            Answer<SanitizeDialog>(w, d => Click(d, "Limpiar y guardar como…"));
            Run(w, "Sanitize_Click");
            bool reported = false;
            Answer<ReportWindow>(w, d => { reported = true; d.Close(); });
            WpfThread.PumpUntil(() => reported && !Get<bool>(w, "_organizing"), "No terminó la limpieza.");
            AssertStillRestricted(target, 3, assemble: false);
        });
    }

    /// <summary>Limpiar se puede, pero sin tocar los comentarios ni el formulario que el autor protegió.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Cleaning_OffersOnlyWhatTheAuthorAllows(bool allowed)
    {
        foreach (bool layers in new[] { false, true })
        {
            With(Restricted(print: false, annotate: allowed, fill: allowed, source: layers ? MiniPdf.LayerDocument() : MiniPdf.FormDocument()), (w, _) =>
            {
                bool[] enabled = [];
                Answer<SanitizeDialog>(w, d =>
                {
                    var panel = Get<SanitizePanel>(d, "_panel");
                    enabled = layers ? [Get<CheckBox>(panel, "_layers").IsEnabled]
                        : [Get<RadioButton>(panel, "_formClear").IsEnabled, Get<RadioButton>(panel, "_formFlatten").IsEnabled];
                    Assert.True(Get<RadioButton>(panel, "_formKeep").IsEnabled);
                    d.Close();
                });
                Run(w, "Sanitize_Click");
                WpfThread.PumpUntil(() => enabled.Length > 0 && !Get<bool>(w, "_organizing"), "No se preguntó qué limpiar.");
                Assert.All(enabled, e => Assert.Equal(allowed, e));
            });
        }
    }

    /// <summary>En lote, lo mismo: cada operación con su permiso, y el resultado con las restricciones.</summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void InBatch_EachOperationDependsOnItsPermission(bool modify, bool assemble)
    {
        string photos = Path.Combine(_dir, "Fotos.pdf");
        EngineMemoryExperiment.WriteIllustrated(photos, 3, withText: true);
        byte[] pdf = Restricted(print: false, copy: false, modify: modify, assemble: assemble, source: File.ReadAllBytes(photos));
        WpfThread.Run(() =>
        {
            string file = Path.Combine(_dir, "Restringido.pdf"), plain = Path.Combine(_dir, "Simple.pdf");
            File.WriteAllBytes(file, pdf);
            File.WriteAllBytes(plain, Document(2));
            var cases = new (string Op, string[] Files, bool Allowed, int Pages)[]
            {
                ("Rotate", [file], assemble, 3), ("Copy", [file], assemble, 3), ("Extract", [file], assemble, 1), ("Merge", [file, plain], assemble, 5), ("Compress", [file], modify, 3),
            };
            foreach (var (op, files, allowed, pages) in cases)
            {
                string outDir = Directory.CreateDirectory(Path.Combine(_dir, "salida-" + op)).FullName;
                var batch = new BatchWindow(files) { AskLosses = text => !text.Contains("contraseña", StringComparison.Ordinal) };
                Get<TextBox>(batch, "_output").Text = outDir;
                var operation = Get<ComboBox>(batch, "_operation");
                for (int i = 0; ; i++)
                {
                    operation.SelectedIndex = i;
                    if (typeof(BatchWindow).GetProperty("SelectedOperation", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(batch)!.ToString() == op) break;
                }
                WpfThread.Wait((Task)Call(batch, "RunAsync")!);
                string[] made = Directory.GetFiles(outDir);
                string report = op + ": " + string.Join(" | ", Get<System.Collections.ObjectModel.ObservableCollection<string>>(batch, "_report"));
                batch.Close();
                Assert.True(made.Length == (allowed ? 1 : 0), report);
                if (allowed) AssertStillRestricted(made[0], pages, modify, assemble);
                else Assert.Contains("su autor no permite", report, StringComparison.Ordinal);
            }

            // Agregado a otro documento, se omite.
            string mixed = Directory.CreateDirectory(Path.Combine(_dir, "salida-mezcla")).FullName;
            var merge = new BatchWindow([plain, file]) { AskLosses = _ => true };
            Get<TextBox>(merge, "_output").Text = mixed;
            Get<ComboBox>(merge, "_operation").SelectedIndex = (int)BatchOperation.Merge;
            WpfThread.Wait((Task)Call(merge, "RunAsync")!);
            merge.Close();
            using var alone = new Opened(File.ReadAllBytes(Directory.GetFiles(mixed).Single()));
            Assert.Equal(2, alone.Info.PageCount);
        }, minutes: 4);
    }

    private sealed class Opened : IDisposable
    {
        private readonly RenderClient _client;
        public DocumentInfo Info { get; }

        public Opened(byte[] pdf, string? password = null)
        {
            _client = WpfThread.Wait(RenderClient.StartAsync(probeDirectory: null, CancellationToken.None));
            Info = WpfThread.Wait(_client.OpenAsync(pdf, password, CancellationToken.None));
        }

        public void Dispose() => WpfThread.Wait(_client.DisposeAsync().AsTask());
    }
}
