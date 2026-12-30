using System.IO;
using System.Security.Cryptography;
using ThorPdf.App.Engine;
using ThorPdf.App.Signatures;
using ThorPdf.Core.Ipc;
using ThorPdf.Core.Storage;

namespace ThorPdf.App.Drafts;

/// <summary>Un borrador que quedó de antes, para ofrecerlo.</summary>
/// <param name="Exists">El documento sigue en su lugar. Si es el mismo se mira al recuperarlo: exige leerlo entero.</param>
internal sealed record SavedDraft(string File, DraftInfo Info, DateTime Written, bool Exists);

/// <summary>
/// Los borradores: los cambios sin guardar, cifrados en %LOCALAPPDATA%\ThorPdf\Borradores, por si THOR o el equipo se cierran de golpe. Apagados hasta que se piden. Con «No recordar» tampoco hay: dicen
/// qué documentos se abrieron. El PDF original no se toca nunca.
/// </summary>
internal static class DraftStore
{
    public static DraftFolder Folder { get; set; } = new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ThorPdf", "Borradores"));

    public static IDraftKey Key { get; set; } = new WindowsKey();

    /// <summary>Se escriben: se pidieron, y THOR puede anotar qué documentos se abren.</summary>
    public static bool Enabled => Preferences.DraftDays is > 0 && RecentFiles.Enabled;

    /// <summary>
    /// La persona dijo que no: no puede quedar ninguno. Distinto de no saberlo, por ejemplo porque sus preferencias no se pudieron leer: ahí no se escriben más, pero borrar los que hay le quitaría su
    /// trabajo por un error de THOR. Vencen igual.
    /// </summary>
    public static bool Refused => Preferences.DraftDays == 0 || RecentFiles.State == RecentState.Off;

    private static int Days => Preferences.DraftDays is > 0 and var days ? days : DraftFolder.Terms[^1];

    /// <summary>Windows se está cerrando: lo que haya queda para la próxima vez.</summary>
    public static bool WindowsIsEnding { get; set; }

    /// <summary>Los pedidos que cambian un documento, los únicos que se repiten. Lo demás que diga un borrador no se le pide al motor.</summary>
    internal static readonly HashSet<MessageType> Changes =
    [
        MessageType.AddMarkup, MessageType.AddNote, MessageType.AddInk, MessageType.AddShape, MessageType.AddSignature, MessageType.AddFreeText, MessageType.EditFreeText, MessageType.AddStamp,
        MessageType.MoveAnnotation, MessageType.EditAnnotation, MessageType.AddReply, MessageType.RecolorAnnotation, MessageType.SetStates, MessageType.DeleteAnnotation, MessageType.SetFormField,
        MessageType.RotatePage, MessageType.ReplaceTextBlock, MessageType.MoveTextBlock, MessageType.AddText, MessageType.AddImage, MessageType.AdjustImage, MessageType.PasteImage, MessageType.MoveImage,
        MessageType.DeleteImage, MessageType.ReplaceImage, MessageType.UndoTextEdit, MessageType.UndoAnnotation, MessageType.PurgeAnnotations,
    ];

    /// <summary>Borra lo que ya no corresponde y dice qué se puede recuperar. Lee el disco: fuera del hilo de la ventana.</summary>
    /// <param name="unreadable">Los que están dañados, o son de otra versión u otra cuenta. No se usan; vencen como los demás.</param>
    public static List<SavedDraft> CleanUp(out int unreadable)
    {
        unreadable = 0;
        if (Refused)
        {
            _ = Folder.RemoveAll();
            return [];
        }
        _ = Folder.RemoveExpired(Days, DateTime.UtcNow);
        var found = new List<SavedDraft>();
        foreach (string file in Folder.Files())
        {
            try
            {
                if (DraftFolder.InUse(file)) continue;
                var written = File.GetLastWriteTimeUtc(file);
                var info = DraftFile.ReadInfo(file, Key);
                found.Add(new SavedDraft(file, info, written, File.Exists(info.Path)));
            }
            catch (DraftRejectedException)
            {
                unreadable++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Lo tiene otro programa en este momento: la próxima vez.
            }
        }
        return [.. found.OrderByDescending(d => d.Written)];
    }

    public static byte[] Encode(byte[] content) => [0, .. content];

    public static byte[] Encode(FileDelta delta)
    {
        using var memory = new MemoryStream();
        using (var writer = new BinaryWriter(memory))
        {
            writer.Write((byte)1);
            delta.Write(writer);
        }
        return memory.ToArray();
    }

    /// <summary>El documento sobre el que iban los cambios.</summary>
    /// <param name="source">El archivo del que partió.</param>
    public static async Task<byte[]> DecodeAsync(byte[] data, Microsoft.Win32.SafeHandles.SafeFileHandle source, CancellationToken ct)
    {
        if (data.Length < 2 || data[0] > 1) throw new InvalidDataException();
        if (data[0] == 0) return data[1..];
        try
        {
            using var reader = new BinaryReader(new MemoryStream(data, 1, data.Length - 1));
            return await FileDelta.Read(reader).RestoreAsync(source, ct);
        }
        catch (EndOfStreamException ex)
        {
            throw new InvalidDataException(ex.Message, ex);
        }
    }

    /// <summary>La huella del archivo, por partes.</summary>
    /// <returns>Null si se dejó a medias.</returns>
    public static byte[]? Hash(Microsoft.Win32.SafeHandles.SafeFileHandle file, long length, Func<bool> stop)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] part = new byte[1 << 20];
        for (long at = 0; at < length;)
        {
            if (stop()) return null;
            int read = RandomAccess.Read(file, part, at);
            if (read == 0) throw new EndOfStreamException();
            hash.AppendData(part, 0, read);
            at += read;
        }
        return hash.GetHashAndReset();
    }

    private sealed class WindowsKey : IDraftKey
    {
        private static readonly byte[] Entropy = "THOR PDF · borradores · v1"u8.ToArray();

        public byte[] Protect(byte[] key) => Run(() => Dpapi.Protect(key, Entropy));

        public byte[] Unprotect(byte[] data) => Run(() => Dpapi.Unprotect(data, Entropy));

        private static byte[] Run(Func<byte[]> work)
        {
            try { return work(); }
            catch (CryptographicFailure ex) { throw new CryptographicException(ex.Message, ex); }
        }
    }
}
