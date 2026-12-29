using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using ThorPdf.Core.Storage;

namespace ThorPdf.App;

/// <summary>Archivos recientes de la pantalla de inicio y archivos que llegan desde otra ventana de THOR.</summary>
public partial class MainWindow
{
    private int _recentVersion;

    private void InitRecent()
    {
        Action changed = () => Dispatcher.InvokeAsync(() =>
        {
            _closedTabs.KeepOnly([.. RecentFiles.All.Select(r => r.Path)]); // quitar uno, borrar la lista o no recordar también vale para estas
            RefreshRecent();
        });
        RecentFiles.Changed += changed;
        Closed += (_, _) => RecentFiles.Changed -= changed;
        RefreshRecent();
    }

    private List<RecentEntry> _recent = [];

    private void RefreshRecent()
    {
        int version = ++_recentVersion;
        var items = _recent = [.. RecentFiles.All];
        var state = RecentFiles.State;
        bool enabled = state == RecentState.Remembering;
        RecentAskPanel.Visibility = state is RecentState.Unasked or RecentState.Damaged ? Visibility.Visible : Visibility.Collapsed;
        RecentClearButton.Visibility = RecentSearchBox.Visibility = enabled && items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        RecentEnableButton.Visibility = state is RecentState.Off or RecentState.Unavailable ? Visibility.Visible : Visibility.Collapsed;
        if (items.Count == 0) RecentSearch.Clear();
        FilterRecent();

        // Comprobar si siguen existiendo sin bloquear la ventana (una unidad USB o de red puede tardar).
        _ = Task.Run(() =>
        {
            var exists = items.Select(i => { try { return File.Exists(i.Path); } catch (Exception) { return false; } }).ToList();
            Dispatcher.InvokeAsync(() =>
            {
                if (version != _recentVersion) return;
                for (int i = 0; i < items.Count; i++) items[i].Exists = exists[i];
            });
        });
    }

    /// <summary>Muestra los últimos, o los que coinciden con lo buscado entre todos los recordados. Lo que se escribe no se guarda.</summary>
    private void FilterRecent()
    {
        string query = RecentSearch.Text.Trim();
        var items = query.Length == 0 ? [.. _recent.Take(RecentFiles.Shown)] : _recent.Where(i => i.Matches(query)).ToList();
        RecentList.ItemsSource = items;
        RecentList.Visibility = items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        RecentEmptyText.Visibility = items.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
        RecentEmptyText.Text = query.Length > 0 ? L.F($"Ningún archivo reciente coincide con «{query}».")
            : RecentFiles.State switch
            {
                RecentState.Remembering => L.T("Los PDF que abra aparecerán aquí."),
                RecentState.Unasked => L.T("¿Quiere que THOR recuerde los PDF que abre? La lista queda solo en este equipo. Mientras no conteste, no se anota ninguno."),
                RecentState.Damaged => L.T("No se pudo leer su lista de archivos recientes. Por privacidad, THOR no está anotando los PDF que abre. ¿Quiere que vuelva a recordarlos?"),
                RecentState.Unavailable => L.T("No se pudo abrir su lista de archivos recientes: puede que otro programa la esté usando. Hasta que cierre THOR no se anotará ningún PDF, y la lista queda como estaba."),
                _ => L.T("THOR no está recordando los archivos que abre. Puede activarlo cuando quiera."),
            };
        RecentSearchHint.Visibility = RecentSearch.Text.Length > 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void RecentSearch_TextChanged(object sender, TextChangedEventArgs e) => FilterRecent();

    private void RecentSearch_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || RecentSearch.Text.Length == 0) return;
        RecentSearch.Clear();
        e.Handled = true;
    }

    /// <summary>En pantallas grandes la página de inicio se ensancha y los recientes van en dos columnas.</summary>
    private void EmptyState_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        double width = Math.Clamp(EmptyState.ActualWidth - 160, 880, 1440);
        HomePanel.MaxWidth = width;
        RecentList.Tag = width >= 1080 && EmptyState.ActualWidth >= 1200 ? 2 : 1;
    }

    private static RecentEntry? EntryOf(object sender) => (sender as FrameworkElement)?.DataContext as RecentEntry;

    private async void RecentOpen_Click(object sender, RoutedEventArgs e)
    {
        if (EntryOf(sender) is not { } entry) return;
        if (!File.Exists(entry.Path))
        {
            entry.Exists = false;
            StatusText.Text = L.F($"«{entry.Name}» ya no está en esa ubicación. Puede quitarlo de la lista.");
            return;
        }
        await OpenFileAsync(entry.Path);
    }

    private void RecentReveal_Click(object sender, RoutedEventArgs e)
    {
        if (EntryOf(sender) is not { } entry) return;
        if (!File.Exists(entry.Path))
        {
            entry.Exists = false;
            StatusText.Text = L.F($"«{entry.Name}» ya no está en esa ubicación.");
            return;
        }
        RevealInExplorer(entry.Path);
    }

    /// <summary>El Explorador se abre con el archivo seleccionado; la ruta va como argumento separado, sin shell.</summary>
    private void RevealInExplorer(string path)
    {
        var start = new ProcessStartInfo("explorer.exe") { UseShellExecute = false };
        start.ArgumentList.Add("/select," + path);
        try { Process.Start(start)?.Dispose(); }
        catch (System.ComponentModel.Win32Exception ex) { StatusText.Text = L.T("No se pudo abrir la carpeta: ") + ex.Message; }
    }

    private void RecentRemove_Click(object sender, RoutedEventArgs e)
    {
        if (EntryOf(sender) is not { } entry) return;
        RecentFiles.Remove(entry.Path);
        StatusText.Text = L.F($"«{entry.Name}» se quitó de los recientes.");
    }

    private void RecentClear_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, L.T("¿Borrar la lista de archivos recientes de este equipo?\n\nLos archivos no se borran; solo la lista."),
                L.T("Archivos recientes"), MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
        {
            return;
        }
        if (!RecentFiles.Clear()) TellRecentNotSaved(this, L.T("No se pudo borrar la lista del disco. Inténtelo otra vez en un momento."));
        else StatusText.Text = L.T("Lista de archivos recientes borrada.");
    }

    private void RecentDisable_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, L.T("THOR dejará de recordar los PDF que abra y borrará la lista actual.\n\nPuede volver a activarlo desde la pantalla de inicio."),
                L.T("Archivos recientes"), MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) != MessageBoxResult.OK)
        {
            return;
        }
        StopRemembering();
    }

    private void StopRemembering()
    {
        if (ChooseRecent(this, false)) StatusText.Text = L.T("THOR ya no recuerda los archivos que abre.");
    }

    private void RecentEnable_Click(object sender, RoutedEventArgs e)
    {
        if (ChooseRecent(this, true)) StatusText.Text = L.T("Archivos recientes activados: solo se guardan en este equipo.");
    }

    private void RecentYes_Click(object sender, RoutedEventArgs e) => RecentEnable_Click(sender, e);

    private void RecentNo_Click(object sender, RoutedEventArgs e) => StopRemembering();

    /// <summary>Guarda la elección y avisa si no quedó escrita: callarlo haría creer que THOR la respetará al abrirse otra vez.</summary>
    internal static bool ChooseRecent(Window owner, bool remember)
    {
        if (RecentFiles.SetEnabled(remember)) return true;
        TellRecentNotSaved(owner, remember
            ? L.T("No se pudo guardar su elección, así que THOR sigue sin anotar los PDF que abre.\n\nRevise que el disco tenga espacio e inténtelo otra vez.")
            : L.T("THOR no anotará ningún PDF hasta que lo cierre, pero su elección no se pudo guardar en el disco.\n\nRevise que tenga espacio y elija «No recordar» otra vez."));
        return false;
    }

    /// <summary>Las pruebas lo cambian para no esperar a que alguien cierre el aviso.</summary>
    internal static Action<Window, string> TellRecentNotSaved { get; set; } = (owner, message) =>
        MessageBox.Show(owner, message, L.T("Archivos recientes"), MessageBoxButton.OK, MessageBoxImage.Warning);

    /// <summary>
    /// Pantalla de inicio (recientes, abrir, accesos): sin documentos, o al pulsar «+» (Ctrl+T) aunque haya pestañas
    /// abiertas, como la pestaña nueva de un navegador. Elegir una pestaña vuelve a su documento.
    /// </summary>
    private void UpdateHomeVisibility()
    {
        bool home = _documents.Count == 0 || Tabs.SelectedItem is null;
        Tabs.Visibility = home ? Visibility.Collapsed : Visibility.Visible;
        EmptyState.Visibility = home ? Visibility.Visible : Visibility.Collapsed;
    }

    private void NewTab_Click(object sender, RoutedEventArgs e) => ShowHome();

    private void ShowHome()
    {
        if (ParagraphPending)
        {
            LeaveParagraphFor(null);
            return;
        }
        if (InFormReview) ExitFormReview();
        if (InTextEdit) EndTextEdit(askToApply: false);
        if (InImageEdit) EndImageEdit();
        Tabs.SelectedItem = null;
        UpdateHomeVisibility();
        UpdateToolbar();
        RecentSearch.Clear();
        RefreshRecent();
        UpdateContextStatus();
    }

    /// <summary>PDF abiertos con doble clic mientras THOR ya estaba abierto: pestañas nuevas en esta ventana.</summary>
    internal async void OpenFromOtherInstance(IReadOnlyList<string> paths)
    {
        BringToFront();
        foreach (string path in paths) await OpenFileAsync(path);
    }

    private void BringToFront()
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Show();
        Activate();
        var handle = new WindowInteropHelper(this).Handle;
        if (handle != IntPtr.Zero) SetForegroundWindow(handle);
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hWnd);
}
