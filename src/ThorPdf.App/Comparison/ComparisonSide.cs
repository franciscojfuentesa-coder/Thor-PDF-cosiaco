using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using ThorPdf.App.Engine;
using ThorPdf.App.ViewModels;
using ThorPdf.Core.Comparison;
using ThorPdf.Core.Ipc;

namespace ThorPdf.App;

/// <summary>Uno de los dos documentos que se comparan: lo abre en su propio motor aislado, lee su texto y lo muestra. Lo que esté abierto en una pestaña no se toca.</summary>
internal sealed class ComparisonSide : IAsyncDisposable
{
    private RenderClient? _client;

    public ComparisonSide(string path, string role)
    {
        Path = path;
        Title = new TextBlock { Text = $"{role}: {System.IO.Path.GetFileName(path)}", FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = path, Margin = new Thickness(12, 7, 12, 7) };
        Title.SetResourceReference(TextBlock.ForegroundProperty, "Thor.Text");
        Pages = new PageBox(Area, role);
        DockPanel.SetDock(Pages, Dock.Right);
        var head = new DockPanel { Children = { Pages, Title } };
        DockPanel.SetDock(head, Dock.Top);
        Panel = new DockPanel { Children = { head, Area } };
        Panel.SetResourceReference(System.Windows.Controls.Panel.BackgroundProperty, "Thor.Surface");
        AutomationProperties.SetName(Panel, Title.Text);
    }

    public string Path { get; }
    public TextBlock Title { get; }
    public PageArea Area { get; } = new();

    /// <summary>En qué página va, y adónde ir.</summary>
    public PageBox Pages { get; }
    public DockPanel Panel { get; }
    public DocumentViewModel? Document { get; private set; }
    public ComparedText? Text { get; private set; }
    public ChangeMarks? Marks { get; set; }

    /// <summary>Cómo se ve cada figura de <see cref="Text"/>; null hasta que se pida comparar las imágenes.</summary>
    public IReadOnlyList<FigureLook?>? Looks { get; private set; }

    /// <summary>Abre el PDF y lo muestra. Si tiene contraseña la pide; no se guarda.</summary>
    /// <returns>False si la persona no la dio.</returns>
    public async Task<bool> OpenAsync(Window owner, CancellationToken ct)
    {
        var (problem, file) = await Task.Run(() => MainWindow.OpenPdfFile(Path), ct);
        if (file is null) throw new IOException(problem!());
        try
        {
            var client = _client = await RenderClient.StartAsync(probeDirectory: null, ct);
            string? password = null;
            DocumentInfo? info = null;
            for (int attempt = 0; attempt < 5 && info is null; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    info = await client.OpenFileAsync(file.SafeFileHandle, file.Length, password, CancellationToken.None);
                }
                catch (Win32Exception)
                {
                    info = await client.OpenAsync(await File.ReadAllBytesAsync(Path, ct), password, CancellationToken.None);
                }
                catch (EngineErrorException ex) when (ex.Code == WorkerErrorCode.PasswordRequired)
                {
                    password = PasswordDialog.Ask(owner, System.IO.Path.GetFileName(Path), wrongPassword: password is not null);
                    if (password is null) return false;
                }
            }
            if (info is null) return false;
            ct.ThrowIfCancellationRequested();
            Document = new DocumentViewModel(Path, file.Length);
            Document.Load(client, info);
            _client = null; // ahora es del documento
            Document.KeepSource(file); // nadie lo cambia mientras se compara
            file = null;
            Area.Show(Document);
            Pages.Refresh();
            return true;
        }
        finally
        {
            file?.Dispose();
        }
    }

    /// <summary>Lee el texto, página por página. Cancelar se atiende entre una y otra.</summary>
    public async Task ReadAsync(Action<int> read, CancellationToken ct) => Text = await ReadTextAsync(read, ct);

    private async Task<ComparedText> ReadTextAsync(Action<int> read, CancellationToken ct)
    {
        var text = new ComparedText();
        var doc = Document!;
        for (int i = 0; i < doc.PageCount; i++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var client = doc.Client ?? throw new EngineFaultedException(L.T("El motor aislado de este documento se detuvo."));
                // «Leer» y no «copiar»: mirar qué cambió está permitido siempre, como buscar o traducir en pantalla.
                var content = await client.GetPageContentAsync(i, CancellationToken.None, reading: true);
                await Task.Run(() => text.Add(content), CancellationToken.None);
            }
            catch (EngineErrorException)
            {
                text.AddUnreadable(); // una página dañada no impide comparar las demás, pero se dice
            }
            read(i + 1);
        }
        return await Task.Run(text.Finish, ct);
    }

    /// <summary>Páginas que ya se intentaron reconocer: pedirlo otra vez daría lo mismo.</summary>
    private readonly HashSet<int> _tried = [];

    /// <summary>Las que no tienen texto y todavía no se han intentado reconocer.</summary>
    public IReadOnlyList<int> Unread => [.. (Text?.PagesWithoutText ?? []).Where(p => !_tried.Contains(p))];

    /// <summary>Por qué no se pudo reconocer alguna página; null si no hubo problemas.</summary>
    public string? Refused { get; private set; }

    /// <summary>
    /// Reconoce el texto (OCR) de las páginas que no lo tienen y vuelve a leer el documento. El texto queda solo en la memoria de este motor: el archivo no cambia. Cancelar se atiende entre una página
    /// y otra: cortar a mitad dejaría detenido al motor que las muestra.
    /// </summary>
    /// <returns>El texto nuevo. No reemplaza al anterior hasta <see cref="Use"/>: mientras tanto, la lista sigue hablando del que había.</returns>
    public async Task<ComparedText> RecognizeAsync(Action<int> read, CancellationToken ct)
    {
        var pages = Unread;
        Refused = null;
        if (pages.Count == 0) return Text!;
        for (int i = 0; i < pages.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var client = Document?.Client ?? throw new EngineFaultedException(L.T("El motor aislado de este documento se detuvo."));
                await client.OcrPageAsync(new OcrPageRequest(pages[i], "spa+eng", SkipIfText: true), CancellationToken.None);
            }
            catch (EngineErrorException ex)
            {
                Refused ??= ex.Message; // una que no se puede reconocer no impide las demás, pero se dice
            }
            read(i + 1);
        }
        return await ReadTextAsync(static _ => { }, ct);
    }

    /// <summary>Desde ahora se compara este texto, con lo que se haya reconocido.</summary>
    public void Use(ComparedText text)
    {
        _tried.UnionWith(Unread);
        if (ReferenceEquals(text, Text)) return;
        Text = text;
        Looks = null; // las figuras son otras: la foto de una página reconocida ya no es una
    }

    /// <summary>El tamaño de cada página, en puntos.</summary>
    public IReadOnlyList<(float W, float H)> Sizes => [.. Document!.Pages.Select(p => (p.WidthPt, p.HeightPt))];

    /// <summary>Dibuja una página para mirarla junto a la del otro documento.</summary>
    /// <returns>Null si no se puede dibujar: no impide mirar las demás.</returns>
    public async Task<SheetImage?> DrawAsync(RenderPartRequest page)
    {
        try
        {
            var client = Document?.Client ?? throw new EngineFaultedException(L.T("El motor aislado de este documento se detuvo."));
            var drawn = await client.RenderPartAsync(page, CancellationToken.None);
            return await Task.Run(() => new SheetImage(drawn.Pixels.AsSpan(drawn.Offset, page.PixelWidth * page.PixelHeight * 4), page.PixelWidth, page.PixelHeight));
        }
        catch (EngineErrorException)
        {
            return null;
        }
    }

    /// <summary>Dibuja cada imagen, sello o dibujo, de a uno. Cancelar se atiende entre uno y otro, y no pierde lo leído.</summary>
    public async Task LookAsync(Action<int> seen, CancellationToken ct)
    {
        if (Looks is not null) return;
        var figures = Text!.Figures;
        var looks = new FigureLook?[figures.Count];
        for (int i = 0; i < looks.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var client = Document?.Client ?? throw new EngineFaultedException(L.T("El motor aislado de este documento se detuvo."));
                var drawn = await client.RenderPartAsync(figures[i].Request(), CancellationToken.None);
                looks[i] = await Task.Run(() => FigureLook.From(drawn.Pixels.AsSpan(drawn.Offset, FigureLook.Side * FigureLook.Side * 4)), CancellationToken.None);
            }
            catch (EngineErrorException)
            {
                // Una que no se puede dibujar no impide mirar las demás; se cuenta y se dice.
            }
            seen(i + 1);
        }
        Looks = looks;
    }

    public async ValueTask DisposeAsync()
    {
        Area.Show(null);
        if (_client is { } client) await client.DisposeAsync();
        _client = null;
        if (Document is { } doc) await doc.DisposeAsync();
        Document = null;
    }
}
