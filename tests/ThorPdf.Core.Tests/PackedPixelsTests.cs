using ThorPdf.Core.Imaging;
using Xunit;

namespace ThorPdf.Core.Tests;

public class PackedPixelsTests
{
    /// <summary>Papel blanco con renglones de letra y un degradado, como una página.</summary>
    private static byte[] Sheet(int width, int height)
    {
        var pixels = new byte[width * height * 4];
        var rng = new Random(5);
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                byte value = y > height * 2 / 3 ? (byte)(x + y) : y % 14 < 8 && rng.Next(5) == 0 ? (byte)rng.Next(256) : (byte)255;
                pixels.AsSpan((y * width + x) * 4, 3).Fill(value);
                pixels[(y * width + x) * 4 + 3] = 255;
            }
        }
        return pixels;
    }

    [Theory]
    [InlineData(794, 1123)]
    [InlineData(7, 300)] // renglón más corto que un vector
    [InlineData(1201, 3)]
    [InlineData(33, 1)]
    public void APage_ComesBackIdentical_AndTakesLess(int width, int height)
    {
        byte[] original = Sheet(width, height), work = [.. original];
        var packed = PackedPixels.Pack(work, width, height);
        Assert.NotNull(packed);
        Assert.Equal((width, height, original.Length), (packed.Width, packed.Height, packed.PixelBytes));
        Assert.True(packed.Bytes <= original.Length * 0.7, $"{packed.Bytes} de {original.Length}");
        var back = new byte[original.Length + 10]; // uno más grande, como los que se reutilizan
        for (int twice = 0; twice < 2; twice++)
        {
            Array.Fill(back, (byte)77);
            packed.Unpack(back);
            Assert.True(back.AsSpan(0, original.Length).SequenceEqual(original));
            Assert.All(back[original.Length..], b => Assert.Equal(77, b));
        }
    }

    [Fact]
    public void WhatDoesNotShrink_IsNotPacked()
    {
        var noise = new byte[200 * 200 * 4];
        new Random(3).NextBytes(noise);
        Assert.Null(PackedPixels.Pack(noise, 200, 200));
    }

    [Fact]
    public void WrongSizes_AreRejected()
    {
        Assert.Throws<ArgumentException>(() => PackedPixels.Pack(new byte[100], 10, 10));
        Assert.Throws<ArgumentException>(() => PackedPixels.Pack([], 0, 10));
        Assert.Throws<ArgumentException>(() => PackedPixels.Pack(Sheet(20, 20), 20, 20)!.Unpack(new byte[20 * 20 * 4 - 1]));
    }
}
