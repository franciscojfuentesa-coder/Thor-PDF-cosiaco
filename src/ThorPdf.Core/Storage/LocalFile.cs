using System.Text.Json;

namespace ThorPdf.Core.Storage;

public enum LocalFileState
{
    /// <summary>No hay archivo.</summary>
    Missing,
    Read,

    /// <summary>Está, pero no se puede confiar en él: vacío, cortado, enorme o con basura.</summary>
    Damaged,

    /// <summary>No se pudo abrir (otro programa lo tiene tomado, o no hay permiso): su contenido puede estar perfecto.</summary>
    Unavailable,
}

/// <summary>
/// Un archivo pequeño de datos de la persona. Leerlo dice qué pasó, para no confundir «no hay» con «no se pudo leer»; y lo que no se
/// pudo leer se aparta con otro nombre en vez de escribirle encima.
/// </summary>
public static class LocalFile
{
    /// <summary>Con cambios muy seguidos, el antivirus o el indexador de Windows pueden tener tomado el archivo un instante.</summary>
    private const int Attempts = 4;

    public static LocalFileState Read(string path, long maxBytes, out byte[] content)
    {
        content = [];
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (stream.Length > maxBytes || stream.Length == 0) return LocalFileState.Damaged;
                var bytes = new byte[stream.Length];
                stream.ReadExactly(bytes);
                content = bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]) ? bytes[3..] : bytes;
                return LocalFileState.Read;
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                // Una carpeta con ese nombre no es «no hay»: ahí no se podrá escribir.
                return Directory.Exists(path) ? LocalFileState.Unavailable : LocalFileState.Missing;
            }
            catch (EndOfStreamException)
            {
                return LocalFileState.Damaged;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt == Attempts || Directory.Exists(path)) return LocalFileState.Unavailable;
                Thread.Sleep(10 * attempt);
            }
        }
    }

    /// <summary>Escribe en un temporal y reemplaza. False si no se pudo: lo que había sigue igual.</summary>
    public static bool Write(string path, byte[] content)
    {
        string temp = path + ".tmp";
        for (int attempt = 1; attempt <= Attempts; attempt++)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllBytes(temp, content);
                File.Move(temp, path, overwrite: true);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt < Attempts) Thread.Sleep(10 * attempt);
            }
        }
        Delete(temp); // puede nombrar documentos: que no quede suelto
        return false;
    }

    /// <summary>«recientes.json» → «recientes.ilegible.json». Hay uno solo: el siguiente reemplaza al anterior.</summary>
    public static string AsidePath(string path) => Path.ChangeExtension(path, ".ilegible" + Path.GetExtension(path));

    /// <summary>Aparta lo que no se pudo leer, sin cambiarlo. False si sigue en su lugar: entonces no hay que escribir ahí.</summary>
    public static bool SetAside(string path)
    {
        for (int attempt = 1; attempt <= Attempts; attempt++)
        {
            try
            {
                File.Move(path, AsidePath(path), overwrite: true);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt < Attempts) Thread.Sleep(10 * attempt);
            }
        }
        return false;
    }

    public static bool Delete(string path)
    {
        try
        {
            File.Delete(path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Las propiedades de un objeto que <paramref name="canRead"/> acepta de a una. Un dato desconocido, de otra versión o cambiado a mano, se
    /// pierde solo él y no todos los demás. Null si no es un objeto.
    /// </summary>
    public static byte[]? KeepReadable(byte[] json, Func<byte[], bool> canRead)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object) return null;
            using var kept = new MemoryStream();
            using (var writer = new Utf8JsonWriter(kept))
            {
                writer.WriteStartObject();
                foreach (var property in document.RootElement.EnumerateObject())
                {
                    if (canRead(Only(property))) property.WriteTo(writer);
                }
                writer.WriteEndObject();
            }
            return kept.ToArray();
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException)
        {
            return null;
        }
    }

    private static byte[] Only(JsonProperty property)
    {
        using var one = new MemoryStream();
        using (var writer = new Utf8JsonWriter(one))
        {
            writer.WriteStartObject();
            property.WriteTo(writer);
            writer.WriteEndObject();
        }
        return one.ToArray();
    }
}
