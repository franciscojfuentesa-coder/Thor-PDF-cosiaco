using ThorPdf.Core.Conversion;
using ThorPdf.Core.Ipc;
using ThorPdf.Worker;
using Xunit;
namespace ThorPdf.Engine.Tests;
public class ZTemporalConv
{
    private sealed class Source(PdfEngine engine, int count) : IPageSource
    {
        public int PageCount => count;
        public Task<PageContent> ReadAsync(int page, CancellationToken ct) => Task.FromResult(engine.GetPageContent(new ExtractTextRequest(page)));
        public Task<PartImage> DrawAsync(RenderPartRequest r, CancellationToken ct) => Task.FromResult(new PartImage(engine.RenderPart(r)[MessageCodec.PageBitmapHeaderSize..], r.PixelWidth, r.PixelHeight));
        public byte[]? Jpeg(PartImage image, int quality) => null;
        public bool HasFont(string family) => true;
    }
    [Fact]
    public async Task Todos()
    {
        string root = Environment.GetEnvironmentVariable("THOR_CONV")!, to = Environment.GetEnvironmentVariable("THOR_CONV_OUT")!;
        foreach (string file in Directory.GetFiles(root, "*.pdf").Order())
        {
            using var engine = new PdfEngine();
            int pages;
            try { pages = engine.Open(new OpenDocumentRequest(File.ReadAllBytes(file), null)).PageCount; } catch { continue; }
            var source = new Source(engine, pages);
            foreach (var mode in Enum.GetValues<WordMode>())
            {
                string dir = Directory.CreateDirectory(Path.Combine(to, mode.ToString())).FullName;
                try { File.WriteAllBytes(Path.Combine(dir, Path.GetFileNameWithoutExtension(file) + ".docx"), (await WordConversion.ConvertAsync(source, mode)).Docx); }
                catch (NoTextException) { }
            }
            string p = Directory.CreateDirectory(Path.Combine(to, "pptx")).FullName;
            File.WriteAllBytes(Path.Combine(p, Path.GetFileNameWithoutExtension(file) + ".pptx"), (await SlideConversion.ConvertAsync(source)).Pptx);
        }
    }
}
