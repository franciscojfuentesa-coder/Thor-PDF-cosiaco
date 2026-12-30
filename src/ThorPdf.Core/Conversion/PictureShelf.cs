using System.IO.Compression;
using System.Security.Cryptography;

namespace ThorPdf.Core.Conversion;

/// <summary>Una imagen que ya está en el archivo: su número, desde 1, y su nombre.</summary>
public sealed record StoredPicture(int Number, string Name);

/// <summary>
/// Las imágenes del archivo que se está armando. Cada una se escribe apenas está lista y se suelta: lo que ocupa la conversión no crece con las fotos del documento. La que se repite, como un logo en cada página, va una vez.
/// </summary>
internal sealed class PictureShelf(ZipArchive zip, string folder)
{
    private readonly Dictionary<string, StoredPicture> _byHash = [];
    private readonly List<StoredPicture> _all = [];

    public IReadOnlyList<StoredPicture> All => _all;

    public StoredPicture Add(PictureData picture)
    {
        string hash = Convert.ToHexString(SHA256.HashData(picture.Data));
        if (_byHash.TryGetValue(hash, out var known)) return known;
        var stored = new StoredPicture(_all.Count + 1, $"image{_all.Count + 1}.{(picture.IsJpeg ? "jpeg" : "png")}");
        using (var stream = zip.CreateEntry(folder + stored.Name, CompressionLevel.NoCompression).Open()) stream.Write(picture.Data); // ya viene comprimida
        _all.Add(stored);
        return _byHash[hash] = stored;
    }
}
