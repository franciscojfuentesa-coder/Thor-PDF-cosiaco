using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using ThorPdf.Core.Conversion;
using ThorPdf.Core.Ipc;
using Xunit;

namespace ThorPdf.Core.Tests;

/// <summary>Convertir un documento largo lleno de fotos no guarda ninguna: lo que hay en la memoria al final es casi lo mismo que al principio.</summary>
[Collection("Memoria")]
public partial class LongConversionTests
{
    private static readonly ContentStyle Plain = new("Arial", false, false, 0);

    /// <summary>Páginas con un párrafo y una foto que no se comprime, distinta en cada una.</summary>
    private sealed class Photos(int count) : IPageSource
    {
        public List<long> Alive { get; } = [];
        public int PageCount => count;

        public Task<PageContent> ReadAsync(int page, CancellationToken ct) => Task.FromResult(new PageContent(150, 150, [Plain],
            [.. $"Lámina {page + 1} con foto".Split(' ').Select((t, i) => new ContentWord(t, 20 + 28 * i, 20, 44 + 28 * i, 30, 28, 8, 0))],
            [new ContentShape(ContentShapeKind.Image, 20, 45, 110, 135)], []));

        public Task<PartImage> DrawAsync(RenderPartRequest r, CancellationToken ct)
        {
            Alive.Add(GC.GetTotalMemory(forceFullCollection: Alive.Count % 20 == 19 || Alive.Count == count - 1));
            var pixels = new byte[r.PixelWidth * r.PixelHeight * 4];
            new Random(r.PageIndex).NextBytes(pixels);
            for (int i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
            return Task.FromResult(new PartImage(pixels, r.PixelWidth, r.PixelHeight));
        }

        public byte[]? Jpeg(PartImage image, int quality) => null;
        public bool HasFont(string family) => true;
    }

    /// <summary>Un archivo de destino que no guarda nada, salvo cuánto mide.</summary>
    private sealed class Nowhere : Stream
    {
        private long _length;
        public override bool CanRead => false;
        public override bool CanSeek => true;
        public override bool CanWrite => true;
        public override long Length => _length;
        public override long Position { get; set; }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => Position = origin == SeekOrigin.Begin ? offset : origin == SeekOrigin.End ? _length + offset : Position + offset;
        public override void SetLength(long value) => _length = value;
        public override void Write(byte[] buffer, int offset, int count) => _length = Math.Max(_length, Position += count);
    }

    [Theory]
    [InlineData(true, 60)]
    [InlineData(true, 200)]
    [InlineData(true, 500)]
    [InlineData(false, 60)]
    [InlineData(false, 200)]
    [InlineData(false, 500)]
    public async Task Pictures_DoNotPileUp(bool word, int pages)
    {
        var source = new Photos(pages);
        var output = new Nowhere();
        var report = word ? await WordConversion.WriteAsync(source, WordMode.Balanced, output) : await SlideConversion.WriteAsync(source, output);
        Assert.Equal((pages, 0), (report.Pictures, report.PicturesLeftOut));
        long grew = source.Alive[^1] - source.Alive[19];
        Assert.True(output.Length > 100_000L * pages, $"Las fotos no están: {output.Length} bytes.");
        // Lo que sí queda es el texto ya leído de cada página: con 480 páginas más, muy por debajo de una foto por página.
        Assert.True(grew < 10_000_000, $"De la página 20 a la {pages} quedaron {grew / 1e6:0.0} MB más, con un archivo de {output.Length / 1e6:0} MB.");
    }

    /// <summary>Lo escrito por partes es un archivo entero: cada imagen está una vez, y se usan todas.</summary>
    [Theory]
    [InlineData(WordMode.Editable)]
    [InlineData(WordMode.Balanced)]
    [InlineData(WordMode.Layout)]
    public async Task EveryPicture_IsInTheFile_AndIsUsed(WordMode mode)
    {
        using var zip = new ZipArchive(new MemoryStream((await WordConversion.ConvertAsync(new Photos(5), mode)).Docx));
        string Part(string name) => new StreamReader(zip.GetEntry(name)!.Open(), Encoding.UTF8).ReadToEnd();
        var targets = Target().Matches(Part("word/_rels/document.xml.rels")).ToDictionary(m => m.Groups[1].Value, m => "word/" + m.Groups[2].Value);
        Assert.Equal(targets.Values.Order(), zip.Entries.Select(e => e.FullName).Where(n => n.Contains("/media/", StringComparison.Ordinal)).Order());
        Assert.Equal(targets.Keys.Order(), Used().Matches(Part("word/document.xml")).Select(m => m.Groups[1].Value).Distinct().Order());
        Assert.Contains("Extension=\"png\"", Part("[Content_Types].xml"), StringComparison.Ordinal);
    }

    /// <summary>En texto corrido, un recuadro de color pasa a ser el fondo de su párrafo: su imagen no se dibuja ni va suelta en el archivo.</summary>
    [Fact]
    public async Task AShade_IsNotAPicture_InEditableText()
    {
        var source = new Shade();
        using var zip = new ZipArchive(new MemoryStream((await WordConversion.ConvertAsync(source, WordMode.Editable)).Docx));
        Assert.DoesNotContain(zip.Entries, e => e.FullName.Contains("/media/", StringComparison.Ordinal));
        Assert.Contains("w:fill=\"FFE699\"", new StreamReader(zip.GetEntry("word/document.xml")!.Open()).ReadToEnd(), StringComparison.Ordinal);
        Assert.Equal(0, source.Drawn);
    }

    private sealed class Shade : IPageSource
    {
        public int Drawn { get; private set; }
        public int PageCount => 1;

        public Task<PageContent> ReadAsync(int page, CancellationToken ct) => Task.FromResult(new PageContent(600, 800, [Plain],
            [.. "Un aviso sobre fondo amarillo".Split(' ').Select((t, i) => new ContentWord(t, 60 + 50 * i, 102, 100 + 50 * i, 112, 110, 10, 0)),
             .. "Y un párrafo corriente debajo".Split(' ').Select((t, i) => new ContentWord(t, 50 + 50 * i, 202, 90 + 50 * i, 212, 210, 10, 0))],
            [new ContentShape(ContentShapeKind.Fill, 50, 97, 350, 117, Rgb: 0xFFE699)], []));

        public Task<PartImage> DrawAsync(RenderPartRequest r, CancellationToken ct)
        {
            Drawn++;
            var pixels = new byte[r.PixelWidth * r.PixelHeight * 4];
            Array.Fill(pixels, (byte)200);
            return Task.FromResult(new PartImage(pixels, r.PixelWidth, r.PixelHeight));
        }

        public byte[]? Jpeg(PartImage image, int quality) => null;
        public bool HasFont(string family) => true;
    }

    [GeneratedRegex("Id=\"(rImage\\d+)\"[^>]*Target=\"([^\"]+)\"")]
    private static partial Regex Target();

    [GeneratedRegex("r:embed=\"(rImage\\d+)\"")]
    private static partial Regex Used();
}

/// <summary>Miden la memoria del proceso: ninguna otra prueba corre a la vez.</summary>
[CollectionDefinition("Memoria", DisableParallelization = true)]
public sealed class MemoryCollection;
