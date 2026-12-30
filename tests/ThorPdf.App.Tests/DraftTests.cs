using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using ThorPdf.App;
using ThorPdf.App.Drafts;
using ThorPdf.App.Engine;
using ThorPdf.App.ViewModels;
using ThorPdf.Core.Ipc;
using ThorPdf.Core.Storage;
using ThorPdf.Engine.Tests;
using Xunit;

namespace ThorPdf.App.Tests;

/// <summary>
/// Los borradores y las pestañas de la última vez, con la ventana y los motores reales. Un cierre de golpe se imita dejando en el disco lo que habría: el borrador tal como estaba y ninguna despedida. Cortarlo a
/// mitad de una escritura lo prueba <c>DraftFileTests</c>.
/// </summary>
[Collection("Preferencias")]
public sealed partial class DraftTests : ConversionWindow
{
    private string Drafts => Path.Combine(_dir, "Borradores");
    private string[] DraftFiles => Directory.Exists(Drafts) ? Directory.GetFiles(Drafts) : [];
    private string SessionFile => Path.Combine(_dir, "sesion.json");

    private void InThor(Action test) => WpfThread.Run(() =>
    {
        var (folder, delay, session) = (DraftStore.Folder, DocumentDraft.Delay, MainWindow.Session);
        try
        {
            DraftStore.Folder = new DraftFolder(Drafts);
            DocumentDraft.Delay = TimeSpan.FromMilliseconds(50);
            MainWindow.Session = new SessionStore(SessionFile);
            Localization.Install();
            test();
        }
        finally
        {
            (DraftStore.Folder, DocumentDraft.Delay, MainWindow.Session) = (folder, delay, session);
            DraftStore.WindowsIsEnding = false;
        }
    }, minutes: 4);

    private static ObservableCollection<DocumentViewModel> Tabs(MainWindow w) =>
        (ObservableCollection<DocumentViewModel>)typeof(MainWindow).GetField("_documents", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(w)!;

    /// <param name="crash">Termina como si lo hubieran matado: sin borrar borradores ni preguntar.</param>
    private static void Window(Action<MainWindow> test, bool crash = false)
    {
        var w = new MainWindow { ShowActivated = false };
        try
        {
            w.Show();
            test(w);
        }
        finally
        {
            DraftStore.WindowsIsEnding = crash;
            w.SessionPaused |= crash;
            foreach (var doc in Tabs(w).ToList()) WpfThread.Wait(doc.DisposeAsync().AsTask());
            w.SessionPaused = true;
            Tabs(w).Clear();
            DraftStore.WindowsIsEnding = false;
            w.Close();
            WpfThread.Pump();
        }
    }

    private string Pdf(string name, byte[] content)
    {
        string path = Path.Combine(_dir, name);
        File.WriteAllBytes(path, content);
        return path;
    }

    private static DocumentViewModel Open(MainWindow w, string path)
    {
        WpfThread.Wait(w.OpenFileAsync(path));
        return Tabs(w).Single(d => d.FilePath == path);
    }

    private static void Note(DocumentViewModel doc, string text = "Nota ficticia") => WpfThread.Wait(doc.AddNoteAsync(doc.Pages[0], 0.5, 0.5, text, 0xFFE600));

    private static byte[] Picture(DocumentViewModel doc, int page)
    {
        var bitmap = WpfThread.Wait(doc.Client!.RenderAsync(new RenderPageRequest(page, 500, 700, 0), CancellationToken.None));
        return bitmap.Pixels.AsSpan(bitmap.Offset, bitmap.ByteCount).ToArray();
    }

    private static string[] Comments(DocumentViewModel doc) => [.. WpfThread.Wait(doc.Client!.ListAnnotationsAsync(CancellationToken.None)).Items.Select(i => i.ToString())];

    /// <summary>Todo lo pendiente quedó en el disco.</summary>
    private static void Safe(DocumentViewModel doc) => Assert.True(doc.Draft.Write(), doc.Draft.Problem);

    /// <summary>Se abre THOR otra vez y se elige recuperar todo.</summary>
    private static List<string> Recover(MainWindow w, int expected, Func<IReadOnlyList<SavedDraft>, DraftAnswer>? answer = null)
    {
        var warnings = new List<string>();
        int offered = 0;
        w.Warn = warnings.Add;
        w.AskAboutDrafts = (found, _) =>
        {
            offered = found.Count;
            return answer?.Invoke(found) ?? new DraftAnswer(found);
        };
        WpfThread.Wait(w.OfferDraftsAsync(Task.CompletedTask), seconds: 60);
        Assert.Equal(expected, offered);
        return warnings;
    }

    // ---------------------------------------------------------------- Borradores

    [Fact]
    public void WithoutAsking_NothingIsWritten() => InThor(() =>
    {
        Assert.Null(Preferences.DraftDays);
        Window(w =>
        {
            var doc = Open(w, Pdf("Ficticio.pdf", Document(3)));
            Note(doc);
            Assert.False(doc.Draft.Write());
            Thread.Sleep(200);
            WpfThread.Pump();
            Assert.False(Directory.Exists(Drafts));
        });
        Window(w => Recover(w, 0));
        Assert.False(File.Exists(SessionFile));
    });

    /// <summary>Aparece solo al cambiar algo, crece solo con lo nuevo, y se va al guardar o al cerrar sin guardar.</summary>
    [Fact]
    public void TheDraftFollowsTheChanges_AndLeavesWithThem() => InThor(() =>
    {
        Preferences.DraftDays = 3;
        string path = Pdf("Ficticio.pdf", Document(3));
        byte[] original = File.ReadAllBytes(path);
        Window(w =>
        {
            var doc = Open(w, path);
            Thread.Sleep(150);
            WpfThread.Pump();
            Assert.Empty(DraftFiles); // abrir no es cambiar
            Note(doc, "Secreto ficticio 7731");
            WpfThread.PumpUntil(() => doc.Draft.FilePath is not null, "El borrador no apareció solo.");
            Safe(doc);
            string draft = Assert.Single(DraftFiles);
            Assert.Equal(original, File.ReadAllBytes(path)); // el original no se toca
            Assert.True(DraftFolder.InUse(draft)); // otro THOR no se lo puede llevar
            long before = new FileInfo(draft).Length;
            Note(doc);
            Safe(doc);
            Assert.Equal(draft, Assert.Single(DraftFiles)); // el mismo, y solo lo nuevo
            Assert.InRange(new FileInfo(draft).Length - before, 1, 2000);

            // Guardar lo borra; otro cambio empieza uno nuevo, sobre el archivo guardado.
            byte[] saved = WpfThread.Wait(doc.SaveWithChangesAsync());
            string copy = Pdf("Guardado.pdf", saved);
            doc.MarkSaved(copy);
            Assert.True(doc.Draft.Write());
            Assert.Empty(DraftFiles);
            Note(doc);
            Safe(doc);
            string second = Assert.Single(DraftFiles);

            // Deshacerlo todo deja el documento como estaba: no hay nada que recuperar.
            WpfThread.Wait(doc.UndoAnnotationAsync());
            Assert.False(doc.HasUnsavedChanges);
            Assert.True(doc.Draft.Write());
            Assert.False(File.Exists(second));
            Note(doc);
            Safe(doc);
        });
        Assert.Empty(DraftFiles); // se cerró sin guardar: fue su decisión
    });

    /// <summary>Todo lo que se puede hacer sin guardar vuelve igual, el borrador anterior se reemplaza, y guardar funciona como siempre.</summary>
    [Fact]
    public void AfterASuddenEnd_EverythingComesBack() => InThor(() =>
    {
        Preferences.DraftDays = 1;
        string path = Pdf("Ficticio.pdf", Document(3)), form = Pdf("Formulario.pdf", MiniPdf.FormDocument());
        (string[] Comments, byte[] First, byte[] Third, float Width) before = default;
        string field = "";
        Window(w =>
        {
            var doc = Open(w, path);
            Note(doc, "ñandú, «comillas» y 🙂");
            WpfThread.Wait(doc.AddStampAsync(doc.Pages[0], StampKind.Approved, 0.5, 0.2, 0xE0322D));
            WpfThread.Wait(doc.AddShapeAsync(doc.Pages[2], ShapeKind.Rectangle, 0.2, 0.2, 0.6, 0.5, 0x2457D6, 3));
            WpfThread.Wait(doc.UndoAnnotationAsync());
            Safe(doc); // y sigue después
            WpfThread.Wait(doc.AddInkAsync(doc.Pages[2], [(0.1, 0.1), (0.3, 0.4), (0.6, 0.3)], 0xE0322D, 4));
            WpfThread.Wait(doc.AddTextAsync(doc.Pages[2], 0.1f, 0.7f, 0.5f, "Párrafo agregado: ñandú", null, true));
            WpfThread.Wait(doc.AddImageAsync(doc.Pages[2], 0.6f, 0.75f, 0.2f, Png(), false));
            WpfThread.Wait(doc.RotatePageAsync(doc.Pages[2], 1));
            before = (Comments(doc), Picture(doc, 0), Picture(doc, 2), (float)doc.Pages[2].WidthPt);
            Safe(doc);

            var other = Open(w, form);
            WpfThread.Wait(other.LoadFormFieldsAsync());
            other.FormFields.Single().Text = "Valor escrito y no guardado";
            WpfThread.Wait(other.SetFormFieldAsync(other.FormFields.Single(), FormFieldAction.SetText));
            field = other.FormFields.Single().Text;
            Safe(other);
        }, crash: true);
        string[] left = DraftFiles;
        Assert.Equal(2, left.Length);
        byte[][] originals = [File.ReadAllBytes(path), File.ReadAllBytes(form)];

        Window(w =>
        {
            Assert.Equal("", string.Join("\n", Recover(w, 2)));
            Assert.Equal(2, Tabs(w).Count);
            var doc = Tabs(w).Single(d => d.FilePath == path);
            Assert.True(doc.HasUnsavedChanges);
            Assert.Equal(before.Comments, Comments(doc));
            Assert.True(before.First.AsSpan().SequenceEqual(Picture(doc, 0)), "La página 1 no quedó igual.");
            Assert.True(before.Third.AsSpan().SequenceEqual(Picture(doc, 2)), "La página 3 no quedó igual.");
            Assert.Equal(before.Width, (float)doc.Pages[2].WidthPt);
            Assert.False(doc.CanUndo || doc.CanRedo); // lo recuperado no se deshace de a uno

            var other = Tabs(w).Single(d => d.FilePath == form);
            WpfThread.Wait(other.LoadFormFieldsAsync());
            Assert.Equal(field, other.FormFields.Single().Text);

            // Los de antes ya no están: cada documento tiene el suyo, nuevo.
            Assert.Equal(2, DraftFiles.Length);
            Assert.Empty(DraftFiles.Intersect(left));
            Assert.Equal(originals, [File.ReadAllBytes(path), File.ReadAllBytes(form)]);

            // Se guarda como siempre, y ahí se va.
            string copy = Pdf("Recuperado.pdf", WpfThread.Wait(doc.SaveWithChangesAsync()));
            doc.MarkSaved(copy);
            Assert.True(doc.Draft.Write());
            Assert.Single(DraftFiles);
            var again = Open(w, copy);
            Assert.Equal(before.Comments.Length, Comments(again).Length);
            Assert.True(before.First.AsSpan().SequenceEqual(Picture(again, 0)), "Guardado, la página 1 no quedó igual.");
        });
        Assert.Empty(DraftFiles);
    });

    /// <summary>Caer dos veces seguidas: la segunda, con lo recuperado más lo nuevo. También si el documento ya no era el archivo (OCR, campos creados).</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TwoSuddenEnds_AndAReplacedContent(bool large) => InThor(() =>
    {
        Preferences.DraftDays = 7;
        // Desde 1 MB se guarda solo la diferencia con el archivo.
        byte[] noise = new byte[large ? 2 << 20 : 5000];
        new Random(5).NextBytes(noise);
        string path = Pdf("Ficticio.pdf", [.. Document(3), .. "\n%"u8, .. noise.Select(b => (byte)(b | 0x80))]);
        byte[] processed = [];
        Window(w =>
        {
            var doc = Open(w, path);
            Note(doc, "Antes del cambio de contenido");
            Safe(doc);
            processed = WpfThread.Wait(doc.SaveWithChangesAsync());
            WpfThread.Wait(doc.ReplaceContentAsync(processed));
            Assert.Equal(large, doc.Changes.Delta is not null);
            Note(doc, "Uno");
            Safe(doc);
            Assert.Single(DraftFiles); // el de antes del reemplazo ya no sirve
        }, crash: true);
        Window(w =>
        {
            Assert.Equal("", string.Join("\n", Recover(w, 1)));
            Assert.Equal(2, Comments(Tabs(w).Single()).Length);
            Note(Tabs(w).Single(), "Dos");
            Safe(Tabs(w).Single());
        }, crash: true);
        Assert.Single(DraftFiles);
        Window(w =>
        {
            Assert.Equal("", string.Join("\n", Recover(w, 1)));
            Assert.Equal(3, Comments(Tabs(w).Single()).Length);
            Assert.Contains(Comments(Tabs(w).Single()), c => c.Contains("Dos", StringComparison.Ordinal));
        });
        Assert.Empty(DraftFiles);
    });

    /// <summary>Al recuperar, el borrador nuevo puede quedar escrito antes de que se le diga de cuál viene: el viejo se borra igual, o tras otra caída se ofrecería dos veces el mismo documento.</summary>
    [Fact]
    public void TheRecoveredDraft_Goes_EvenIfTheNewOneWasFirst() => InThor(() =>
    {
        Preferences.DraftDays = 7;
        string path = Pdf("Ficticio.pdf", Document(2));
        Window(w =>
        {
            var doc = Open(w, path);
            Note(doc);
            Safe(doc);
            string now = Assert.Single(DraftFiles), before = Path.Combine(Drafts, "anterior" + DraftFolder.Extension);
            File.WriteAllBytes(before, new byte[500]);
            doc.Draft.Replaces(before);
            Safe(doc); // sin ningún cambio más
            Assert.Equal([now], DraftFiles);
        }, crash: true);
        Window(w => Assert.Equal("", string.Join("\n", Recover(w, 1))));
        Assert.Empty(DraftFiles);
    });

    /// <summary>El archivo cambió, o ya no está: no se le aplica nada, se dice por qué y el borrador sigue ahí por si vuelve.</summary>
    [Fact]
    public void AnotherFileInItsPlace_IsNotTouched() => InThor(() =>
    {
        Preferences.DraftDays = 3;
        string path = Pdf("Ficticio.pdf", Document(3)), gone = Pdf("Movido.pdf", Document(2));
        Window(w =>
        {
            foreach (string file in new[] { path, gone })
            {
                var doc = Open(w, file);
                Note(doc);
                Safe(doc);
            }
        }, crash: true);
        byte[] original = File.ReadAllBytes(path), other = File.ReadAllBytes(path);
        other[Array.LastIndexOf(other, (byte)'T')]++; // el mismo largo
        File.WriteAllBytes(path, other);
        File.Move(gone, gone + ".otro");
        Window(w =>
        {
            string said = Assert.Single(Recover(w, 2));
            Assert.Contains("«Ficticio.pdf»: el archivo cambió", said, StringComparison.Ordinal);
            Assert.Contains("«Movido.pdf»: el archivo ya no está", said, StringComparison.Ordinal);
            Assert.Empty(Tabs(w));
            Assert.Equal(2, DraftFiles.Length);
        });
        Assert.Equal(other, File.ReadAllBytes(path));

        // Vuelven los dos: se recupera.
        File.WriteAllBytes(path, original);
        File.Move(gone + ".otro", gone);
        Window(w =>
        {
            Assert.Equal("", string.Join("\n", Recover(w, 2)));
            Assert.All(Tabs(w), d => Assert.Single(Comments(d)));
        });
        Assert.Empty(DraftFiles);
    });

    /// <summary>Uno dañado no se usa ni estorba a los demás; «Ahora no» no borra nada, y descartar los borra.</summary>
    [Fact]
    public void Damaged_Later_AndDiscard() => InThor(() =>
    {
        Preferences.DraftDays = 3;
        string path = Pdf("Ficticio.pdf", Document(3));
        Window(w =>
        {
            Note(Open(w, path));
            Safe(Tabs(w).Single());
        }, crash: true);
        File.WriteAllText(Path.Combine(Drafts, "dañado" + DraftFolder.Extension), "esto no es un borrador");
        int unreadable = 0;
        Window(w =>
        {
            w.AskAboutDrafts = (found, bad) =>
            {
                unreadable = bad;
                Assert.Equal(path, Assert.Single(found).Info.Path);
                return new DraftAnswer([]);
            };
            WpfThread.Wait(w.OfferDraftsAsync(Task.CompletedTask));
            Assert.Empty(Tabs(w));
        });
        Assert.Equal(1, unreadable);
        Assert.Equal(2, DraftFiles.Length);
        Window(w => Recover(w, 1, _ => new DraftAnswer([], Discard: true)));
        Assert.EndsWith("dañado" + DraftFolder.Extension, Assert.Single(DraftFiles), StringComparison.Ordinal); // ese vence solo
        File.SetLastWriteTimeUtc(DraftFiles[0], DateTime.UtcNow.AddDays(-4));
        Window(w => Recover(w, 0));
        Assert.Empty(DraftFiles);
    });

    /// <summary>«No recordar», o dejar de guardar borradores, los borra en el acto, también el del documento abierto, que sigue con sus cambios.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SayingNo_ErasesThemNow(bool stopRemembering) => InThor(() =>
    {
        Preferences.DraftDays = 3;
        Preferences.RestoreTabs = true;
        string path = Pdf("Ficticio.pdf", Document(3)), second = Pdf("Otro.pdf", Document(2));
        Window(w =>
        {
            Note(Open(w, second));
            Safe(Tabs(w).Single());
        }, crash: true);
        Window(w =>
        {
            w.RestoreSession(show: true);
            var doc = Open(w, path);
            Note(doc);
            Safe(doc);
            w.SaveSession();
            Assert.Equal((2, true), (DraftFiles.Length, File.Exists(SessionFile)));
            if (stopRemembering) RecentFiles.SetEnabled(false);
            else
            {
                Preferences.DraftDays = 0;
                Assert.Equal(0, MainWindow.ApplyDraftChoice());
            }
            WpfThread.PumpUntil(() => DraftFiles.Length == 0, "Quedó un borrador.");
            Assert.Equal(!stopRemembering, File.Exists(SessionFile));
            Assert.True(doc.HasUnsavedChanges);
            Note(doc);
            Thread.Sleep(200);
            WpfThread.Pump();
            Assert.Empty(DraftFiles);
        });
    });

    /// <summary>De un documento con contraseña no queda nada en el disco: el borrador no lleva su contraseña, y sin ella serían sus datos a la vista de quien use la cuenta.</summary>
    [Fact]
    public void WithAPassword_ThereIsNoDraft() => InThor(() =>
    {
        Preferences.DraftDays = 3;
        string plain = Pdf("Ficticio.pdf", Document(2));
        Window(w =>
        {
            var doc = Open(w, plain);
            string locked = Pdf("Protegido.pdf", WpfThread.Wait(doc.Client!.ProtectAsync(new ProtectRequest("", "permisos ficticios", true, true, true, true, true, true), CancellationToken.None)));
            var secret = Open(w, locked);
            Assert.True(secret.IsEncrypted);
            Note(secret);
            Assert.True(secret.HasUnsavedChanges);
            Assert.False(secret.Draft.Write());
            Thread.Sleep(200);
            Assert.Empty(DraftFiles);
        });
    });

    /// <summary>Si el disco falla, se avisa y se sigue trabajando.</summary>
    [Fact]
    public void WhenTheDiskFails_ThorSaysSo_AndGoesOn() => InThor(() =>
    {
        Preferences.DraftDays = 3;
        File.WriteAllText(Drafts, "un archivo donde iría la carpeta");
        Window(w =>
        {
            var doc = Open(w, Pdf("Ficticio.pdf", Document(3)));
            Note(doc);
            Assert.False(doc.Draft.Write());
            Assert.NotNull(doc.Draft.Problem);
            var status = (TextBlock)w.FindName("StatusText");
            WpfThread.PumpUntil(() => status.Text.Contains("No se pudo guardar el borrador de «Ficticio.pdf»", StringComparison.Ordinal), "No se avisó.");
            Note(doc);
            Assert.Equal(2, Comments(doc).Length);
            File.Delete(Drafts); // vuelve a haber espacio
            Note(doc);
            Safe(doc);
            Assert.Null(doc.Draft.Problem);
        });
    });

    /// <summary>Demasiados cambios para recordarlos: lo que se alcanzó a escribir se recupera, y se dice que había más.</summary>
    [Fact]
    public void WhatDidNotFit_IsSaid() => InThor(() =>
    {
        Preferences.DraftDays = 3;
        string path = Pdf("Ficticio.pdf", Document(3));
        long limit = ChangeLog.MaxBytes;
        try
        {
            Window(w =>
            {
                var doc = Open(w, path);
                Note(doc, "Uno");
                Safe(doc);
                ChangeLog.MaxBytes = 1000;
                Note(doc, new string('x', 2000));
                Assert.False(doc.CanRecoverChanges);
                Assert.False(doc.Draft.Write());
                Assert.False(doc.Draft.Write()); // una marca, no una por intento
            }, crash: true);
            ChangeLog.MaxBytes = limit;
            Window(w =>
            {
                Assert.Contains("los primeros 1 cambios, pero había más", Assert.Single(Recover(w, 1)), StringComparison.Ordinal);
                Assert.Single(Comments(Tabs(w).Single()));
            });
        }
        finally
        {
            ChangeLog.MaxBytes = limit;
        }
    });

    /// <summary>Un borrador no puede pedirle al motor otra cosa que un cambio, y todo lo que cambia un documento se puede repetir: si se agrega un pedido y no se anota aquí, se perdería.</summary>
    [Fact]
    public void OnlyChanges_AreRepeated_AndEveryChangeIs() => InThor(() =>
    {
        string path = Pdf("Ficticio.pdf", Document(3));
        Window(w =>
        {
            var doc = Open(w, path);
            var note = DraftStep.Of((int)MessageType.AddNote, MessageCodec.Encode(new AddNoteRequest(0, 0.5f, 0.5f, 0xFFE600, "Válida")));
            var info = new DraftInfo(path, 1, new byte[32], DateTime.UtcNow);
            var result = WpfThread.Wait(doc.ApplyDraftAsync(new DraftContent(info, null, [note, DraftStep.Of((int)MessageType.CloseDocument, default), note], false)));
            Assert.Equal((1, 3), (result.Applied, result.Total));
            Assert.Single(Comments(doc));
        });

        string source = File.ReadAllText(Path.Combine(Root(), "src", "ThorPdf.App", "Engine", "RenderClient.cs"));
        var used = Sent().Matches(source).Select(m => Enum.Parse<MessageType>(m.Groups[1].Value)).ToHashSet();
        Assert.True(used.Count > 20, $"Solo se encontraron {used.Count}.");
        Assert.Equal(used.Order(), DraftStore.Changes.Order());
    });

    [GeneratedRegex(@"(?:ChangeAsync|SendOkAsync|PlaceAsync|new ChangeStep)\(MessageType\.(\w+)")]
    private static partial Regex Sent();

    private static string Root()
    {
        string at = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(at, "ThorPdf.slnx"))) at = Path.GetDirectoryName(at)!;
        return at;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoCounters { public ulong Reads, Writes, Others, ReadBytes, WriteBytes, OtherBytes; }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessIoCounters(IntPtr process, out IoCounters counters);

    private static double Moved()
    {
        using var me = Process.GetCurrentProcess();
        Assert.True(GetProcessIoCounters(me.Handle, out var io));
        return (io.ReadBytes + io.WriteBytes) / (1024.0 * 1024);
    }

    /// <summary>
    /// Lo que cuesta con un documento grande: el primero lee el archivo entero, y los demás solo escriben lo nuevo. Se cuentan los bytes leídos y escritos; el tiempo de cada uno depende del disco,
    /// porque llega hasta él, y ocurre fuera del hilo de la ventana.
    /// </summary>
    [Fact]
    public void ItCosts_LittleAfterTheFirst() => InThor(() =>
    {
        Preferences.DraftDays = 3;
        DocumentDraft.Delay = TimeSpan.FromHours(1); // solo se escribe cuando lo pide la prueba
        byte[] noise = new byte[100 << 20];
        new Random(7).NextBytes(noise);
        string path = Pdf("Grande.pdf", MiniPdf.Build(
        [
            MiniPdf.Obj("<< /Type /Catalog /Pages 2 0 R >>"), MiniPdf.Obj("<< /Type /Pages /Kids [3 0 R] /Count 1 >>"),
            MiniPdf.Obj("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] >>"), MiniPdf.Stream("/Type /EmbeddedFile", noise),
        ]));
        noise = [];
        Window(w =>
        {
            var doc = Open(w, path);
            // Los puntos de una página también llegan por una tubería, y contarían: se espera a que termine de dibujarse la nota.
            void Drawn() => WpfThread.PumpUntil(() => doc.Pages.All(p => !p.IsRendering && !p.IsThumbRendering) && doc.Client!.IsIdle, "La nota no terminó de dibujarse.");
            Note(doc);
            Drawn();
            double before = Moved();
            var clock = Stopwatch.StartNew();
            Safe(doc);
            double first = clock.Elapsed.TotalMilliseconds, whole = Moved() - before, later = 0;
            var times = new List<double>();
            for (int i = 0; i < 20; i++)
            {
                Note(doc);
                Drawn();
                before = Moved();
                clock.Restart();
                Safe(doc);
                times.Add(clock.Elapsed.TotalMilliseconds);
                later = Math.Max(later, Moved() - before);
            }
            times.Sort();
            DocumentNoticesTests.Report($"Borrador de un PDF de 100 MB: el primero {first:0} ms, cada cambio después {times[10]:0} ms ({times[^1]:0} como máximo) y {later:0.00} MB leídos y escritos, y ocupa {new FileInfo(DraftFiles.Single()).Length / 1024} KB.");
            Assert.True(whole > 90, $"El primero movió {whole:0.0} MB: la cuenta no sirve.");
            Assert.True(later < 1, $"Escribir un cambio movió {later:0.0} MB, y el primero {whole:0.0}.");
            Assert.True(times[10] < first, $"Escribir un cambio tarda {times[10]:0} ms y el primero {first:0} ms.");
            Assert.InRange(new FileInfo(DraftFiles.Single()).Length, 1, 64 * 1024);
        });
    });

    // ---------------------------------------------------------------- La ventana que pregunta

    [Fact]
    public void TheQuestion_IsClear_AndEscKeepsEverything() => InThor(() =>
    {
        var now = new DateTime(2026, 12, 30, 12, 0, 0);
        SavedDraft Draft(string name, bool exists) => new(@"C:\nada", new DraftInfo(@"D:\Documentos ficticios\" + name, 10, new byte[32], now), now.AddMinutes(-8).ToUniversalTime(), exists);
        foreach (bool english in new[] { false, true })
        {
            Preferences.Language = english ? AppLanguage.English : AppLanguage.Spanish;
            Localization.Install();
            var window = new DraftsWindow([Draft("Contrato de arriendo ficticio.pdf", true), Draft("Informe anual con un nombre bastante largo para que pase al otro renglón.pdf", true), Draft("Movido.pdf", false)], 1, now);
            window.Show();
            WpfThread.Pump();
            if (!english) SaveProblemDialogTests.Picture(window, "recuperar-cambios");
            var boxes = All<CheckBox>(window).ToList();
            Assert.Equal([true, true, false], boxes.Select(b => b.IsChecked == true && b.IsEnabled));
            var recover = All<Button>(window).Single(b => b.IsDefault);
            foreach (var box in boxes) box.IsChecked = false;
            Assert.False(recover.IsEnabled);
            boxes[1].IsChecked = true;
            Press(recover);
            Assert.Equal("Informe", Path.GetFileName(Assert.Single(window.Answer.Recover).Info.Path)[..7]);
            Assert.False(window.Answer.Discard);
        }

        Preferences.Language = AppLanguage.Spanish;
        Localization.Install();
        var second = new DraftsWindow([Draft("Uno.pdf", true)], 0, now) { Confirm = (_, _, _) => false };
        second.Show();
        WpfThread.Pump();
        Press(All<Button>(second).Single(b => b.Content is AccessText { Text: "_Descartar todos" }));
        Assert.True(second.IsVisible); // no se confirmó
        Press(All<Button>(second).Single(b => b.IsCancel));
        Assert.Equal((0, false), (second.Answer.Recover.Count, second.Answer.Discard));
        Assert.False(second.IsVisible);
    });

    // ---------------------------------------------------------------- Pestañas de la última vez

    /// <summary>Veinte pestañas: solo la que se mira abre su archivo y su motor. Las demás, al elegirlas, en el mismo lugar.</summary>
    [Fact]
    public void TwentyTabs_OnlyTheOneInView_HasAnEngine() => InThor(() =>
    {
        Preferences.RestoreTabs = true;
        string[] files = [.. Enumerable.Range(1, 20).Select(i => Pdf($"Ficticio {i:00}.pdf", Document(i % 3 + 1)))];
        MainWindow.Session.Save(new SavedSession(files, 4));
        File.Delete(files[9]);
        Window(w =>
        {
            var clock = Stopwatch.StartNew();
            w.RestoreSession(show: true);
            double restored = clock.Elapsed.TotalMilliseconds;
            WpfThread.PumpUntil(() => Tabs(w)[4].IsLoaded);
            DocumentNoticesTests.Report($"Volver a mostrar 20 pestañas: {restored:0} ms, y la que se ve quedó lista a los {clock.ElapsedMilliseconds} ms.");
            Assert.Equal(files, Tabs(w).Select(d => d.FilePath));
            Assert.Single(Tabs(w), d => d.EngineProcessId is not null);
            Assert.Equal(19, Tabs(w).Count(d => d.IsWaiting));
            Assert.All(files.Where((_, i) => i is not 4 and not 9), f => File.Move(f, f, overwrite: true)); // nadie más los tiene tomados

            // Otra: ocupa su lugar y no se repite.
            var tabs = (TabControl)w.FindName("Tabs");
            tabs.SelectedItem = Tabs(w)[12];
            WpfThread.PumpUntil(() => Tabs(w)[12].IsLoaded);
            Assert.Equal(files, Tabs(w).Select(d => d.FilePath));
            Assert.Same(Tabs(w)[12], tabs.SelectedItem);
            Assert.Equal(2, Tabs(w).Count(d => d.EngineProcessId is not null));

            // La que ya no está lo dice en la pestaña, sin ninguna ventana encima.
            tabs.SelectedItem = Tabs(w)[9];
            WpfThread.PumpUntil(() => Tabs(w)[9].Error is not null);
            Assert.Contains("No se encontró el archivo", Tabs(w)[9].Error, StringComparison.Ordinal);
            Assert.Empty(w.OwnedWindows);
            Assert.Equal(20, Tabs(w).Count);

            // Abrirla desde el Explorador, si está en espera, es elegirla.
            WpfThread.Wait(w.OpenFileAsync(files[15]));
            WpfThread.PumpUntil(() => Tabs(w)[15].IsLoaded);
            Assert.Equal(20, Tabs(w).Count);
            Assert.Equal(3, Tabs(w).Count(d => d.EngineProcessId is not null));

            // Volver a la que falló, ya de vuelta en su lugar, la abre.
            File.WriteAllBytes(files[9], Document(1));
            tabs.SelectedItem = Tabs(w)[9];
            WpfThread.PumpUntil(() => Tabs(w)[9].IsLoaded);

            // Cerrar una en espera no la abre, y no vuelve.
            Assert.True(WpfThread.Wait(w.CloseDocumentAsync(Tabs(w)[0])));
            w.SaveSession();
            Assert.Equal(files.Skip(1), MainWindow.Session.Load()!.Files);
            Assert.Equal(8, MainWindow.Session.Load()!.Active);
        });
    });

    /// <summary>Se anotan solas, sin contraseñas ni nada más que la ruta, y al apagarlo no queda el archivo.</summary>
    [Fact]
    public void TabsAreNoted_OnlyIfAsked() => InThor(() =>
    {
        string path = Pdf("Ficticio.pdf", Document(2));
        Window(w =>
        {
            w.RestoreSession(show: true);
            Open(w, path);
            w.SaveSession();
            Assert.False(File.Exists(SessionFile)); // apagado mientras no se pida
            Preferences.RestoreTabs = true;
            MainWindow.ApplySessionChoice();
            Open(w, Pdf("Otro.pdf", Document(1)));
            WpfThread.PumpUntil(() => MainWindow.Session.Load() is { Files.Count: 2 }, "Las pestañas no se anotaron solas.");
            Assert.DoesNotContain("Titulo", File.ReadAllText(SessionFile), StringComparison.Ordinal);
            Preferences.RestoreTabs = false;
            MainWindow.ApplySessionChoice();
            Assert.False(File.Exists(SessionFile));
        });
        Window(w =>
        {
            w.RestoreSession(show: true);
            Assert.Empty(Tabs(w));
        });
    });

    /// <summary>THOR se cerró de golpe con pestañas y cambios: vuelven las dos cosas, y el documento no se abre dos veces.</summary>
    [Fact]
    public void TabsAndDrafts_ComeBackTogether() => InThor(() =>
    {
        Preferences.DraftDays = 3;
        Preferences.RestoreTabs = true;
        string[] files = [Pdf("Uno.pdf", Document(2)), Pdf("Dos.pdf", Document(3)), Pdf("Tres.pdf", Document(1))];
        Window(w =>
        {
            w.RestoreSession(show: true);
            foreach (string file in files) Open(w, file);
            foreach (int i in new[] { 1, 2 })
            {
                Note(Tabs(w)[i]);
                Safe(Tabs(w)[i]);
            }
            w.SaveSession();
        }, crash: true);
        Window(w =>
        {
            w.RestoreSession(show: true);
            Assert.Equal("", string.Join("\n", Recover(w, 2))); // una es la que se está abriendo, la otra sigue en espera
            Assert.Equal(files, Tabs(w).Select(d => d.FilePath));
            Assert.Equal([false, true, true], Tabs(w).Select(d => d.HasUnsavedChanges));
            Assert.True(Tabs(w)[0].IsWaiting);
        });
    });

    /// <summary>Se cayó mientras abría las pestañas: la próxima vez están, pero ninguna se abre sola, para no caer otra vez con el mismo archivo.</summary>
    [Fact]
    public void ACrashWhileOpeningTheTabs_IsNotRepeated() => InThor(() =>
    {
        var settling = MainWindow.Settling;
        try
        {
            Preferences.RestoreTabs = true;
            MainWindow.Session.Save(new SavedSession([Pdf("Uno.pdf", Document(1)), Pdf("Dos.pdf", Document(1))], 1));
            Assert.True(MainWindow.Session.Begin()); // y no alcanza a terminar
            Window(w =>
            {
                w.RestoreSession(show: true);
                Thread.Sleep(100);
                WpfThread.Pump();
                Assert.Equal(2, Tabs(w).Count(d => d.IsWaiting));
                Assert.DoesNotContain(Tabs(w), d => d.IsArriving);
                Assert.Contains("elija cuál abrir", ((TextBlock)w.FindName("StatusText")).Text, StringComparison.Ordinal);
            });
            // Se cerró por las buenas: la siguiente es como siempre.
            MainWindow.Settling = TimeSpan.FromMilliseconds(100);
            Window(w =>
            {
                w.RestoreSession(show: true);
                Assert.True(File.Exists(SessionFile + ".abriendo"));
                WpfThread.PumpUntil(() => Tabs(w)[1].IsLoaded);
                WpfThread.PumpUntil(() => !File.Exists(SessionFile + ".abriendo"), "No se dio por bien iniciado.");
            });
        }
        finally
        {
            MainWindow.Settling = settling;
        }
    });

    /// <summary>Windows vuelve a abrir THOR solo si hay pestañas o borradores que devolver, y no sabe nada más.</summary>
    [Fact]
    public void WindowsReopensThor_OnlyIfThereIsSomethingToBringBack() => InThor(() =>
    {
        try
        {
            ComeBack.Apply();
            Assert.Null(ComeBack.Registered()); // una prueba no es THOR
            ComeBack.Allowed = true;
            ComeBack.Apply();
            Assert.Null(ComeBack.Registered());
            Preferences.DraftDays = 3;
            MainWindow.ApplyDraftChoice();
            Assert.Equal((ComeBack.Argument, 8u), ComeBack.Registered());
            Preferences.DraftDays = 0;
            MainWindow.ApplyDraftChoice();
            Assert.Null(ComeBack.Registered());
            Preferences.RestoreTabs = true;
            MainWindow.ApplySessionChoice();
            Assert.Equal((ComeBack.Argument, 8u), ComeBack.Registered());
            RecentFiles.SetEnabled(false);
            MainWindow.ApplySessionChoice();
            Assert.Null(ComeBack.Registered());
        }
        finally
        {
            RecentFiles.SetEnabled(false);
            ComeBack.Apply();
            ComeBack.Allowed = false;
        }
    });

    private static byte[] Png()
    {
        var pixels = new byte[60 * 40 * 3];
        for (int i = 0; i < pixels.Length; i++) pixels[i] = (byte)(i * 7);
        var bitmap = System.Windows.Media.Imaging.BitmapSource.Create(60, 40, 96, 96, System.Windows.Media.PixelFormats.Rgb24, null, pixels, 180);
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder { Frames = { System.Windows.Media.Imaging.BitmapFrame.Create(bitmap) } };
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }
}
