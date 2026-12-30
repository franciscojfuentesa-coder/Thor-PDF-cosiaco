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
        DockPanel.SetDock(Title, Dock.Top);
        Panel = new DockPanel { Children = { Title, Area } };
        Panel.SetResourceReference(System.Windows.Controls.Panel.BackgroundProperty, "Thor.Surface");
        AutomationProperties.SetName(Panel, Title.Text);
    }

    public string Path { get; }
    public TextBlock Title { get; }
    public PageArea Area { get; } = new();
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
            return true;
        }
        finally
        {
            file?.Dispose();
        }
    }

    /// <summary>Lee el texto, página por página. Cancelar se atiende entre una y otra.</summary>
    public async Task ReadAsync(Action<int> read, CancellationToken ct)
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
        await Task.Run(text.Finish, ct);
        Text = text;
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
