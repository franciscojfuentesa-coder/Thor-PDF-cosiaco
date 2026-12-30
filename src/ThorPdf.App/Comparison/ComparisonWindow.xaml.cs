using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using ThorPdf.App.Engine;
using ThorPdf.App.ViewModels;
using ThorPdf.Core.Comparison;

namespace ThorPdf.App;

/// <summary>
/// Dos versiones de un documento, lado a lado: lo agregado, lo eliminado, lo modificado y lo que cambió de lugar, señalado en las páginas y en una lista. Solo se mira: ningún archivo
/// cambia y nada se guarda. Cada PDF se abre en su propio motor aislado; el cálculo recibe solo el texto.
/// </summary>
public sealed partial class ComparisonWindow : Window
{
    private readonly CancellationTokenSource _stop = new();
    private readonly ComparisonSide _old, _new;
    private List<ChangeEntry> _entries = [];
    private ComparisonResult? _result, _whole;

    /// <summary>La comparación solo con lo que leyó el OCR, sin haber mirado las páginas; null si no se miró ninguna.</summary>
    private ComparisonResult? _asRead;
    private ComparisonResult? _looked;
    private CancellationTokenSource? _stopStep;
    private PageArea? _leader;
    private double _ratio = 1;
    private bool _zooming, _placing;

    /// <summary>Las pruebas eligen aquí el archivo del informe y reciben los avisos.</summary>
    internal Func<string, string?>? AskFile { get; set; }
    internal Action<string>? Informed { get; set; }

    /// <summary>Abrir, leer y comparar. Las pruebas lo esperan.</summary>
    internal Task Work { get; private set; } = Task.CompletedTask;

    internal (ComparisonSide Old, ComparisonSide New) Sides => (_old, _new);
    internal ComparisonResult? Result => _result;
    internal IReadOnlyList<ChangeEntry> Entries => _entries;
    internal ListBox List => Changes;
    internal (string Summary, string Notes) Told => (Summary.Text, Notes.Text);

    internal ComparisonWindow(string oldPath, string newPath)
    {
        InitializeComponent();
        Title = L.T("Comparar documentos") + " — THOR PDF";
        _old = new ComparisonSide(oldPath, L.T("Anterior"));
        _new = new ComparisonSide(newPath, L.T("Nuevo"));
        Grid.SetColumn(_new.Panel, 2);
        Body.Children.Insert(0, _old.Panel);
        Body.Children.Insert(1, _new.Panel);
        foreach (var side in new[] { _old, _new })
        {
            var (area, other) = (side.Area, side == _old ? _new : _old);
            area.MarksOf = page => side.Marks?.Of(page, Selected) ?? [];
            // Manda el que la persona mueve: el otro lo sigue. Sin esto se empujarían entre los dos.
            area.PreviewMouseWheel += (_, _) => _leader = area;
            area.PreviewMouseDown += (_, _) => _leader = area;
            area.PreviewKeyDown += (_, _) => _leader = area;
            area.PreviewTouchDown += (_, _) => _leader = area;
            area.Scrolled += () => FollowTheLeader(area, side, other);
            area.Viewer.ViewChanged += () => ZoomTogether(side, other);
        }
        Summary.Text = L.T("Comparando…");
        Notes.Text = L.T("Se compara solo el texto. Los archivos no cambian.");
        Loaded += (_, _) => Work = RunAsync();
        Closed += async (_, _) =>
        {
            _stop.Cancel();
            _stopStep?.Cancel();
            try { await Work; }
            catch (OperationCanceledException) { }
            await _old.DisposeAsync();
            await _new.DisposeAsync();
            _stop.Dispose();
        };
    }

    // ---------------------------------------------------------------- Abrir, leer y comparar

    private async Task RunAsync()
    {
        var ct = _stop.Token;
        try
        {
            WorkText.Text = L.T("Abriendo los documentos…");
            Progress.IsIndeterminate = true;
            // De a uno: si los dos piden contraseña, se sabe de cuál es.
            foreach (var side in new[] { _old, _new })
            {
                if (await side.OpenAsync(this, ct)) continue;
                Fail(L.F($"No se comparó: falta la contraseña de «{Path.GetFileName(side.Path)}»."));
                return;
            }
            await Dispatcher.InvokeAsync(FitBoth, DispatcherPriority.Loaded);

            int total = _old.Document!.PageCount + _new.Document!.PageCount, before = 0, now = 0;
            Progress.IsIndeterminate = false;
            Progress.Maximum = total;
            void Show() => (Progress.Value, WorkText.Text) = (before + now, L.F($"Leyendo el texto: página {before + now} de {total}…"));
            Show();
            await Task.WhenAll(
                _old.ReadAsync(n => { before = n; Show(); }, ct),
                _new.ReadAsync(n => { now = n; Show(); }, ct));

            WorkText.Text = L.T("Buscando las diferencias…");
            Progress.IsIndeterminate = true;
            var (old, @new) = (_old.Text!, _new.Text!);
            var result = await Task.Run(() => DocumentComparison.Compare(old, @new, ct), ct);
            string? trouble = null;
            if (result.Old.RecognizedPages + result.New.RecognizedPages > 0) (result, trouble) = await LookAtPagesAsync(result);
            await ShowAsync(result, ct);
            Options.IsEnabled = true;
            ExplainOptions();
            if (trouble is not null) Notes.Text = trouble + " " + ComparisonWords.Notes(_result!);
        }
        catch (OperationCanceledException)
        {
            if (IsVisible) Fail(L.T("Se canceló la comparación."));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or EngineErrorException or EngineFaultedException or Win32Exception or ObjectDisposedException or InvalidOperationException)
        {
            if (IsVisible) Fail(L.F($"No se pudo comparar: {L.M(ex.Message)}"));
        }
    }

    private void Fail(string why)
    {
        Working.Visibility = Visibility.Collapsed;
        Summary.Text = why;
        Notes.Text = L.T("Los archivos no cambiaron.");
    }

    /// <summary>Muestra un resultado, con o sin los encabezados y pies según lo que se haya elegido.</summary>
    private async Task ShowAsync(ComparisonResult whole, CancellationToken ct)
    {
        var result = IgnoreRunning.IsChecked == true ? whole.WithoutRunning() : whole;
        if (IgnoreDoubtful.IsChecked == true) result = result.WithoutDoubtful();
        var entries = await Task.Run(() => result.Changes.Select((c, i) => new ChangeEntry(result, c, i + 1)).ToList(), ct);
        _whole = whole;
        ShowResult(result, entries);
    }

    private void ShowResult(ComparisonResult result, List<ChangeEntry> entries)
    {
        var chosen = Selected?.Change;
        (_result, _entries) = (result, entries);
        _old.Marks = new ChangeMarks(result.Old, old: true, entries);
        _new.Marks = new ChangeMarks(result.New, old: false, entries);
        Working.Visibility = Visibility.Collapsed;
        Summary.Text = ComparisonWords.Summary(result);
        Notes.Text = ComparisonWords.Notes(result);
        Changes.ItemsSource = entries;
        Tools.IsEnabled = true;
        PreviousButton.IsEnabled = NextButton.IsEnabled = entries.Count > 0;
        UpdatePosition();
        _old.Area.RefreshMarks();
        _new.Area.RefreshMarks();
        // Al cambiar de opción se sigue en el mismo cambio, si todavía está.
        if (entries.Count > 0) Changes.SelectedIndex = chosen is null ? 0 : Math.Max(0, entries.FindIndex(e => ReferenceEquals(e.Change, chosen)));
        if (Selected is { } entry) Changes.ScrollIntoView(entry);
    }

    // ---------------------------------------------------------------- Opciones

    /// <summary>Lo que está apagado dice por qué.</summary>
    private void ExplainOptions()
    {
        if (_old.Document is not { } a || _new.Document is not { } b || _whole is not { } whole) return;
        int figures = whole.Old.Figures.Count + whole.New.Figures.Count;
        // Un timbre o una firma que está solo en la foto no es una imagen del archivo: se vio al mirar las páginas.
        PicturesButton.IsEnabled = (figures > 0 || _looked is not null) && whole.Figures is null;
        if (whole.Figures is not null) PicturesButton.ToolTip = L.T("Las imágenes ya están comparadas.");
        else if (!PicturesButton.IsEnabled) PicturesButton.ToolTip = L.T("Ninguno de los dos documentos tiene imágenes.");
        ReportButton.IsEnabled = a.CanCopy && b.CanCopy;
        if (!ReportButton.IsEnabled) ReportButton.ToolTip = L.T("El informe lleva partes del texto, y el autor de uno de estos PDF no permite copiar su contenido.");
        IgnoreRunning.IsEnabled = whole.Count(ChangeKind.Running) > 0;
        IgnoreDoubtful.IsEnabled = whole.Changes.Any(c => c.Doubtful);
        if (!IgnoreDoubtful.IsEnabled) IgnoreDoubtful.ToolTip = L.T("No hay cambios dudosos. Solo aparecen al comparar texto reconocido (OCR).");
        else IgnoreDoubtful.ToolTip = L.T("Deja fuera lo que parece un error del reconocimiento de texto, como una tilde o una viñeta. Una cifra distinta se muestra siempre.");
        CheckReading.IsEnabled = _looked is not null;
        if (_looked is null) CheckReading.ToolTip = L.T("Solo sirve si hay páginas con texto reconocido (OCR) y la misma página en el otro documento.");
        else CheckReading.ToolTip = L.T("Dibuja las dos páginas y deja fuera lo que el OCR leyó distinto pero se ve igual. Desmárquela para ver la lista tal como se leyó.");
        RecognizeButton.IsEnabled = _old.Unread.Count + _new.Unread.Count > 0;
        if (!RecognizeButton.IsEnabled) RecognizeButton.ToolTip = whole.Old.PagesWithoutText.Count + whole.New.PagesWithoutText.Count == 0
            ? L.T("Todas las páginas tienen texto: no hace falta.") : L.T("Ya se intentó con las páginas que no tienen texto.");
        if (!IgnoreRunning.IsEnabled) IgnoreRunning.ToolTip = L.T("No hay cambios en los encabezados ni en los pies.");
    }

    private void IgnoreRunning_Click(object sender, RoutedEventArgs e) => Work = After(Work, async () =>
    {
        if (_whole is { } whole) await ShowAsync(whole, _stop.Token);
    });

    /// <summary>De a una cosa: lo que se pide mientras otra está en marcha espera su turno.</summary>
    private static async Task After(Task before, Func<Task> next)
    {
        await before;
        try { await next(); }
        catch (OperationCanceledException) { }
    }

    private void Recognize_Click(object sender, RoutedEventArgs e) => Work = After(Work, RecognizeAsync);

    private async Task RecognizeAsync()
    {
        int total = _old.Unread.Count + _new.Unread.Count, before = 0, now = 0;
        if (_whole is null || total == 0) return;
        using var stop = _stopStep = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        var ct = stop.Token;
        Options.IsEnabled = false;
        Working.Visibility = Visibility.Visible;
        string? trouble = null;
        try
        {
            (Progress.IsIndeterminate, Progress.Maximum) = (false, total);
            void Show() => (Progress.Value, WorkText.Text) = (before + now, L.F($"Reconociendo el texto: página {Math.Min(before + now + 1, total)} de {total}…"));
            Show();
            var texts = await Task.WhenAll(
                _old.RecognizeAsync(n => { before = n; Show(); }, ct),
                _new.RecognizeAsync(n => { now = n; Show(); }, ct));
            WorkText.Text = L.T("Buscando las diferencias…");
            Progress.IsIndeterminate = true;
            var result = await Task.Run(() => DocumentComparison.Compare(texts[0], texts[1], ct), ct);
            ct.ThrowIfCancellationRequested();
            _old.Use(texts[0]);
            _new.Use(texts[1]);
            // De aquí en adelante la lista y las páginas deben hablar del mismo texto: cancelar deja sin mirar lo que falte, y no lo leído.
            (result, trouble) = await LookAtPagesAsync(result);
            await ShowAsync(result, CancellationToken.None);
            if ((_old.Refused ?? _new.Refused) is { } why) trouble = L.F($"Hubo páginas que no se pudieron reconocer: {L.M(why)}");
        }
        catch (OperationCanceledException)
        {
            trouble = L.T("Se canceló el reconocimiento. La lista muestra la comparación anterior.");
        }
        catch (Exception ex) when (ex is IOException or EngineErrorException or EngineFaultedException or ObjectDisposedException or InvalidOperationException)
        {
            trouble = L.F($"No se pudo reconocer el texto: {L.M(ex.Message)}");
        }
        finally
        {
            _stopStep = null;
            Working.Visibility = Visibility.Collapsed;
            Options.IsEnabled = true;
            ExplainOptions();
            if (trouble is not null && IsVisible) Notes.Text = trouble + " " + ComparisonWords.Notes(_result!);
        }
    }

    /// <summary>
    /// Un OCR lee mal un logotipo, los puntos de un índice o una tabla, y cada error parecía un cambio. Se dibujan las dos páginas y se mira si dicen lo mismo en ese lugar. Cancelar se atiende entre una
    /// página y otra, y deja la comparación de lo leído, sin mirar.
    /// </summary>
    private async Task<(ComparisonResult Result, string? Trouble)> LookAtPagesAsync(ComparisonResult read)
    {
        (_asRead, _looked) = (null, null);
        CheckReading.IsChecked = true;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        var before = _stopStep;
        _stopStep = stop;
        var ct = stop.Token;
        try
        {
            var (oldSizes, newSizes, result) = (_old.Sizes, _new.Sizes, read);
            // Primero las páginas reconocidas del nuevo y después las del anterior: puede haber en los dos.
            foreach (bool readIsNew in new[] { true, false })
            {
                var from = result;
                if (await Task.Run(() => ScanReading.Plan(from, readIsNew, oldSizes, newSizes), ct) is not { } plan) continue;
                var (model, photo) = readIsNew ? (_old, _new) : (_new, _old);
                (Progress.IsIndeterminate, Progress.Maximum) = (false, plan.Pairs.Count);
                Task looking = Task.CompletedTask;
                for (int i = 0; i < plan.Pairs.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    (Progress.Value, WorkText.Text) = (i, L.F($"Mirando las dos páginas juntas: {i + 1} de {plan.Pairs.Count}…"));
                    var pair = plan.Pairs[i];
                    // Mientras se mira una, los motores dibujan la que sigue.
                    var drawn = await Task.WhenAll(model.DrawAsync(pair.Model), photo.DrawAsync(pair.Read));
                    await looking;
                    if (drawn is [{ } a, { } b]) looking = Task.Run(() => plan.Look(pair, a, b), CancellationToken.None);
                }
                await looking;
                WorkText.Text = L.T("Buscando las diferencias…");
                Progress.IsIndeterminate = true;
                result = await Task.Run(() => plan.Finish(ct), ct);
            }
            if (result.Checks is not null) (_asRead, _looked) = (read, result);
            return (result, null);
        }
        catch (OperationCanceledException) when (!_stop.IsCancellationRequested)
        {
            return (read, L.T("Se canceló antes de mirar todas las páginas: hay más errores del reconocimiento en la lista."));
        }
        catch (Exception ex) when (ex is EngineErrorException or EngineFaultedException or OutOfMemoryException)
        {
            return (read, L.F($"No se pudieron mirar las páginas, y hay más errores del reconocimiento en la lista: {L.M(ex.Message)}"));
        }
        finally
        {
            _stopStep = before;
        }
    }

    /// <summary>La lista con lo que se miró en las páginas, o tal como lo leyó el OCR: nada queda oculto.</summary>
    private void CheckReading_Click(object sender, RoutedEventArgs e) => Work = After(Work, async () =>
    {
        if ((CheckReading.IsChecked == true ? _looked : _asRead) is not { } whole) return;
        await ShowAsync(whole, _stop.Token);
        ExplainOptions();
    });

    private void Pictures_Click(object sender, RoutedEventArgs e) => Work = After(Work, ComparePicturesAsync);

    private async Task ComparePicturesAsync()
    {
        if (_whole is not { Figures: null } whole || _old.Text is null || _new.Text is null) return;
        using var stop = _stopStep = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        var ct = stop.Token;
        Options.IsEnabled = false;
        Working.Visibility = Visibility.Visible;
        try
        {
            int total = whole.Old.Figures.Count + whole.New.Figures.Count, before = 0, now = 0;
            (Progress.IsIndeterminate, Progress.Maximum) = (false, total);
            void Show() => (Progress.Value, WorkText.Text) = (before + now, L.F($"Mirando las imágenes: {before + now} de {total}…"));
            Show();
            await Task.WhenAll(
                _old.LookAsync(n => { before = n; Show(); }, ct),
                _new.LookAsync(n => { now = n; Show(); }, ct));
            WorkText.Text = L.T("Buscando las diferencias…");
            Progress.IsIndeterminate = true;
            var (a, b) = (_old.Looks!, _new.Looks!);
            var result = await Task.Run(() => FigureComparison.Add(whole, a, b, ct), ct);
            // Sirven para las dos listas: la que se miró y la que solo se leyó.
            if (_asRead is { Figures: null } asRead && _looked is { } looked)
            {
                var other = ReferenceEquals(whole, asRead) ? looked : asRead;
                var both = await Task.Run(() => FigureComparison.Add(other, a, b, ct), ct);
                (_asRead, _looked) = ReferenceEquals(whole, asRead) ? (result, both) : (both, result);
            }
            await ShowAsync(result, ct);
        }
        catch (OperationCanceledException)
        {
            if (IsVisible) Notes.Text = L.T("Se canceló la comparación de imágenes. Los cambios del texto siguen en la lista.") + " " + ComparisonWords.Notes(_result!);
        }
        catch (Exception ex) when (ex is IOException or EngineErrorException or EngineFaultedException or ObjectDisposedException or InvalidOperationException)
        {
            if (IsVisible) Notes.Text = L.F($"No se pudieron comparar las imágenes: {L.M(ex.Message)}") + " " + ComparisonWords.Notes(_result!);
        }
        finally
        {
            _stopStep = null;
            Working.Visibility = Visibility.Collapsed;
            Options.IsEnabled = true;
            ExplainOptions();
        }
    }

    // ---------------------------------------------------------------- Informe

    private void Report_Click(object sender, RoutedEventArgs e) => Work = After(Work, SaveReportAsync);

    private async Task SaveReportAsync()
    {
        // Lleva partes del texto de los dos: se mira aquí y no solo en el botón.
        if (_result is not { } result || _old.Document is not { CanCopy: true } || _new.Document is not { CanCopy: true }) return;
        string name = L.F($"Cambios en {Path.GetFileNameWithoutExtension(_new.Path)}") + ".xlsx";
        string? target = AskFile is { } ask ? ask(name) : Ask(name);
        if (target is null) return;
        var (entries, oldName, newName) = (_entries, Path.GetFileName(_old.Path), Path.GetFileName(_new.Path));
        try
        {
            bool pdf = string.Equals(Path.GetExtension(target), ".pdf", StringComparison.OrdinalIgnoreCase);
            var paper = pdf ? MainWindow.PaperOf(new PrintDialog()) : default;
            byte[] book = await Task.Run(() => pdf ? ComparisonReport.WritePdf(result, entries, oldName, newName, paper) : ComparisonReport.Write(result, entries, oldName, newName));
            await SafeFile.WriteAsync(target, file => file.WriteAsync(book).AsTask());
            Tell(L.F($"Informe guardado: {target}"), MessageBoxImage.Information);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OutOfMemoryException or NotSupportedException)
        {
            Tell(L.F($"No se guardó el informe: {L.M(ex.Message)}"), MessageBoxImage.Warning);
        }
    }

    private void Tell(string what, MessageBoxImage image)
    {
        if (Informed is { } told) told(what);
        else if (IsVisible) MessageBox.Show(this, what, Title, MessageBoxButton.OK, image);
    }

    private string? Ask(string name)
    {
        var save = new Microsoft.Win32.SaveFileDialog
        {
            Title = L.T("Guardar informe"), Filter = L.T("Libro de Excel (*.xlsx)|*.xlsx") + "|" + L.T("Documento PDF (*.pdf)|*.pdf"), FileName = name, InitialDirectory = Path.GetDirectoryName(_new.Path),
        };
        return save.ShowDialog(this) == true ? save.FileName : null;
    }

    // ---------------------------------------------------------------- Recorrer los cambios

    internal ChangeEntry? Selected => Changes.SelectedItem as ChangeEntry;

    internal void Step(int direction)
    {
        if (_entries.Count == 0) return;
        int at = Changes.SelectedIndex;
        // Al final no da la vuelta sin avisar: se queda, y la posición lo dice.
        Changes.SelectedIndex = at < 0 ? (direction > 0 ? 0 : _entries.Count - 1) : Math.Clamp(at + direction, 0, _entries.Count - 1);
        if (Selected is { } entry) Changes.ScrollIntoView(entry);
    }

    private void UpdatePosition() => Position.Text = _entries.Count == 0 ? "" : L.F($"{Changes.SelectedIndex + 1} de {_entries.Count}");

    private void Changes_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdatePosition();
        _old.Area.RefreshMarks();
        _new.Area.RefreshMarks();
        if (Selected is not { } entry) return;
        _leader = null; // los dos van a su lugar exacto; ninguno sigue al otro
        foreach (var side in new[] { _old, _new })
        {
            if (side.Marks?.Place(entry) is not { } place || side.Area.Viewer.Scroller is not { } scroller) continue;
            side.Area.Viewer.PutAt(place.Page, place.Top, scroller.ViewportHeight / 3, settle: true);
        }
    }

    private void Previous_Click(object sender, RoutedEventArgs e) => Step(-1);

    private void Next_Click(object sender, RoutedEventArgs e) => Step(1);

    private void Cancel_Click(object sender, RoutedEventArgs e) => (_stopStep ?? _stop).Cancel();

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var keys = Keyboard.Modifiers;
        e.Handled = true;
        switch (e.Key)
        {
            case Key.F8 when keys is ModifierKeys.None or ModifierKeys.Shift: Step(keys == ModifierKeys.Shift ? -1 : 1); break;
            case Key.W when keys == ModifierKeys.Control: Close(); break;
            case Key.OemPlus or Key.Add when keys == ModifierKeys.Control: Zoom(1.25); break;
            case Key.OemMinus or Key.Subtract when keys == ModifierKeys.Control: Zoom(0.8); break;
            case Key.D2 or Key.NumPad2 when keys == ModifierKeys.Control: FitBoth(); break;
            default: e.Handled = false; break;
        }
    }

    // ---------------------------------------------------------------- Moverse y ampliar a la vez

    private void FollowTheLeader(PageArea area, ComparisonSide side, ComparisonSide other)
    {
        if (_placing || _leader != area || Together.IsChecked != true || other.Document is not { IsLoaded: true } || area.Viewer.Scroller is not { } scroller) return;
        // Se alinean por lo que está a un tercio de la altura, que es donde se lee.
        double eye = scroller.ViewportHeight / 3;
        if (area.Viewer.PointAt(eye) is not { } point) return;
        var (page, part) = Partner(side, point.Page, point.Part);
        _placing = true;
        try { other.Area.Viewer.PutAt(page, part, eye, settle: false); }
        finally { _placing = false; }
    }

    /// <summary>Qué parte del otro documento muestra lo mismo. Mientras no se sabe, la misma página.</summary>
    internal (int Page, double Part) Partner(ComparisonSide side, int page, double part)
    {
        var other = side == _old ? _new : _old;
        int last = other.Document!.PageCount - 1;
        if (_result is not { } result || side.Text!.Words.Count == 0 || other.Text!.Words.Count == 0) return (Math.Min(page, last), part);
        var (start, end) = side.Text.PageRange(page);
        if (start == end) return (Math.Min(page, last), part); // una página sin texto
        int nearest = start;
        for (int i = start + 1; i < end; i++)
        {
            if (Math.Abs(side.Text.Words[i].Y - part) < Math.Abs(side.Text.Words[nearest].Y - part)) nearest = i;
        }
        var word = side.Text.Words[nearest];
        var match = other.Text.Words[result.Partner(nearest, fromOld: side == _old)];
        // Lo que falta desde esa palabra se mide en puntos: las hojas pueden tener otro alto.
        double heightHere = side.Document!.Pages[page].HeightPt, heightThere = other.Document.Pages[match.Page].HeightPt;
        return (match.Page, match.Y + (part - word.Y) * heightHere / heightThere);
    }

    private void FitBoth()
    {
        _zooming = true;
        try
        {
            foreach (var side in new[] { _old, _new }) if (side.Document is { } doc) side.Area.Viewer.FitWidth(doc);
        }
        finally { _zooming = false; }
        if (_old.Document is { } a && _new.Document is { } b) _ratio = b.Zoom / a.Zoom;
    }

    private void Zoom(double by) => _old.Area.Viewer.SetZoom(d => d.Zoom * by);

    /// <summary>Al ampliar uno, el otro también, conservando la proporción entre los dos.</summary>
    private void ZoomTogether(ComparisonSide side, ComparisonSide other)
    {
        if (_zooming || other.Document is not { IsLoaded: true } || side.Document is not { } doc) return;
        _zooming = true;
        try { other.Area.Viewer.SetZoom(_ => side == _old ? doc.Zoom * _ratio : doc.Zoom / _ratio); }
        finally { _zooming = false; }
    }

    private void ZoomIn_Click(object sender, RoutedEventArgs e) => Zoom(1.25);

    private void ZoomOut_Click(object sender, RoutedEventArgs e) => Zoom(0.8);

    private void FitWidth_Click(object sender, RoutedEventArgs e) => FitBoth();
}
