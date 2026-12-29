using System.Globalization;
using System.IO;
using ThorPdf.Core.Reading;
using ThorPdf.Core.Storage;

namespace ThorPdf.App;

/// <summary>
/// Lista de archivos abiertos recientemente. Se guarda solo en este equipo (%LOCALAPPDATA%\ThorPdf\recientes.json):
/// la ruta, la fecha de apertura y por dónde iba la lectura de cada PDF, sin miniaturas ni contenido. Se muestran <see cref="Shown"/> (Preferencias) y se
/// recuerdan <see cref="RecentStore.Capacity"/>: al quitar uno, sube el siguiente. «Quitar» lo borra del registro; «No recordar»
/// borra la lista y deja de anotar. Cuándo se anota lo decide <see cref="RecentStore"/>.
/// </summary>
internal static class RecentFiles
{
    public static int Shown => Preferences.RecentCount;

    private static readonly object Gate = new();
    private static RecentStore? _store;
    private static string _path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ThorPdf", "recientes.json");

    public static string FilePath
    {
        get => _path;
        set
        {
            lock (Gate) (_path, _store) = (value, null);
        }
    }

    public static event Action? Changed;

    /// <summary>Cambió cuántos se muestran: la pantalla de inicio se actualiza.</summary>
    public static void NotifyChanged() => Changed?.Invoke();

    public static RecentState State
    {
        get { lock (Gate) return Store.State; }
    }

    public static bool Enabled => State == RecentState.Remembering;

    /// <summary>Los más recientes primero, como máximo <see cref="Shown"/>.</summary>
    public static IReadOnlyList<RecentEntry> Items => [.. All.Take(Shown)];

    /// <summary>Todos los que se recuerdan, para buscar entre ellos (también los que no se muestran).</summary>
    public static IReadOnlyList<RecentEntry> All
    {
        get { lock (Gate) return [.. Store.Items.Select(i => new RecentEntry(i.Path, i.Opened))]; }
    }

    private static RecentStore Store => _store ??= new RecentStore(_path, Preferences.RememberChoice).Load();

    public static void Add(string path)
    {
        lock (Gate)
        {
            if (!Store.Add(path, DateTime.Now)) return;
        }
        Changed?.Invoke();
    }

    /// <summary>
    /// Por dónde iba la lectura de ese archivo. Null si no se sabe o si el archivo cambió desde entonces: en otro contenido, la misma
    /// página puede ser cualquier cosa.
    /// </summary>
    public static ReadingPlace? PlaceOf(string path, FileStamp now)
    {
        lock (Gate)
        {
            return Enabled && Store.Find(path) is { Place: { } place } item && item.Length == now.Length && item.Written == now.Written ? place : null;
        }
    }

    /// <summary>Anota por dónde iba la lectura, solo de los que siguen en la lista: quitar uno, borrarla o no recordar también borra esto.</summary>
    public static void SavePlaces(IReadOnlyList<(string Path, ReadingPlace Place, FileStamp Stamp)> places)
    {
        lock (Gate)
        {
            if (!Enabled) return;
            bool changed = false;
            foreach (var (path, place, stamp) in places)
            {
                if (Store.Find(path) is not { } item) continue;
                (item.Place, item.Length, item.Written) = (place, stamp.Length, stamp.Written);
                changed = true;
            }
            if (changed) Store.Save();
        }
    }

    public static void Remove(string path)
    {
        lock (Gate)
        {
            if (!Store.Remove(path)) return;
        }
        Changed?.Invoke();
    }

    /// <summary>False si la lista no se pudo borrar del disco.</summary>
    public static bool Clear()
    {
        bool cleared;
        lock (Gate) cleared = Store.Clear();
        Changed?.Invoke();
        return cleared;
    }

    /// <summary>Desactivar borra también lo anotado: no queda rastro de los archivos abiertos. False si la elección no se pudo guardar.</summary>
    public static bool SetEnabled(bool enabled)
    {
        bool saved;
        lock (Gate) saved = Store.SetEnabled(enabled);
        Changed?.Invoke();
        return saved;
    }

    /// <summary>Vuelve a leer el archivo (pruebas o cambios desde otra ventana).</summary>
    internal static void Reset()
    {
        lock (Gate) _store = null;
    }
}

/// <summary>Un archivo reciente tal como se muestra en la pantalla de inicio.</summary>
internal sealed class RecentEntry(string path, DateTime opened) : System.ComponentModel.INotifyPropertyChanged
{
    public string Path { get; } = path;
    public string Name => System.IO.Path.GetFileName(Path);
    public string Folder => FriendlyFolder(System.IO.Path.GetDirectoryName(Path) ?? "");

    /// <summary>Cada palabra buscada está en el nombre o en la carpeta, sin distinguir mayúsculas ni tildes.</summary>
    public bool Matches(string query)
    {
        var compare = CultureInfo.InvariantCulture.CompareInfo;
        string where = Name + "\n" + Folder + "\n" + System.IO.Path.GetDirectoryName(Path);
        return query.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .All(word => compare.IndexOf(where, word, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0);
    }

    public string When => Exists ? Dates.Recent(opened, DateTime.Now) : L.T("No disponible");

    private bool _exists = true;

    /// <summary>Se comprueba aparte (una unidad USB o de red puede tardar en responder).</summary>
    public bool Exists
    {
        get => _exists;
        set
        {
            if (_exists == value) return;
            _exists = value;
            PropertyChanged?.Invoke(this, new(nameof(Exists)));
            PropertyChanged?.Invoke(this, new(nameof(When)));
            PropertyChanged?.Invoke(this, new(nameof(Missing)));
        }
    }

    public bool Missing => !Exists;

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    /// <summary>«Documentos › Informes» en lugar de C:\Users\…\Documents\Informes.</summary>
    internal static string FriendlyFolder(string folder)
    {
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var known = new (string Path, string Name)[]
        {
            (Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), L.T("Documentos")),
            (Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), L.T("Escritorio")),
            (System.IO.Path.Combine(profile, "Downloads"), L.T("Descargas")),
            (Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), L.T("Imágenes")),
        };
        foreach (var (path, name) in known)
        {
            if (string.IsNullOrEmpty(path)) continue;
            if (string.Equals(folder, path, StringComparison.OrdinalIgnoreCase)) return name;
            string prefix = path.TrimEnd('\\') + "\\";
            if (folder.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return name + " › " + folder[prefix.Length..].Replace("\\", " › ", StringComparison.Ordinal);
            }
        }
        return folder;
    }
}
