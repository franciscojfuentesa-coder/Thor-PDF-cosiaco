using System.Text.RegularExpressions;

namespace ThorPdf.Core.Storage;

/// <summary>
/// Copias que THOR deja un momento en la carpeta temporal de Windows para que las lea otro programa, como Word. Llevan el contenido del documento sin cifrar: si THOR se cierra de golpe
/// antes de borrarlas, se borran la próxima vez que se abre. Mientras se usan quedan tomadas, así que ninguna otra limpieza las toca.
/// </summary>
public static partial class TempFiles
{
    private const string LockName = "en-uso";

    /// <summary>Una carpeta sin su marca es de una versión anterior: solo se borra si es vieja.</summary>
    private static readonly TimeSpan Old = TimeSpan.FromDays(1);

    /// <summary>Lo que se está usando. Al soltarlo se borra.</summary>
    public sealed class Holder : IDisposable
    {
        private FileStream _held;
        private readonly bool _folder;

        internal Holder(string path, bool folder)
        {
            (Path, _folder) = (path, folder);
            if (folder) Directory.CreateDirectory(path);
            // Los demás pueden leerlo y escribirlo, pero no borrarlo.
            _held = new FileStream(folder ? System.IO.Path.Combine(path, LockName) : path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.ReadWrite);
        }

        public string Path { get; }

        public async Task WriteAsync(byte[] data)
        {
            await _held.WriteAsync(data);
            // Queda tomado solo para leer: Word no abre un archivo que otro programa podría estar escribiendo.
            await _held.DisposeAsync();
            _held = new FileStream(Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        }

        public void Dispose()
        {
            _held.Dispose();
            try
            {
                if (_folder) Directory.Delete(Path, recursive: true);
                else File.Delete(Path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Otro programa todavía lo tiene abierto: se borra la próxima vez que se abra THOR.
            }
        }
    }

    public static Holder Pdf(string? folder = null) => new(System.IO.Path.Combine(folder ?? System.IO.Path.GetTempPath(), $"thorpdf-{Guid.NewGuid():N}.pdf"), false);

    public static Holder TestPdf(string? folder = null) => new(System.IO.Path.Combine(folder ?? System.IO.Path.GetTempPath(), $"THOR-prueba-2000-paginas-{Guid.NewGuid():N}.pdf"), false);

    public static Holder WorkFolder(string? folder = null) => new(System.IO.Path.Combine(folder ?? System.IO.Path.GetTempPath(), $"thorpdf-lo-{Guid.NewGuid():N}"), true);

    [GeneratedRegex(@"\A(thorpdf|THOR-prueba-2000-paginas)-[0-9a-f]{32}\.pdf\z", RegexOptions.CultureInvariant)]
    private static partial Regex FileName();

    [GeneratedRegex(@"\Athorpdf-lo-[0-9a-f]{32}\z", RegexOptions.CultureInvariant)]
    private static partial Regex FolderName();

    /// <summary>Borra lo que quedó de un cierre inesperado: solo lo que tiene el nombre exacto que pone THOR y nadie está usando. Nunca lanza.</summary>
    /// <returns>Cuántos se borraron.</returns>
    public static int CleanUp(string? folder = null, DateTime? now = null)
    {
        folder ??= System.IO.Path.GetTempPath();
        int removed = 0;
        foreach (var found in Look(() => new DirectoryInfo(folder).EnumerateFileSystemInfos("thor*", new EnumerationOptions { MatchCasing = MatchCasing.CaseInsensitive, AttributesToSkip = 0 })))
        {
            try
            {
                // Un enlace puede llevar a otra parte: no se sigue ni se toca.
                if ((found.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                if (found is FileInfo && FileName().IsMatch(found.Name))
                {
                    if (!Free(found.FullName)) continue;
                    File.Delete(found.FullName);
                    removed++;
                }
                else if (found is DirectoryInfo && FolderName().IsMatch(found.Name))
                {
                    string mark = System.IO.Path.Combine(found.FullName, LockName);
                    if (File.Exists(mark) ? !Free(mark) : (now ?? DateTime.UtcNow) - found.LastWriteTimeUtc < Old) continue;
                    Directory.Delete(found.FullName, recursive: true); // los enlaces de adentro se quitan sin seguirlos
                    removed++;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                // En uso o sin permiso: queda para la próxima vez.
            }
        }
        return removed;
    }

    private static List<FileSystemInfo> Look(Func<IEnumerable<FileSystemInfo>> find)
    {
        try
        {
            return [.. find().Take(10_000)];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return [];
        }
    }

    private static bool Free(string path)
    {
        try
        {
            using var alone = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
