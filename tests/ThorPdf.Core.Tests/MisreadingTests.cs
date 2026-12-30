using ThorPdf.Core.Comparison;
using ThorPdf.Core.Ipc;
using Xunit;

namespace ThorPdf.Core.Tests;

/// <summary>Qué diferencias se señalan como un posible error del reconocimiento de texto, y cuáles nunca.</summary>
public sealed class MisreadingTests
{
    [Theory]
    [InlineData("•", "*")]
    [InlineData("•", "e")]
    [InlineData("•", "¢")]
    [InlineData("•", "")]
    [InlineData("Cláusula", "Clausula")]
    [InlineData("seguro", "Seguro")]
    [InlineData("moderno", "modemo")]
    [InlineData("claro", "daro")]
    [InlineData("Il", "ll")]
    [InlineData("pago.", "pago,")]
    [InlineData("Contratodeservicios·EjemploS.A.", "Contratodeservicios-EjemploS.A.")]
    [InlineData("Cláusula12", "clausula12")]
    public void WhatAnOcrConfuses_IsDoubtful(string old, string @new)
    {
        Assert.True(Misreading.MayBe(old, @new));
        Assert.True(Misreading.MayBe(@new, old));
    }

    [Theory]
    [InlineData("3.753", "3.153")]
    [InlineData("1.253", "1253")] // el punto cambia la cifra
    [InlineData("500", "-500")]
    [InlineData("5%", "5")]
    [InlineData("O", "0")]
    [InlineData("l", "1")]
    [InlineData("", "7")]
    [InlineData("arrendatario", "arrendataria")]
    [InlineData("sí", "no")]
    [InlineData("", "no")]
    [InlineData("", "y")]
    [InlineData("comprar", "compra")]
    [InlineData("$", "€")]
    [InlineData("<", ">")]
    public void WhatMattersIsNot(string old, string @new)
    {
        Assert.False(Misreading.MayBe(old, @new));
        Assert.False(Misreading.MayBe(@new, old));
    }

    private static readonly string[] Lines = ["El arriendo comienza en marzo y dura un", "año completo, con pagos por mes. Las", "partes firman dos ejemplares iguales y", "cada una conserva el suyo sin demora."];

    /// <summary>Una hoja escaneada y leída por un OCR: letras transparentes sobre una foto, en el orden en que se leyeron, con los renglones inclinados.</summary>
    private static PageContent Scanned(string[] lines, double slope)
    {
        var words = new List<ContentWord>();
        for (int l = 0; l < lines.Length; l++)
        {
            float x = 60;
            foreach (string word in lines[l].Split(' '))
            {
                float y = (float)(100 + 14 * l + slope * x), w = word.Length * 11;
                words.Add(new ContentWord(word, x, y - 8, x + w, y + 2, y, 10, 0) { Flags = ContentWordFlags.Unseen });
                x += w + 10;
            }
        }
        return ComparisonTests.Sheet([]) with { Words = [.. words], Shapes = [new ContentShape(ContentShapeKind.Image, 0, 0, 595, 842, 0)] };
    }

    [Fact]
    public void ACrookedScan_KeepsItsLines()
    {
        var digital = new ComparedText();
        digital.Add(ComparisonTests.Sheet([string.Join(' ', Lines)]));
        var scan = new ComparedText();
        scan.Add(Scanned(Lines, -0.04)); // el final de cada renglón, más arriba que el comienzo del anterior
        var result = DocumentComparison.Compare(digital, scan);
        Assert.Equal(1, result.New.RecognizedPages);
        Assert.Empty(result.Changes);
        Assert.False(result.Complete);
    }

    [Fact]
    public void OnlyRecognizedPages_HaveDoubtfulChanges_AndIgnoringThemCounts()
    {
        string[] changed = [Lines[0].Replace("comienza", "comíenza"), Lines[1].Replace("mes", "año"), Lines[2], Lines[3]];
        var digital = new ComparedText();
        digital.Add(ComparisonTests.Sheet([string.Join(' ', Lines)]));
        var scan = new ComparedText();
        scan.Add(Scanned(changed, 0));
        var result = DocumentComparison.Compare(digital, scan);
        Assert.Equal([true, false], result.Changes.Select(c => c.Doubtful));
        var less = result.WithoutDoubtful();
        Assert.Equal((1, 1, 0), (less.Changes.Count, less.IgnoredDoubtful, less.Ignored));
        Assert.Equal((1, 1, 0), (less.WithoutRunning().Changes.Count, less.WithoutRunning().IgnoredDoubtful, less.WithoutRunning().Ignored));

        var retyped = new ComparedText();
        retyped.Add(ComparisonTests.Sheet([string.Join(' ', changed)]));
        Assert.All(DocumentComparison.Compare(digital, retyped).Changes, c => Assert.False(c.Doubtful)); // una tilde escrita por una persona es un cambio
    }
}
