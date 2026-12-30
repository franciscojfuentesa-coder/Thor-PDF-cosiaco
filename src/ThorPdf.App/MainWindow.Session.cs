using System.IO;
using System.Windows.Threading;
using ThorPdf.App.ViewModels;
using ThorPdf.Core.Storage;

namespace ThorPdf.App;

/// <summary>
/// Las pestañas de la última vez, si se pidió recordarlas. Vuelven como pestañas en espera: solo la que está a la vista abre su archivo y su motor, y las demás, cuando se eligen. Se anotan las rutas y
/// nada más; uno con contraseña la pide otra vez.
/// </summary>
public partial class MainWindow
{
    internal static SessionStore Session { get; set; } = new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ThorPdf", "sesion.json"));

    /// <summary>Se pidió, y THOR puede anotar qué documentos se abren.</summary>
    internal static bool KeepsSession => Preferences.RestoreTabs && RecentFiles.Enabled;

    /// <summary>Al abrir THOR hasta que las pestañas vuelven, y en la prueba de memoria: lo que hay en pantalla no es lo que hay que recordar.</summary>
    internal bool SessionPaused { get; set; } = true;

    /// <summary>Cuánto debe durar abierto para darse por bien iniciado.</summary>
    internal static TimeSpan Settling { get; set; } = TimeSpan.FromSeconds(10);

    private DispatcherTimer? _sessionTimer, _arrived;

    private void Arrived()
    {
        if (_arrived is null) return;
        _arrived.Stop();
        _arrived = null;
        Session.End();
    }

    private void InitSession()
    {
        _sessionTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
        _sessionTimer.Tick += (_, _) => SaveSession();
        _documents.CollectionChanged += (_, _) => SessionChanged();
        Closed += (_, _) =>
        {
            _sessionTimer.Stop();
            Arrived(); // se cerró por las buenas
        };
    }

    private void SessionChanged()
    {
        if (SessionPaused || _leftOpen || !KeepsSession) return;
        _sessionTimer?.Stop(); // abrir diez a la vez es una sola escritura
        _sessionTimer?.Start();
    }

    /// <summary>Anota las pestañas de todas las ventanas.</summary>
    internal void SaveSession()
    {
        _sessionTimer?.Stop();
        if (SessionPaused || !KeepsSession || _memoryTestRunning) return;
        var files = EveryDocument.ToList();
        _ = Session.Save(new SavedSession([.. files.Select(d => d.FilePath)], Math.Max(0, Current is { } shown ? files.IndexOf(shown) : 0)));
    }

    /// <summary>La elección cambió: se empieza a anotar, o no queda nada anotado.</summary>
    internal static void ApplySessionChoice()
    {
        ComeBack.Apply();
        if (!KeepsSession)
        {
            _ = Session.Delete();
            return;
        }
        if (System.Windows.Application.Current?.MainWindow is MainWindow window) window.SaveSession();
    }

    /// <summary>Devuelve las pestañas de la última vez, en espera.</summary>
    /// <param name="show">Mostrar la que estaba a la vista. No, si se abrió THOR con un archivo: entonces se ve ese.</param>
    internal void RestoreSession(bool show)
    {
        try
        {
            if (!KeepsSession || Session.Load() is not { } session) return;
            if (!Session.Begin())
            {
                // Si lo que lo hace caer es justo ese archivo, abrirlo solo sería caer cada vez.
                show = false;
                StatusText.Text = L.T("La última vez THOR se cerró mientras abría sus pestañas. Están todas: elija cuál abrir.");
            }
            _arrived = new DispatcherTimer(DispatcherPriority.Background) { Interval = Settling };
            _arrived.Tick += (_, _) => Arrived();
            _arrived.Start();
            DocumentViewModel? active = null;
            for (int i = 0; i < session.Files.Count; i++)
            {
                if (_documents.Any(d => string.Equals(d.FilePath, session.Files[i], StringComparison.OrdinalIgnoreCase))) continue;
                var doc = new DocumentViewModel(session.Files[i], 0) { IsWaiting = true };
                doc.SetScale(DpiScale);
                _documents.Add(doc);
                if (i == session.Active) active = doc;
            }
            if (show && active is not null) GoToTab(active);
        }
        finally
        {
            SessionPaused = false;
        }
    }

    /// <summary>Se eligió una pestaña en espera: su lugar lo toma el documento. Si ya no está o no se puede leer, la pestaña lo dice, sin detener nada.</summary>
    private async Task OpenWaitingAsync(DocumentViewModel waiting)
    {
        if (!waiting.IsWaiting || waiting.IsArriving) return;
        waiting.IsArriving = true;
        waiting.Error = null;
        try
        {
            await OpenFileAsync(waiting.FilePath, tab: null, waiting);
        }
        finally
        {
            waiting.IsArriving = false;
        }
    }
}
