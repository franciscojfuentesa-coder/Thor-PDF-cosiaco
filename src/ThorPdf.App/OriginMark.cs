using System.IO;
using System.Text;

namespace ThorPdf.App;

/// <summary>
/// La marca con que Windows recuerda que un archivo vino de internet. La guarda aparte del contenido y se pierde al reemplazar el archivo, así que un PDF descargado y guardado con THOR
/// pasaba por propio. Quien lo abra después, y no solo THOR, tiene que saber que viene de afuera.
/// </summary>
internal static class OriginMark
{
    private const string Stream = ":Zone.Identifier";
    private const int MostBytes = 16 * 1024;

    /// <summary>Desde aquí, Windows trata al archivo con cuidado: 3 es internet y 4, un sitio restringido.</summary>
    private const int FirstOutside = 3;

    /// <summary>
    /// Pone en <paramref name="temp"/>, que va a quedar en <paramref name="target"/>, la marca que corresponde: la misma que tenía el archivo que se reemplaza o, si es nuevo, solo de
    /// qué zona vino <paramref name="origin"/>. Las direcciones no pasan a la copia: dirían de dónde se descargó.
    /// </summary>
    public static void Carry(string temp, string target, string? origin)
    {
        byte[]? mark = Read(target);
        if (mark is null && origin is not null && !File.Exists(target) && Read(origin) is { } from && ZoneOf(from) is >= FirstOutside and var zone)
        {
            mark = Encoding.ASCII.GetBytes($"[ZoneTransfer]\r\nZoneId={zone}\r\n");
        }
        if (mark is null) return;
        try
        {
            using var file = new FileStream(temp + Stream, FileMode.Create, FileAccess.Write, FileShare.None);
            file.Write(mark);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            // En una memoria con FAT32 no hay dónde ponerla: guardar el documento va primero.
        }
    }

    internal static byte[]? Read(string path)
    {
        try
        {
            using var file = new FileStream(path + Stream, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (file.Length is 0 or > MostBytes) return null;
            byte[] mark = new byte[file.Length];
            file.ReadExactly(mark);
            return mark;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            return null; // casi siempre: no tiene
        }
    }

    internal static int ZoneOf(byte[] mark)
    {
        foreach (string line in Encoding.ASCII.GetString(mark).Split('\n'))
        {
            string text = line.Trim();
            if (text.StartsWith("ZoneId=", StringComparison.OrdinalIgnoreCase) && int.TryParse(text.AsSpan(7), out int zone) && zone is >= 0 and <= 4) return zone;
        }
        return -1;
    }
}
