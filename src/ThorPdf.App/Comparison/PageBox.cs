using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace ThorPdf.App;

/// <summary>«‹ 58 de 223 ›»: la página que se ve en uno de los dos documentos. Se escribe un número y Enter para ir.</summary>
internal sealed class PageBox : StackPanel
{
    private readonly PageArea _area;
    private readonly TextBlock _total = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 4, 0) };
    private string _shown = "";

    public PageBox(PageArea area, string role)
    {
        _area = area;
        Orientation = Orientation.Horizontal;
        Margin = new Thickness(0, 3, 10, 3);
        IsEnabled = false;
        Previous = Arrow("\uE76B", L.T("Página anterior"), -1);
        Next = Arrow("\uE76C", L.T("Página siguiente"), 1);
        Number = new TextBox
        {
            // Con un renglón que «se puede partir», el tema de Windows no pone dentro su «×» para borrar, que tapaba el número. Caben cinco cifras.
            Width = 64, Height = 28, MaxLength = 6, IsUndoEnabled = false, TextWrapping = TextWrapping.WrapWithOverflow, VerticalContentAlignment = VerticalAlignment.Center, HorizontalContentAlignment = HorizontalAlignment.Center,
            ToolTip = L.T("Número de página; Enter para ir"),
        };
        AutomationProperties.SetName(Number, L.T("Número de página") + ": " + role);
        Number.GotKeyboardFocus += (_, _) => Number.SelectAll();
        Number.LostKeyboardFocus += (_, _) => Show(force: true); // lo escrito a medias no es la página que se ve
        Number.KeyDown += Number_KeyDown;
        Ui.SelectOnClick(Number, () => !Editing);
        _total.SetResourceReference(TextBlock.ForegroundProperty, "Thor.SubText");
        foreach (var child in new UIElement[] { Previous, Number, _total, Next }) Children.Add(child);
        area.Viewer.PageShown += () => Show(force: false);
    }

    public TextBox Number { get; }
    public Button Previous { get; }
    public Button Next { get; }
    public string Total => _total.Text;

    /// <summary>Hay un número escrito y todavía sin confirmar.</summary>
    public bool Editing => Number.IsKeyboardFocused && Number.Text != _shown;

    /// <summary>La persona pidió ir a esta página, desde 1.</summary>
    public event Action<int>? Asked;

    /// <summary>Hay otro documento, o ninguno.</summary>
    public void Refresh()
    {
        IsEnabled = _area.Document is { IsLoaded: true };
        _total.Text = _area.Document is { } doc ? L.F($"de {doc.PageCount}") : "";
        Show(force: true);
    }

    private void Show(bool force)
    {
        if (_area.Document is not { IsLoaded: true } doc) return;
        (Previous.IsEnabled, Next.IsEnabled) = (doc.CurrentPage > 1, doc.CurrentPage < doc.PageCount);
        // Lo que se está escribiendo no se pisa.
        if (!force && Editing) return;
        string page = _shown = doc.CurrentPage.ToString(CultureInfo.CurrentCulture);
        if (Number.Text == page) return;
        Number.Text = page;
        if (Number.IsKeyboardFocused) Number.SelectAll(); // lo que se escriba reemplaza al número, y no se le suma
    }

    private void Number_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Escape) || _area.Document is not { } doc) return;
        e.Handled = true;
        if (e.Key == Key.Enter && int.TryParse(Number.Text.Trim(), out int page))
        {
            // Un número que se pasa lleva a la última: es lo más cerca que se puede.
            page = Math.Clamp(page, 1, doc.PageCount);
            _shown = Number.Text = page.ToString(CultureInfo.CurrentCulture);
            Asked?.Invoke(page);
        }
        else
        {
            Show(force: true);
        }
        Number.SelectAll();
    }

    private Button Arrow(string glyph, string name, int direction)
    {
        var button = new Button { Width = 28, Height = 28, ToolTip = name };
        button.SetResourceReference(StyleProperty, "Thor.IconButton");
        Ui.SetGlyph(button, glyph);
        AutomationProperties.SetName(button, name);
        button.Click += (_, _) =>
        {
            if (_area.Document is { IsLoaded: true } doc) Asked?.Invoke(Math.Clamp(doc.CurrentPage + direction, 1, doc.PageCount));
        };
        return button;
    }
}
