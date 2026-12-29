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
    private ComparisonResult? _result;
    private PageArea? _leader;
    private double _ratio = 1;
    private bool _zooming, _placing;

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
            var entries = await Task.Run(() => result.Changes.Select((c, i) => new ChangeEntry(result, c, i + 1)).ToList(), ct);
            ShowResult(result, entries);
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

    private void ShowResult(ComparisonResult result, List<ChangeEntry> entries)
    {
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
        if (entries.Count > 0) Changes.SelectedIndex = 0;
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

    private void Cancel_Click(object sender, RoutedEventArgs e) => _stop.Cancel();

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
