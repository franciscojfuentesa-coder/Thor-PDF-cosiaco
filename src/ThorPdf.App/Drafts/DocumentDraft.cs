using System.IO;
using System.Security.Cryptography;
using ThorPdf.App.Engine;
using ThorPdf.App.ViewModels;
using ThorPdf.Core.Storage;

namespace ThorPdf.App.Drafts;

/// <summary>
/// El borrador de un documento abierto. Va detrás de los cambios: cada vez que hay algo nuevo espera un momento y agrega al final del archivo solo lo que falta, de una sola vez. Escribe en segundo plano,
/// y lo que falle aquí no detiene nada: el documento sigue como siempre y se vuelve a intentar con el cambio siguiente.
/// </summary>
internal sealed class DocumentDraft(DocumentViewModel doc)
{
    /// <summary>Cuánto se espera para juntar los cambios seguidos. Es también lo máximo que se pierde. Solo las pruebas lo cambian.</summary>
    internal static TimeSpan Delay { get; set; } = TimeSpan.FromSeconds(3);

    private readonly Lock _gate = new();
    private Timer? _timer;
    private bool _waiting;
    private volatile bool _closed;
    private DraftFile? _file;
    private string? _recovered;
    private int _start = -1, _written;
    private bool _toldMore;
    private (SourceFile Source, byte[] Hash)? _known;

    /// <summary>El archivo del que parte el documento, abierto mientras dure la pestaña.</summary>
    internal sealed record SourceFile(string Path, Microsoft.Win32.SafeHandles.SafeFileHandle Handle, long Length);

    /// <summary>Dónde está, si hay.</summary>
    internal string? FilePath { get { lock (_gate) return _file?.Path; } }

    /// <summary>Por qué no se pudo escribir la última vez. Null si está al día.</summary>
    internal string? Problem { get; private set; }

    /// <summary>No se pudo escribir el de un documento, y por qué. Se avisa una vez por cada motivo, y llega desde otro hilo.</summary>
    internal static event Action<DocumentViewModel, string>? Failed;

    /// <summary>Pudo haber cambios: se mira dentro de un momento. Desde cualquier hilo.</summary>
    public void Touch()
    {
        if (_closed || (!DraftStore.Enabled && _file is null)) return;
        lock (_gate)
        {
            if (_waiting || _closed) return;
            _waiting = true;
            _timer ??= new Timer(_ => Write());
            _timer.Change(Delay, Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>Pone el borrador al día ahora.</summary>
    /// <returns>Si quedó en el disco todo lo que falta por guardar, o si no falta nada.</returns>
    public bool Write()
    {
        try
        {
            var source = doc.DraftSource;
            byte[]? hash = null;
            // Leer un PDF de cientos de MB para reconocerlo después tarda: sin el turno tomado, para que cerrar no lo espere.
            if (Needed && source is not null && doc.Changes.Since(-1, 0) is { Incomplete: false }) hash = HashOf(source);
            lock (_gate)
            {
                _waiting = false;
                if (_closed) return false;
                if (!Needed)
                {
                    // No se sabe si se quieren (sus preferencias no se pudieron leer): lo que hay no se borra por un error de THOR.
                    if (doc.HasUnsavedChanges && !doc.IsEncrypted && !DraftStore.Refused) return false;
                    Remove();
                    Tell(null);
                    return !doc.HasUnsavedChanges;
                }
                var slice = doc.Changes.Since(_start, _written);
                if (slice.Incomplete)
                {
                    // Ya no se pueden seguir anotando. Lo escrito hasta aquí sirve, pero al recuperarlo hay que decir que faltaban más.
                    if (_file is not null && !_toldMore)
                    {
                        _file.Append(new DraftStep(DraftStep.More, default, null, default));
                        _file.Flush();
                        _toldMore = true;
                    }
                    return false;
                }
                if (slice.Count == 0 && slice.Content is null && slice.Delta is null) return false; // el cambio todavía no llega
                if (slice.Start != _start || _file is null)
                {
                    if (source is null || hash is null || source != doc.DraftSource) return false;
                    if (_file is not null) slice = doc.Changes.Since(-1, 0);
                    Begin(source, hash, slice);
                }
                else if (slice.Steps.Length > 0)
                {
                    Append(_file, slice.Steps);
                    _written = slice.Count;
                }
                DropRecovered(); // el nuevo pudo empezar antes de saber de cuál venía
                Tell(null);
                return true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or ObjectDisposedException)
        {
            lock (_gate) _waiting = false;
            if (!_closed) Tell(L.M(ex.Message));
            return false;
        }
    }

    private bool Needed => DraftStore.Enabled && doc.HasUnsavedChanges && !doc.IsEncrypted;

    /// <summary>Uno nuevo. El anterior se borra cuando este ya está entero en el disco.</summary>
    private void Begin(SourceFile source, byte[] hash, ChangeLog.Slice slice)
    {
        Directory.CreateDirectory(DraftStore.Folder.Folder);
        long about = (slice.Content?.LongLength ?? 0) + (slice.Delta?.Bytes ?? 0) + slice.Steps.Sum(s => s.Bytes);
        if (!DraftStore.Folder.HasRoom(about)) throw new IOException(L.T("Los borradores ya ocupan todo el espacio que THOR les da."));
        byte[]? start = slice.Content is { } whole ? DraftStore.Encode(whole) : slice.Delta is { } delta ? DraftStore.Encode(delta) : null;
        string path = DraftStore.Folder.NewPath();
        var file = DraftFile.Create(path, new DraftInfo(source.Path, source.Length, hash, DateTime.UtcNow), start, DraftStore.Key);
        try
        {
            Append(file, slice.Steps);
        }
        catch
        {
            file.Dispose();
            DraftFolder.Remove(path);
            throw;
        }
        Remove();
        (_file, _start, _written, _toldMore) = (file, slice.Start, slice.Count, false);
    }

    private static void Append(DraftFile file, ChangeStep[] steps)
    {
        foreach (var step in steps) file.Append(DraftStep.Of((int)step.Type, step.Encode(), step.Shared));
        file.Flush();
    }

    private byte[]? HashOf(SourceFile source)
    {
        if (_known is { } known && known.Source == source) return known.Hash;
        if (DraftStore.Hash(source.Handle, source.Length, () => _closed) is not { } hash) return null;
        _known = (source, hash);
        return hash;
    }

    /// <summary>El documento viene de un borrador: ese se borra cuando haya uno nuevo, o cuando ya no haga falta.</summary>
    public void Replaces(string recovered)
    {
        lock (_gate) _recovered = recovered;
    }

    private void Remove()
    {
        if (_file is { } old)
        {
            string path = old.Path;
            old.Dispose();
            _file = null;
            DraftFolder.Remove(path);
        }
        DropRecovered();
        (_start, _written) = (-1, 0);
    }

    private void DropRecovered()
    {
        if (_recovered is { } before && DraftFolder.Remove(before)) _recovered = null;
    }

    /// <summary>El documento se cierra, guardado o porque se eligió no guardar: no queda borrador. Si es Windows el que se cierra, queda.</summary>
    public void Close()
    {
        _closed = true;
        lock (_gate)
        {
            _timer?.Dispose();
            if (DraftStore.WindowsIsEnding) _file?.Dispose();
            else Remove();
            _file = null;
        }
    }

    private void Tell(string? problem)
    {
        if (Problem == problem) return;
        Problem = problem;
        if (problem is not null) Failed?.Invoke(doc, problem);
    }
}
