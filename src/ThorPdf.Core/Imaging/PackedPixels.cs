using System.IO.Compression;
using System.Numerics;

namespace ThorPdf.Core.Imaging;

/// <summary>
/// Una página ya dibujada, comprimida sin pérdida para guardarla en memoria: vuelve idéntica, punto por punto. Una página de texto queda en menos de la décima parte y una con fotos, en
/// menos de la mitad. Cada renglón se guarda como su diferencia con el de arriba, que en papel blanco y en degradados es casi siempre cero.
/// </summary>
public sealed class PackedPixels
{
    /// <summary>Si ni así baja de esto, no vale la pena: descomprimirla costaría casi lo mismo que dibujarla.</summary>
    private const double WorthIt = 0.7;

    private readonly byte[] _data;

    private PackedPixels(byte[] data, int width, int height) => (_data, Width, Height) = (data, width, height);

    public int Width { get; }
    public int Height { get; }

    /// <summary>Lo que ocupa comprimida.</summary>
    public long Bytes => _data.Length;

    public int PixelBytes => checked(Width * Height * 4);

    /// <summary>Comprime una imagen de 32 bits por punto. Los puntos recibidos quedan cambiados. Null: no se achica lo suficiente.</summary>
    /// <param name="work">Donde se va armando. Quien comprime muchas pasa siempre el mismo: si creciera uno nuevo cada vez, .NET se detendría más seguido a recoger memoria.</param>
    public static PackedPixels? Pack(byte[] pixels, int width, int height, MemoryStream? work = null)
    {
        ArgumentNullException.ThrowIfNull(pixels);
        int stride = checked(width * 4), length = checked(stride * height);
        if (width <= 0 || height <= 0 || pixels.Length < length) throw new ArgumentException("Las medidas no corresponden a los datos.", nameof(pixels));
        for (int y = height - 1; y > 0; y--) Subtract(pixels.AsSpan(y * stride, stride), pixels.AsSpan((y - 1) * stride, stride));
        var packed = work ?? new MemoryStream(length / 16);
        packed.SetLength(0);
        using (var deflate = new DeflateStream(packed, CompressionLevel.Fastest, leaveOpen: true)) deflate.Write(pixels, 0, length);
        return packed.Length > length * WorthIt ? null : new PackedPixels(packed.ToArray(), width, height);
    }

    /// <summary>Deja los puntos, tal como eran, en un arreglo de al menos <see cref="PixelBytes"/>.</summary>
    public void Unpack(byte[] pixels)
    {
        ArgumentNullException.ThrowIfNull(pixels);
        if (pixels.Length < PixelBytes) throw new ArgumentException("El arreglo es muy chico.", nameof(pixels));
        using (var deflate = new DeflateStream(new MemoryStream(_data, writable: false), CompressionMode.Decompress)) deflate.ReadExactly(pixels, 0, PixelBytes);
        int stride = Width * 4;
        for (int y = 1; y < Height; y++) Add(pixels.AsSpan(y * stride, stride), pixels.AsSpan((y - 1) * stride, stride));
    }

    private static void Subtract(Span<byte> row, ReadOnlySpan<byte> above)
    {
        int i = 0;
        for (; i + Vector<byte>.Count <= row.Length; i += Vector<byte>.Count) (new Vector<byte>(row[i..]) - new Vector<byte>(above[i..])).CopyTo(row[i..]);
        for (; i < row.Length; i++) row[i] -= above[i];
    }

    private static void Add(Span<byte> row, ReadOnlySpan<byte> above)
    {
        int i = 0;
        for (; i + Vector<byte>.Count <= row.Length; i += Vector<byte>.Count) (new Vector<byte>(row[i..]) + new Vector<byte>(above[i..])).CopyTo(row[i..]);
        for (; i < row.Length; i++) row[i] += above[i];
    }
}
