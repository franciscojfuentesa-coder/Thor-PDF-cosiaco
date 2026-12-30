using System.Diagnostics;
using ThorPdf.Core.Comparison;
using ThorPdf.Core.Ipc;
using Xunit;
using Xunit.Abstractions;

namespace ThorPdf.Core.Tests;

/// <summary>Mover juntos dos documentos: a cada lugar de uno le corresponde el que muestra lo mismo en el otro, aunque sean largos, tengan hojas de más o se hayan leído con un OCR.</summary>
public sealed class PlaceMapTests(ITestOutputHelper output)
{
    private const int Long = 223;

    private static string[] Lines(int page, int count = 24) => [.. Enumerable.Range(1, count).Select(i => $"clausula{page * 100 + i} del documento ficticio sigue igual en la frase{page * 613 + i * 7}")];

    private static ComparedText Text(IEnumerable<IEnumerable<string>> pages) => ComparisonTests.Text(pages);

    private static float[] Heights(ComparedText text, float height = 842) => [.. Enumerable.Repeat(height, text.PageCount)];

    private static PlaceMap Map(ComparedText old, ComparedText @new, out ComparisonResult result)
    {
        result = DocumentComparison.Compare(old, @new);
        return new PlaceMap(result, Heights(old), Heights(@new));
    }

    [Fact]
    public void ACopy_StaysOnTheSamePage_InBothModes()
    {
        // Con hojas vacías, un índice y otras con muy poco texto, como cualquier documento largo.
        string[] Page(int p) => (p % 9) switch { 0 => [], 4 => [$"Ilustración {p}"], 7 => [.. Enumerable.Range(1, 20).Select(i => $"Capítulo {i} ................ {p + i}")], _ => Lines(p) };
        var pages = Enumerable.Range(1, Long).Select(Page).ToList();
        var map = Map(Text(pages), Text(pages), out _);
        Assert.Equal(TogetherMode.ByPage, map.Suggested);
        foreach (var mode in Enum.GetValues<TogetherMode>()) AllInPlace(map, mode, Long, 0.02);
    }

    private static void AllInPlace(PlaceMap map, TogetherMode mode, int pages, double tolerance)
    {
        foreach (bool fromOld in new[] { true, false })
        {
            for (int p = 0; p < pages; p++)
            {
                foreach (double part in new[] { 0, 0.1, 0.33, 0.5, 0.77, 0.95, 1 })
                {
                    var (page, there) = map.Find(p, part, fromOld, mode);
                    Assert.True(page == p && Math.Abs(there - part) <= tolerance, $"{mode}, desde el {(fromOld ? "anterior" : "nuevo")}: la página {p + 1} ({part:0.00}) llevó a la {page + 1} ({there:0.00}).");
                }
            }
        }
    }

    /// <summary>
    /// La falla que llevaba la página 100 a la 79: al mirar una hoja escaneada su texto se rehace con otra cantidad de palabras, y los números de unas se usaban en las otras. El mapa se arma solo con el
    /// resultado, así que no puede mezclarlas; y sus cambios, con todas las opciones, llevan al mismo lugar.
    /// </summary>
    [Fact]
    public void ReadingNoise_DoesNotMoveIt_WithAnyFilter()
    {
        var random = new Random(5);
        // El OCR suma basura en cada hoja y lee mal una palabra de cada veinte.
        IEnumerable<string> Read(int p) => Lines(p).Select(l => string.Join(' ', l.Split(' ').Select(w => random.Next(20) == 0 ? w + "ı" : w)) + (random.Next(3) == 0 ? " ;. ~~" : ""));
        var (old, @new) = (ComparisonTests.Text(Enumerable.Range(1, Long).Select(p => Lines(p)), 100), ComparisonTests.Text(Enumerable.Range(1, Long).Select(Read), 100));
        Assert.True(@new.Words.Count > old.Words.Count + 1000);
        Map(old, @new, out var result);
        foreach (var shown in new[] { result, result.WithoutRunning(), result.WithoutDoubtful(), result.WithoutRunning().WithoutDoubtful() })
        {
            var map = new PlaceMap(shown, Heights(old), Heights(@new));
            Assert.Equal(TogetherMode.ByPage, map.Suggested);
            AllInPlace(map, TogetherMode.ByPage, Long, 0);
            AllInPlace(map, TogetherMode.ByContent, Long, 0.02);
        }
    }

    [Fact]
    public void AddedAndRemovedPages_AreSkipped()
    {
        List<string[]> before = [.. Enumerable.Range(1, 60).Select(p => Lines(p))], after = [.. before];
        after.InsertRange(20, [Lines(901), Lines(902), Lines(903)]); // tres hojas nuevas después de la 20
        after.RemoveRange(43, 2); // y sin la 41 ni la 42
        var map = Map(Text(before), Text(after), out var result);
        Assert.Equal(3, result.Count(ChangeKind.PageAdded));
        Assert.Equal(2, result.Count(ChangeKind.PageRemoved));
        Assert.Equal(TogetherMode.ByContent, map.Suggested);
        for (int p = 0; p < 60; p++)
        {
            var (page, part) = map.Find(p, 0.4, true, TogetherMode.ByContent);
            if (p is 40 or 41)
            {
                Assert.InRange(page + part, 42.9, 43.1); // donde estaban
                continue;
            }
            int expected = p < 20 ? p : p < 40 ? p + 3 : p + 1;
            Assert.Equal(expected, page);
            Assert.InRange(part, 0.38, 0.42);
            var (back, there) = map.Find(page, part, false, TogetherMode.ByContent);
            Assert.Equal(p, back);
            Assert.InRange(there, 0.38, 0.42);
        }
        for (int p = 20; p < 23; p++) Assert.InRange(Sum(map.Find(p, 0.5, false, TogetherMode.ByContent)), 19.95, 20.05);
        Assert.Equal((57, 0.4), map.Find(57, 0.4, true, TogetherMode.ByPage)); // por página, la del mismo número
        Assert.Equal((59, 1), map.Find(60, 0.4, false, TogetherMode.ByPage)); // el anterior no tiene la 61: su final
    }

    private static double Sum((int Page, double Part) place) => place.Page + place.Part;

    /// <summary>Un párrafo nuevo al comienzo corre todo lo que sigue, de hoja en hoja: el mismo renglón queda a la misma altura, y bajar nunca hace subir al otro.</summary>
    [Fact]
    public void TextThatFlows_IsFollowedLineByLine()
    {
        var lines = Enumerable.Range(1, 1500).Select(i => $"frase{i} del texto corrido numero{i * 31} que sigue").ToList();
        List<string> longer = [.. Enumerable.Range(1, 13).Select(i => $"nueva{i} al comienzo agregada{i * 77}"), .. lines];
        var (old, @new) = (Text(lines.Chunk(28)), Text(longer.Chunk(28)));
        var map = Map(old, @new, out var result);
        Assert.Equal(TogetherMode.ByContent, map.Suggested);
        var where = @new.Words.Where(w => w.Text.StartsWith("frase", StringComparison.Ordinal)).ToDictionary(w => w.Text);
        foreach (var word in old.Words.Where(w => w.Text.StartsWith("frase", StringComparison.Ordinal)))
        {
            var (page, part) = map.Find(word.Page, word.Y + word.H / 2, true, TogetherMode.ByContent);
            Assert.Equal(where[word.Text].Page, page);
            Assert.Equal(where[word.Text].Y + where[word.Text].H / 2, part, 2);
        }
        foreach (bool fromOld in new[] { true, false })
        {
            double before = -1;
            int pages = fromOld ? old.PageCount : @new.PageCount;
            for (double at = 0; at < pages; at += 0.01)
            {
                double to = Sum(map.Find((int)at, at - (int)at, fromOld, TogetherMode.ByContent));
                Assert.True(to >= before - 1e-6, $"En {at:0.00} retrocedió de {before:0.000} a {to:0.000}.");
                before = to;
            }
        }
        Assert.NotEmpty(result.Changes);
    }

    [Fact]
    public void AMovedPage_IsFollowed()
    {
        List<string[]> before = [.. Enumerable.Range(1, 12).Select(p => Lines(p))], after = [.. before];
        after.RemoveAt(2);
        after.Insert(8, before[2]);
        var map = Map(Text(before), Text(after), out var result);
        Assert.Equal(1, result.Count(ChangeKind.PageMoved));
        Assert.Equal(8, map.Find(2, 0.5, true, TogetherMode.ByContent).Page);
        Assert.Equal(2, map.Find(8, 0.5, false, TogetherMode.ByContent).Page);
        Assert.Equal(4, map.Find(5, 0.5, true, TogetherMode.ByContent).Page);
        Assert.Equal(11, map.Find(11, 0.5, true, TogetherMode.ByContent).Page);
    }

    /// <summary>Nada en común, sin texto o vacíos: por página, y siempre una que existe.</summary>
    [Fact]
    public void WithNothingInCommon_ItIsByPage_AndNeverOutOfRange()
    {
        var empty = Text(Enumerable.Repeat(Array.Empty<string>(), 4));
        var words = Text(Enumerable.Range(1, 7).Select(p => Lines(p)));
        var other = Text(Enumerable.Range(500, 3).Select(p => (string[])[.. Enumerable.Range(1, 24).Select(i => $"otra{p * i} cosa{i * 3 + p} distinta{p + i * 91} aqui{p * 17 + i}")]));
        foreach (var (a, b) in new[] { (empty, words), (words, empty), (words, other), (empty, empty), (new ComparedText().Finish(), words), (words, new ComparedText().Finish()) })
        {
            var map = Map(a, b, out _);
            Assert.Equal(TogetherMode.ByPage, map.Suggested);
            foreach (var mode in Enum.GetValues<TogetherMode>())
            {
                foreach (bool fromOld in new[] { true, false })
                {
                    int there = (fromOld ? b : a).PageCount;
                    for (int p = -1; p < 9; p++)
                    {
                        var (page, part) = map.Find(p, 0.5, fromOld, mode);
                        Assert.InRange(page, 0, Math.Max(0, there - 1));
                        Assert.InRange(part, 0, 1);
                    }
                }
            }
        }
    }

    /// <summary>Una hoja con otro alto: por página, la misma parte de ella; por contenido, el mismo renglón.</summary>
    [Fact]
    public void AnotherPageSize_KeepsTheLine()
    {
        static PageContent Taller(PageContent page) => page with { Height = page.Height * 1.3f };
        var pages = Enumerable.Range(1, 30).Select(p => ComparisonTests.Sheet(Lines(p))).ToList();
        ComparedText old = new(), @new = new();
        foreach (var page in pages) (old, @new) = (Add(old, page), Add(@new, Taller(page)));
        var map = new PlaceMap(DocumentComparison.Compare(old, @new), Heights(old), Heights(@new, 842 * 1.3f));
        Assert.Equal(TogetherMode.ByContent, map.Suggested);
        foreach (var word in old.Words.Where(w => w.Text.StartsWith("clausula", StringComparison.Ordinal)))
        {
            var (page, part) = map.Find(word.Page, word.Y + word.H / 2, true, TogetherMode.ByContent);
            Assert.Equal(word.Page, page);
            Assert.Equal((word.Y + word.H / 2) / 1.3, part, 2);
        }
        Assert.Equal((12, 0.6), map.Find(12, 0.6, true, TogetherMode.ByPage));

        static ComparedText Add(ComparedText text, PageContent page)
        {
            text.Add(page);
            return text;
        }
    }

    [Fact]
    public void TwoThousandPages_AreReadyAtOnce()
    {
        var text = Text(Enumerable.Range(1, 2000).Select(p => Lines(p, 40)));
        var result = DocumentComparison.Compare(text, text);
        var clock = Stopwatch.StartNew();
        var map = new PlaceMap(result, Heights(text), Heights(text));
        long made = clock.ElapsedMilliseconds;
        clock.Restart();
        for (int i = 0; i < 100_000; i++) map.Find(i % 2000, i % 97 / 97.0, true, TogetherMode.ByContent);
        output.WriteLine($"[MEDICION] Lugares de 2.000 páginas: {made} ms; buscar uno, {clock.Elapsed.TotalMicroseconds / 100_000:0.0} µs");
        Assert.True(made < 5000, $"Tardó {made} ms.");
    }
}
