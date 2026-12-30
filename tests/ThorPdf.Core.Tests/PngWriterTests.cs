using System.Buffers.Binary;
using System.IO.Compression;
using ThorPdf.Core.Conversion;
using Xunit;

namespace ThorPdf.Core.Tests;

public class PngWriterTests
{
    /// <summary>De cualquier ancho, también más angosta que lo que se procesa de una vez: al leer el PNG, cada punto es el que era, y cada renglón usa el filtro que menos deja.</summary>
    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    public void EveryPixel_ComesBack(int channels)
    {
        var rng = new Random(9);
        var used = new HashSet<byte>();
        foreach (int width in Enumerable.Range(1, 70).Concat([257, 1001]))
        {
            int height = 6 + 300 / width; // más de 256 colores, para que no use una paleta
            var pixels = new byte[width * height * 4];
            for (int y = 0, i = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++, i += 4)
                {
                    for (int c = 0; c < 3; c++) pixels[i + c] = (byte)((y % 3) switch { 0 => rng.Next(256), 1 => x * 5 + c * 40 + rng.Next(3), _ => i >= width * 4 ? pixels[i + c - width * 4] + rng.Next(2) : 7 });
                    pixels[i + 3] = channels == 4 ? (byte)rng.Next(1, 256) : (byte)255;
                }
            }
            Assert.True(Read(PngWriter.Encode(pixels, width, height), width, height, channels, used).AsSpan().SequenceEqual(pixels), $"Cambió con {width} de ancho.");
        }
        Assert.Equal(new byte[] { 1, 2, 4 }, [.. used.Order()]);
    }

    private static byte[] Read(byte[] png, int width, int height, int channels, HashSet<byte> used)
    {
        Assert.Equal(channels == 4 ? 6 : 2, png[25]); // color con transparencia o sin ella
        int at = 8;
        while (System.Text.Encoding.ASCII.GetString(png, at + 4, 4) != "IDAT") at += 12 + BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(at));
        using var zip = new ZLibStream(new MemoryStream(png, at + 8, BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(at))), CompressionMode.Decompress);
        int stride = width * channels;
        var (row, above, pixels) = (new byte[stride], new byte[stride], new byte[width * height * 4]);
        for (int y = 0; y < height; y++)
        {
            byte filter = (byte)zip.ReadByte();
            used.Add(filter);
            zip.ReadExactly(row);
            long left = row.Sum(v => v < 128 ? v : 256 - (long)v);
            for (int i = 0; i < stride; i++)
            {
                int a = i >= channels ? row[i - channels] : 0, b = above[i], c = i >= channels ? above[i - channels] : 0, p = a + b - c;
                int paeth = Math.Abs(p - a) <= Math.Abs(p - b) && Math.Abs(p - a) <= Math.Abs(p - c) ? a : Math.Abs(p - b) <= Math.Abs(p - c) ? b : c;
                row[i] += (byte)(filter switch { 1 => a, 2 => b, 4 => paeth, _ => throw new InvalidDataException($"Filtro {filter}") });
            }
            long Sum(Func<int, int> guess) => Enumerable.Range(0, stride).Sum(i => (byte)(row[i] - guess(i)) is var v && v < 128 ? v : 256L - v);
            Assert.True(left <= Sum(i => i >= channels ? row[i - channels] : 0) && left <= Sum(i => above[i]), $"El renglón {y} no usa el mejor filtro.");
            for (int x = 0; x < width; x++)
            {
                int i = (y * width + x) * 4, s = x * channels;
                (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]) = (row[s + 2], row[s + 1], row[s], channels == 4 ? row[s + 3] : (byte)255);
            }
            (row, above) = (above, row);
        }
        return pixels;
    }
}
