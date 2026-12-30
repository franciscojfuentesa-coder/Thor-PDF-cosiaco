using System.Diagnostics;
using System.Text;
using ThorPdf.Core.Comparison;
using ThorPdf.Core.Ipc;
using Xunit;
using Xunit.Abstractions;

namespace ThorPdf.Core.Tests;

/// <summary>Pares de documentos inventados con respuesta conocida: todo lo sembrado se encuentra, y entre dos copias iguales no aparece nada.</summary>
public sealed class ComparisonTests(ITestOutputHelper output)
{
    private static readonly string[] Vocabulary = [.. "contrato servicio cliente proveedor plazo monto pago factura entrega garantía responsabilidad cláusula anexo obra equipo informe fecha parte acuerdo norma multa seguro oficina técnico revisión calidad proyecto etapa resultado mensual anual total parcial de la el en con por para según cada este dicha todo sobre entre"
        .Split(' '), .. Enumerable.Range(1, 400).Select(i => $"término{i}")];

    private static string Paragraph(Random r, int words)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < words; i++) sb.Append(i == 0 ? "" : " ").Append(Vocabulary[r.Next(Vocabulary.Length)]);
        return sb.Append('.').ToString();
    }

    /// <summary>Una hoja con sus párrafos en renglones de <paramref name="columns"/> letras. Con «|» se obliga a cortar el renglón.</summary>
    internal static PageContent Sheet(IEnumerable<string> paragraphs, int columns = 80, float size = 10)
    {
        var words = new List<ContentWord>();
        float y = 60, wide = size * 0.5f;
        foreach (string paragraph in paragraphs)
        {
            float x = 60;
            foreach (string piece in paragraph.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                string[] parts = piece.Split('|');
                for (int i = 0; i < parts.Length; i++)
                {
                    if (i > 0 || (x > 60 && x + parts[i].Length * wide > 60 + columns * wide)) (x, y) = (60, y + size * 1.2f);
                    if (parts[i].Length == 0) continue;
                    words.Add(new ContentWord(parts[i], x, y - size * 0.8f, x + parts[i].Length * wide, y + size * 0.2f, y, size, 0));
                    x += (parts[i].Length + 1) * wide;
                }
            }
            y += size * 2.4f;
        }
        return new PageContent(595, Math.Max(842, y + 40), [new ContentStyle("Prueba", false, false, 0)], [.. words], [], []);
    }

    private static ComparedText Open(IEnumerable<IEnumerable<string>> pages, int columns = 80)
    {
        var text = new ComparedText();
        foreach (var page in pages) text.Add(Sheet(page, columns));
        return text;
    }

    internal static ComparedText Text(IEnumerable<IEnumerable<string>> pages, int columns = 80) => Open(pages, columns).Finish();

    /// <summary>Texto que sigue de una hoja a otra, en renglones iguales, con su encabezado y su pie («#» es el número de página y «##» el total).</summary>
    private static ComparedText Flowing(IEnumerable<string> paragraphs, string header, string footer, int columns = 90, int linesPerPage = 45)
    {
        var lines = new List<string>();
        foreach (string paragraph in paragraphs)
        {
            string line = "";
            foreach (string word in paragraph.Split(' '))
            {
                if (line.Length + word.Length + 1 > columns) { lines.Add(line); line = ""; }
                line += (line.Length > 0 ? " " : "") + word;
            }
            lines.Add(line);
        }
        var pages = lines.Chunk(linesPerPage).ToList();
        var text = new ComparedText();
        for (int p = 0; p < pages.Count; p++)
        {
            var words = new List<ContentWord>();
            Put(header, 40);
            for (int i = 0; i < pages[p].Length; i++) Put(pages[p][i], 90 + i * 14);
            Put(footer, 810);
            text.Add(new PageContent(595, 842, [new ContentStyle("Prueba", false, false, 0)], [.. words], [], []));

            void Put(string line, float y)
            {
                float x = 60;
                foreach (string word in line.Replace("##", $"{pages.Count}", StringComparison.Ordinal).Replace("#", $"{p + 1}", StringComparison.Ordinal).Split(' ', StringSplitOptions.RemoveEmptyEntries))
                {
                    words.Add(new ContentWord(word, x, y - 8, x + word.Length * 5, y + 2, y, 10, 0));
                    x += (word.Length + 1) * 5;
                }
            }
        }
        return text.Finish();
    }

    private static List<string> Story(int seed = 11, int paragraphs = 60)
    {
        var r = new Random(seed);
        return [.. Enumerable.Range(0, paragraphs).Select(_ => Paragraph(r, r.Next(20, 90)))];
    }

    /// <summary>Un párrafo nuevo corre todo el texto y suma una página: el pie cambia de lugar entre las frases y de «de 6» a «de 7». El único cambio es el párrafo.</summary>
    [Fact]
    public void HeadersAndFooters_DoNotGetInTheWay()
    {
        var story = Story();
        var longer = story.ToList();
        var r = new Random(77);
        string added = string.Join(' ', Enumerable.Range(0, 14).Select(_ => Paragraph(r, 40)));
        longer.Insert(1, added);
        ComparedText old = Flowing(story, "Contrato 2026 Ejemplo S.A.", "Página # de ##"), other = Flowing(longer, "Contrato 2026 Ejemplo S.A.", "Página # de ##");
        Assert.NotEqual(old.PageCount, other.PageCount);
        Assert.Equal(2, old.Running.Count);
        Assert.Equal([$"Added:→{added}"], Told(Compare(old, other)));
        // Y con renglones de otro largo, nada.
        Assert.Empty(Compare(old, Flowing(story, "Contrato 2026 Ejemplo S.A.", "Página # de ##", columns: 61, linesPerPage: 38)).Changes);
    }

    [Theory]
    [InlineData("Contrato 2026", "Página # de ##", "Contrato 2027", "Página # de ##", "Running:Contrato 2026→Contrato 2027")]
    [InlineData("Contrato 2026", "Total 1.500 · #", "Contrato 2026", "Total 1.800 · #", "Running:Total 1.500 · 1→Total 1.800 · 1")]
    [InlineData("Contrato 2026", "", "Contrato 2026", "Confidencial", "Running:→Confidencial")]
    [InlineData("Borrador", "Página #", "", "Página #", "Running:Borrador→")]
    public void AHeaderOrFooterThatChanges_IsOneChangeForAllPages(string header, string footer, string newHeader, string newFooter, string expected)
    {
        var story = Story();
        var result = Compare(Flowing(story, header, footer), Flowing(story, newHeader, newFooter));
        Assert.Equal([expected], Told(result));
        var line = result.Changes[0].NewRunning ?? result.Changes[0].OldRunning!;
        Assert.Equal(result.New.PageCount, line.Places.Count);
    }

    [Fact]
    public void AFooterMissingOnOnePage_IsSeen()
    {
        ComparedText Pages(int without) => Text(Enumerable.Range(0, 6).Select(p => Enumerable.Range(0, 14).Select(i => Paragraph(new Random(p * 50 + i), 30)).Append(p == without ? "" : "Documento reservado")));
        var change = Assert.Single(Compare(Pages(-1), Pages(3)).Changes);
        Assert.Equal((ChangeKind.Running, "Documento reservado", null), (change.Kind, change.OldRunning!.Text, change.NewRunning));
        Assert.Equal([3], change.Missing);
        Assert.Equal([3], Assert.Single(Compare(Pages(3), Pages(-1)).Changes).Missing);
    }

    /// <summary>
    /// Falta una hoja casi sin texto, y cada capítulo tiene su encabezado: lo único que cambió es esa hoja. Contando páginas en vez de emparejarlas, los encabezados de todos los capítulos parecían cambiados.
    /// Y lo que sí le falta a otra hoja se sigue viendo, también cuando en los dos documentos falta en la misma cantidad de páginas.
    /// </summary>
    [Fact]
    public void AMissingSheet_DoesNotTouchTheHeadersOfTheRest()
    {
        ComparedText Pages(int gone, params int[] bare) => Text(Enumerable.Range(0, 20).Where(p => p != gone).Select(p => (p == 9 ? ["Lámina de separación"] : Enumerable.Range(0, 14).Select(i => Paragraph(new Random(p * 50 + i), 30)))
            .Prepend(bare.Contains(p) || p % 5 == 4 ? "" : $"Capítulo {p / 5 + 1}: control")));
        Assert.Equal(["Removed:Lámina de separación→"], Told(Compare(Pages(-1), Pages(9))));
        Assert.Equal(["Added:→Lámina de separación"], Told(Compare(Pages(9), Pages(-1))));

        var both = Compare(Pages(-1), Pages(9, bare: 16)).Changes;
        Assert.Equal([ChangeKind.Running, ChangeKind.Removed], both.Select(c => c.Kind));
        Assert.Equal(("Capítulo 4: control", null), (both[0].OldRunning?.Text, both[0].NewRunning));
        Assert.Equal([15], both[0].Missing); // la 17, que ahora es la 16

        var crossed = Compare(Pages(-1, bare: 5), Pages(-1, bare: 6)).Changes;
        Assert.Equal([6], Assert.Single(crossed, c => c.OldRunning is not null).Missing);
        Assert.Equal([5], Assert.Single(crossed, c => c.NewRunning is not null).Missing);
    }

    /// <summary>Se saca de la lista solo si se pide, y se cuenta: un importe al pie puede ser justo lo que importa.</summary>
    [Fact]
    public void IgnoringHeadersAndFooters_CountsWhatItLeavesOut()
    {
        var story = Story();
        var changed = story.ToList();
        changed[20] += " Frase nueva al final de este párrafo.";
        var result = Compare(Flowing(story, "Contrato 2026", "Total 1.500 · #"), Flowing(changed, "Contrato 2027", "Total 1.800 · #"));
        Assert.Equal((2, 0), (result.Count(ChangeKind.Running), result.Ignored));
        var less = result.WithoutRunning();
        Assert.Equal((0, 2), (less.Count(ChangeKind.Running), less.Ignored));
        Assert.Equal(result.Changes.Where(c => c.Kind != ChangeKind.Running), less.Changes);
        Assert.Equal(2, less.WithoutRunning().Ignored);
        for (int i = 0; i < result.Old.Words.Count; i += 97) Assert.Equal(result.Partner(i, fromOld: true), less.Partner(i, fromOld: true)); // siguen moviéndose juntos
    }

    /// <summary>Un importe al pie que es distinto en cada página no se repite: es texto, y si cambia se ve.</summary>
    [Fact]
    public void AnAmountAtTheFootOfOnePage_IsStillSeen()
    {
        ComparedText Pages(int changed) => Text(Enumerable.Range(0, 6).Select(p => Enumerable.Range(0, 14).Select(i => Paragraph(new Random(p * 50 + i), 30)).Append($"Subtotal {1000 + p * 137 + (p == changed ? 1 : 0)}")));
        Assert.Equal(["Modified:1411→1412"], Told(Compare(Pages(-1), Pages(3))));
    }

    private static ComparedText One(params string[] paragraphs) => Text([paragraphs]);

    private static string Read(ComparedText text, WordSpan span) => string.Join(' ', text.Words.Skip(span.Start).Take(span.Length).Select(w => w.Text));

    private static string[] Told(ComparisonResult r) => [.. r.Changes.Select(c => c.Kind == ChangeKind.Running ? $"Running:{c.OldRunning?.Text}→{c.NewRunning?.Text}" : $"{c.Kind}:{Read(r.Old, c.Old)}→{Read(r.New, c.New)}")];

    /// <summary>Lo que siempre debe cumplirse: sin lo señalado, los dos textos se leen igual. Si algo distinto quedara sin señalar, aquí aparece.</summary>
    private static void NothingIsMissing(ComparisonResult r)
    {
        static string Rest(ComparedText text, IEnumerable<WordSpan> spans)
        {
            bool[] told = new bool[text.Words.Count];
            foreach (var s in spans) Array.Fill(told, true, s.Start, s.Length);
            var sb = new StringBuilder();
            for (int i = 0; i < told.Length; i++)
            {
                if (told[i]) continue;
                string word = text.Words[i].Text;
                sb.Append((text.Words[i].Flags & ComparedWordFlags.Broken) != 0 ? word[..^1] : word.Replace("-", "", StringComparison.Ordinal));
            }
            return sb.ToString();
        }
        Assert.Equal(Rest(r.Old, r.Changes.Select(c => c.Old)), Rest(r.New, r.Changes.Select(c => c.New)));
    }

    private static ComparisonResult Compare(ComparedText old, ComparedText @new)
    {
        var result = DocumentComparison.Compare(old, @new);
        NothingIsMissing(result);
        return result;
    }

    [Fact]
    public void TheWordsKeepTheirReadingOrderAndPlace()
    {
        var text = One("Primera línea del contrato.", "Segundo párrafo, con número 1.234,56.");
        Assert.Equal("Primera línea del contrato. Segundo párrafo, con número 1.234,56.", string.Join(' ', text.Words.Select(w => w.Text)));
        Assert.Equal(ComparedWordFlags.Page | ComparedWordFlags.Paragraph | ComparedWordFlags.Line, text.Words[0].Flags);
        Assert.Equal(ComparedWordFlags.Paragraph | ComparedWordFlags.Line, text.Words[4].Flags);
        Assert.All(text.Words, w => Assert.InRange(w.X + w.W, 0, 1));
        Assert.True(text.Words[4].Y > text.Words[0].Y);
    }

    [Theory]
    [InlineData("El plazo es de treinta días.", "El plazo es de sesenta días.", "Modified:treinta→sesenta")]
    [InlineData("El plazo es de treinta días.", "El plazo es de treinta días corridos.", "Modified:días.→días corridos.")]
    [InlineData("El monto total es fijo.", "El monto es fijo.", "Removed:total→")]
    [InlineData("El monto es fijo.", "El monto total es fijo.", "Added:→total")]
    [InlineData("Paga 1.234,56 pesos.", "Paga 1.284,56 pesos.", "Modified:1.234,56→1.284,56")]
    [InlineData("Superficie de 40 m² útiles.", "Superficie de 40 m2 útiles.", "Modified:m²→m2")]
    [InlineData("Sin Garantía alguna.", "Sin garantía alguna.", "Modified:Garantía→garantía")]
    public void OneChangeIsOneChange(string before, string after, string expected)
    {
        var result = Compare(One("Primer párrafo que no cambia.", before, "Último párrafo que tampoco cambia."), One("Primer párrafo que no cambia.", after, "Último párrafo que tampoco cambia."));
        Assert.Equal([expected], Told(result));
        Assert.True(result.Complete);
        Assert.False(result.Unrelated);
    }

    /// <summary>Lo mismo escrito por otro programa: renglones de otro largo, palabras cortadas, letras ligadas, tildes en dos piezas, espacios de más o de menos.</summary>
    [Theory]
    [InlineData("La documentación final queda así.", "La documen-|tación final queda así.")]
    [InlineData("El bien-estar general importa.", "El bien-|estar general importa.")]
    [InlineData("La o\uFB01cina de \uFB02ujo.", "La oficina de flujo.")]
    [InlineData("Una revisión técnica.", "Una revisio\u0301n te\u0301cnica.")]
    [InlineData("Total: 500 pesos.", "Total:500 pesos.")]
    [InlineData("Palabra con guion\u00ADinvisible.", "Palabra con guioninvisible.")]
    [InlineData("Número 5 - 10 de la lista.", "Número 5-10 de la lista.")]
    public void AnotherWayOfWritingTheSameIsNotAChange(string before, string after)
    {
        Assert.Empty(Told(Compare(One("Uno.", before, "Tres."), One("Uno.", after, "Tres."))));
        Assert.Empty(Told(Compare(One("Uno.", after, "Tres."), One("Uno.", before, "Tres."))));
    }

    [Fact]
    public void AChangeNextToAnotherWayOfWriting_ShowsOnlyTheChange()
    {
        var result = Compare(One("La documen-|tación vieja queda archivada."), One("La documentación nueva queda archivada."));
        Assert.Equal(["Modified:vieja→nueva"], Told(result));
    }

    private static List<List<string>> Book(int pages, int seed = 7, int paragraphs = 4, int words = 45)
    {
        var r = new Random(seed);
        return [.. Enumerable.Range(0, pages).Select(p => Enumerable.Range(0, paragraphs).Select(_ => Paragraph(r, words)).Prepend("Contrato de servicios Ejemplo S.A.").ToList())];
    }

    [Fact]
    public void TheSameTextInLinesOfAnotherWidth_IsEqual()
    {
        var book = Book(12);
        var result = Compare(Text(book, 80), Text(book, 57));
        Assert.Empty(result.Changes);
        Assert.True(result.Complete);
    }

    /// <summary>El caso que hace inútil comparar página contra página: todo lo que sigue cambia de página.</summary>
    [Fact]
    public void AParagraphNearTheStart_DoesNotMarkWhatFollows()
    {
        var r = new Random(3);
        var all = Enumerable.Range(0, 80).Select(_ => Paragraph(r, 40)).ToList();
        string added = Paragraph(r, 30);
        var longer = all.ToList();
        longer.Insert(2, added);
        var result = Compare(Text(all.Chunk(6)), Text(longer.Chunk(6)));
        Assert.Equal([$"Added:→{added}"], Told(result));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(6)]
    [InlineData(20)]
    public void InsertingRemovingOrMovingAPage_IsOneChange(int at)
    {
        var book = Book(20);
        var longer = book.ToList();
        longer.Insert(at, Book(1, seed: 99)[0]);
        var added = Assert.Single(Compare(Text(book), Text(longer)).Changes);
        Assert.Equal((ChangeKind.PageAdded, at, -1), (added.Kind, added.NewPage, added.OldPage));

        var removed = Assert.Single(Compare(Text(longer), Text(book)).Changes);
        Assert.Equal((ChangeKind.PageRemoved, at), (removed.Kind, removed.OldPage));

        if (at == 20) return;
        var moved = book.ToList();
        var page = moved[at];
        moved.RemoveAt(at);
        moved.Insert(15, page);
        var change = Assert.Single(Compare(Text(book), Text(moved)).Changes);
        Assert.Equal((ChangeKind.PageMoved, at, 15), (change.Kind, change.OldPage, change.NewPage));
    }

    [Fact]
    public void AMovedPageWithAWordChanged_SaysBoth()
    {
        var book = Book(10);
        var moved = book.ToList();
        var page = moved[2].ToList();
        page[2] = "CAMBIADO " + page[2];
        moved.RemoveAt(2);
        moved.Insert(7, page);
        var result = Compare(Text(book), Text(moved));
        Assert.Equal([ChangeKind.PageMoved, ChangeKind.Added], result.Changes.Select(c => c.Kind));
        Assert.Equal("CAMBIADO", Read(result.New, result.Changes[1].New));
    }

    [Fact]
    public void ADuplicatedPage_IsOneAddedPage()
    {
        var book = Book(8);
        var twice = book.ToList();
        twice.Insert(4, book[3]);
        var change = Assert.Single(Compare(Text(book), Text(twice)).Changes);
        Assert.Equal(ChangeKind.PageAdded, change.Kind);
        Assert.InRange(change.NewPage, 3, 4);
    }

    /// <summary>Formularios casi iguales, uno por hoja: el cambio es el dato, no la hoja.</summary>
    [Fact]
    public void AlmostEqualPages_ShowOnlyWhatChanged()
    {
        List<List<string>> Forms(int changed) => [.. Enumerable.Range(1, 40).Select(i => new List<string> { "Ficha de inspección", $"Equipo número {i}", $"Resultado {(i == changed ? "rechazado" : "aprobado")} por el técnico de turno.", "Firma y fecha del responsable de la revisión mensual del equipo." })];
        var result = Compare(Text(Forms(0)), Text(Forms(23)));
        var change = Assert.Single(result.Changes);
        Assert.Equal(("Resultado aprobado por el técnico de turno.", "Resultado rechazado por el técnico de turno."), (change.OldRunning!.Text, change.NewRunning!.Text));
        Assert.Equal(22, Assert.Single(change.NewRunning.Places).Page);
    }

    [Fact]
    public void AParagraphInAnotherPlace_IsMoved()
    {
        var r = new Random(5);
        var paragraphs = Enumerable.Range(0, 9).Select(_ => Paragraph(r, 25)).ToList();
        var other = paragraphs.ToList();
        other.RemoveAt(1);
        other.Insert(6, paragraphs[1]);
        var result = Compare(Text([paragraphs]), Text([other]));
        Assert.Equal([$"Moved:{paragraphs[1]}→{paragraphs[1]}"], Told(result));
    }

    [Fact]
    public void SixtyScatteredWords_AreSixtyChanges()
    {
        var book = Book(120);
        var other = book.Select(p => p.ToList()).ToList();
        for (int i = 0; i < 60; i++)
        {
            var words = other[i * 2][2].Split(' ');
            words[10 + i % 20] = $"NUEVO{i}";
            other[i * 2][2] = string.Join(' ', words);
        }
        var result = Compare(Text(book), Text(other));
        Assert.Equal(60, result.Changes.Count);
        Assert.All(result.Changes, c => Assert.Equal((ChangeKind.Modified, 1, 1), (c.Kind, c.Old.Length, c.New.Length)));
    }

    [Fact]
    public void DocumentsWithoutRelation_AreToldSo()
    {
        var r = new Random(1);
        string Strange(int n) => string.Join(' ', Enumerable.Range(0, n).Select(_ => $"otro{r.Next(5000)}"));
        var result = Compare(Text(Book(10)), Text(Enumerable.Range(0, 10).Select(_ => Enumerable.Range(0, 4).Select(_ => Strange(40)))));
        Assert.True(result.Unrelated);
        Assert.False(Compare(Text(Book(10)), Text(Book(10))).Unrelated);
    }

    /// <summary>Sin texto no hay nada que comparar, y eso no es «sin diferencias».</summary>
    [Fact]
    public void AScannedPage_IsNeverCalledEqual()
    {
        var scan = new PageContent(595, 842, [], [], [new ContentShape(ContentShapeKind.Image, 0, 0, 595, 842, 0, 150)], []);
        ComparedText old = Open(Book(2)), other = Open(Book(2));
        old.Add(scan);
        other.Add(scan);
        var result = Compare(old, other);
        Assert.Empty(result.Changes);
        Assert.False(result.Complete);
        Assert.Equal([2], result.Old.PagesWithoutText);

        // Una hoja en blanco no oculta nada.
        ComparedText blank = Open(Book(2)), same = Open(Book(2));
        blank.Add(new PageContent(595, 842, [], [], [], []));
        same.Add(new PageContent(595, 842, [], [], [], []));
        Assert.True(Compare(blank, same).Complete);
    }

    /// <summary>Para que los dos lados se muevan juntos: cada palabra igual lleva a la misma palabra del otro.</summary>
    [Fact]
    public void EachWordLeadsToItsPartner()
    {
        var story = Story(paragraphs: 20);
        var longer = story.ToList();
        longer.Insert(3, "Un párrafo nuevo con algunas palabras de más.");
        longer.RemoveAt(12);
        var result = Compare(Text([story], 80), Text([longer], 55));
        for (int i = 0; i < result.Old.Words.Count; i++)
        {
            int partner = result.Partner(i, fromOld: true);
            if (result.Changes.Any(c => i >= c.Old.Start && i < c.Old.End)) continue;
            Assert.Equal(result.Old.Words[i].Text, result.New.Words[partner].Text);
            Assert.Equal(i, result.Partner(partner, fromOld: false));
        }
        Assert.Equal(0, Compare(new ComparedText(), new ComparedText()).Partner(5, true));
    }

    [Fact]
    public void AnUnreadablePage_IsNotCalledEqual()
    {
        var old = Open(Book(2));
        old.AddUnreadable();
        Assert.False(Compare(old, Text(Book(2))).Complete);
    }

    [Fact]
    public void EmptyDocuments_Work()
    {
        Assert.Empty(Compare(new ComparedText(), new ComparedText()).Changes);
        Assert.Equal(["Added:→Hola."], Told(Compare(new ComparedText(), One("Hola."))));
        Assert.Equal(["Removed:Hola.→"], Told(Compare(One("Hola."), new ComparedText())));
    }

    /// <summary>Cambios al azar, muchos y mezclados: nada queda sin señalar, y no se señala de más de lo razonable.</summary>
    [Fact]
    public void RandomEdits_AreAllFound()
    {
        for (int seed = 0; seed < 150; seed++)
        {
            var r = new Random(seed);
            // Pocas palabras distintas: es lo que más confunde, porque todo se repite.
            int variety = seed % 3 == 0 ? 6 : 200;
            var before = Enumerable.Range(0, r.Next(0, 400)).Select(_ => $"p{r.Next(variety)}").ToList();
            var after = before.ToList();
            int touched = 0;
            for (int i = r.Next(0, 14); i > 0; i--)
            {
                int at = r.Next(after.Count + 1), length = Math.Min(r.Next(1, 25), after.Count - at);
                switch (r.Next(3))
                {
                    case 0: after.RemoveRange(at, length); break;
                    case 1: after.InsertRange(at, Enumerable.Range(0, length = r.Next(1, 25)).Select(_ => $"n{r.Next(variety)}")); break;
                    default:
                        var piece = after.GetRange(at, length);
                        after.RemoveRange(at, length);
                        after.InsertRange(r.Next(after.Count + 1), piece);
                        length *= 2;
                        break;
                }
                touched += length;
            }
            var result = Compare(One(string.Join(' ', before)), One(string.Join(' ', after)));
            if (touched == 0) Assert.Empty(result.Changes);
            Assert.True(result.Changes.Sum(c => c.Old.Length + c.New.Length) <= 3 * touched, $"Semilla {seed}: se tocaron {touched} palabras y se marcaron {result.Changes.Sum(c => c.Old.Length + c.New.Length)}.");
        }
    }

    [Fact]
    public void TwoThousandPages_TakeLittle()
    {
        var book = Book(2000, paragraphs: 8, words: 50);
        var other = book.Select(p => p.ToList()).ToList();
        other.Insert(100, Book(1, seed: 5)[0]);
        other[900][3] = "Texto nuevo. " + other[900][3];
        other.RemoveAt(1500);
        ComparedText a = Text(book), b = Text(other);
        var clock = Stopwatch.StartNew();
        var result = Compare(a, b);
        output.WriteLine($"[MEDICION] Comparar dos veces 2.000 páginas ({a.Words.Count:N0} palabras cada uno): {clock.ElapsedMilliseconds} ms");
        Assert.Equal([ChangeKind.PageAdded, ChangeKind.Added, ChangeKind.PageRemoved], result.Changes.Select(c => c.Kind));
        Assert.True(clock.Elapsed.TotalSeconds < 20);
    }

    /// <summary>El peor caso: dos textos enormes sin nada en común, o de una sola palabra repetida. Termina, y se puede cancelar.</summary>
    [Fact]
    public void HostileTexts_EndInTime()
    {
        var r = new Random(4);
        int[] Noise(int n, int variety) => [.. Enumerable.Range(0, n).Select(_ => r.Next(variety))];
        var clock = Stopwatch.StartNew();
        foreach (int variety in new[] { 1, 2, 3, 50 }) SequenceMatch.Find(Noise(300_000, variety), Noise(280_000, variety), CancellationToken.None);
        output.WriteLine($"[MEDICION] Cuatro pares de 300.000 palabras repetidas al azar: {clock.ElapsedMilliseconds} ms");
        Assert.True(clock.Elapsed.TotalSeconds < 60);

        using var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        Assert.ThrowsAny<OperationCanceledException>(() => SequenceMatch.Find(Noise(2_000_000, 40), Noise(2_000_000, 40), stop.Token));
    }
}
