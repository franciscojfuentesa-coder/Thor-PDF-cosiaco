namespace ThorPdf.Core.Storage;

/// <summary>
/// La carpeta de los borradores y sus reglas: cuánto duran, cuánto ocupan y cuándo se borran. Un borrador olvidado es una filtración, así que ante la duda se borra; salvo el de un THOR que sigue
/// en marcha, que se reconoce porque lo tiene abierto.
/// </summary>
public sealed class DraftFolder(string folder)
{
    public const string Extension = ".borrador";

    /// <summary>Plazos que se pueden elegir. Nunca más de siete días.</summary>
    public static readonly int[] Terms = [1, 3, 7];

    /// <summary>Lo que ocupan todos juntos, como máximo. Al llegar no se borra ninguno que esté dentro de su plazo: se dejan de guardar, y se avisa.</summary>
    public const long MaxTotalBytes = 1L << 30;

    public string Folder => folder;

    public string NewPath() => Path.Combine(folder, Guid.NewGuid().ToString("N") + Extension);

    public IReadOnlyList<string> Files()
    {
        try { return Directory.Exists(folder) ? [.. Directory.EnumerateFiles(folder, "*" + Extension)] : []; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    public long Bytes => Files().Sum(f =>
    {
        try { return new FileInfo(f).Length; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return 0; }
    });

    public bool HasRoom(long more) => Bytes + more <= MaxTotalBytes;

    /// <summary>Borra los que ya vencieron. Cuenta desde que se escribió en ellos por última vez.</summary>
    /// <returns>Cuántos vencidos no se pudieron borrar, sin contar los que están en uso.</returns>
    public int RemoveExpired(int days, DateTime utcNow)
    {
        if (!Terms.Contains(days)) days = Terms[0];
        int left = 0;
        foreach (string file in Files())
        {
            try
            {
                var written = File.GetLastWriteTimeUtc(file);
                if (written > utcNow.AddDays(1) && !InUse(file)) File.SetLastWriteTimeUtc(file, utcNow); // el reloj estuvo adelantado: su plazo parte hoy, y no nunca
                else if (utcNow - written > TimeSpan.FromDays(days) && !InUse(file) && !Remove(file)) left++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                left++;
            }
        }
        return left;
    }

    /// <summary>Borra todos los que no estén en uso.</summary>
    /// <returns>Cuántos quedaron.</returns>
    public int RemoveAll()
    {
        int left = 0;
        foreach (string file in Files()) if (!Remove(file)) left++;
        return left;
    }

    /// <summary>Lo tiene abierto un THOR en marcha.</summary>
    public static bool InUse(string file)
    {
        try
        {
            using var open = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return false;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return false; }
        catch (IOException) { return true; }
        catch (UnauthorizedAccessException) { return false; } // de solo lectura: no está en uso
    }

    /// <summary>Primero se pisa la clave: aunque el disco conserve el resto, ya no se puede descifrar.</summary>
    public static bool Remove(string file)
    {
        try
        {
            if (!File.Exists(file)) return true;
            if ((File.GetAttributes(file) & FileAttributes.ReadOnly) != 0) File.SetAttributes(file, FileAttributes.Normal);
            using (var open = new FileStream(file, FileMode.Open, FileAccess.Write, FileShare.None))
            {
                open.Write(new byte[Math.Min(open.Length, 8192)]);
                open.Flush(flushToDisk: true);
            }
            File.Delete(file);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
