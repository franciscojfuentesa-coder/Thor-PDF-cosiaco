using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Markup;
using ThorPdf.Core;
using ThorPdf.Core.Ipc;
using ThorPdf.Core.Sharing;

namespace ThorPdf.App;

/// <summary>Un hallazgo en la lista, con su casilla.</summary>
public sealed class ShareItem(HiddenFinding finding) : INotifyPropertyChanged
{
    private bool _hide = ShareReview.IsSuggested(finding.Item.Reason);

    public HiddenFinding Finding { get; } = finding;

    public bool Hide
    {
        get => _hide;
        set
        {
            if (_hide == value) return;
            _hide = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Hide)));
        }
    }

    public string Title => Finding.Item.Text.Length == 0 ? L.F($"Página {Finding.Page + 1}: imagen") : L.F($"Página {Finding.Page + 1}: «{Finding.Item.Text}»");

    public string Why => ShareReview.Describe(Finding.Item.Reason);

    public string AccessibleName => $"{Title}. {Why}";

    public event PropertyChangedEventHandler? PropertyChanged;
}

/// <summary>Lo que se eligió para la copia.</summary>
internal sealed record ShareChoice(SanitizeRequest Clean, bool Protect);

/// <summary>«Revisar antes de compartir»: en un solo lugar, lo que se tapó y sigue ahí, los datos ocultos y la contraseña. Al elegir un hallazgo, el documento muestra su página.</summary>
internal sealed class ShareDialog : Window
{
    private const string RowXaml = """
        <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
            <DockPanel Margin="0,2">
                <CheckBox DockPanel.Dock="Left" IsChecked="{Binding Hide, Mode=TwoWay}" VerticalAlignment="Top" Margin="0,0,4,0" MinWidth="0" Focusable="False" AutomationProperties.Name="{Binding AccessibleName}" />
                <StackPanel>
                    <TextBlock Text="{Binding Title}" TextWrapping="Wrap" FontWeight="SemiBold" />
                    <TextBlock Text="{Binding Why}" TextWrapping="Wrap" FontSize="12" Opacity="0.8" />
                </StackPanel>
            </DockPanel>
        </DataTemplate>
        """;

    private readonly SanitizePanel _clean;
    private readonly CheckBox _protect;

    /// <param name="marked">Zonas que ya estaban marcadas para ocultar.</param>
    /// <param name="partial">Páginas que no se pudieron revisar enteras.</param>
    /// <param name="show">Muestra un hallazgo en el documento.</param>
    public ShareDialog(string title, IReadOnlyList<ShareItem> found, int marked, int partial, HiddenDataReport report, bool isProtected, Action<HiddenFinding>? show = null)
    {
        Title = L.T("Revisar antes de compartir");
        Width = 620;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        var hidden = new StackPanel();
        hidden.Children.Add(Heading(found.Count > 0 ? L.F($"No se ve, pero sigue en el archivo ({found.Count})") : L.T("No se encontró texto ni imágenes tapados")));
        if (found.Count > 0)
        {
            hidden.Children.Add(Hint(L.T("Lo marcado se borra de verdad en la copia. Elija uno para ver su página. Cada página con algo marcado se convierte en imagen: su texto ya no se podrá seleccionar y, si tiene campos, el formulario queda fijo en todo el documento.")));
            if (found.Count > 1)
            {
                var all = new CheckBox { Content = L.T("Marcar todos"), IsThreeState = false, Margin = new Thickness(10, 6, 0, 0) };
                void Sync() => all.IsChecked = found.All(f => f.Hide) ? true : found.Any(f => f.Hide) ? null : false;
                foreach (var item in found) item.PropertyChanged += (_, _) => Sync();
                all.Click += (_, _) =>
                {
                    bool on = all.IsChecked == true;
                    foreach (var item in found) item.Hide = on;
                };
                Sync();
                hidden.Children.Add(all);
            }
            var list = new ListBox { ItemsSource = found, ItemTemplate = (DataTemplate)XamlReader.Parse(RowXaml), MaxHeight = 230, Margin = new Thickness(0, 6, 0, 0) };
            ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
            VirtualizingPanel.SetIsVirtualizing(list, true);
            AutomationProperties.SetName(list, L.T("Lo que no se ve, pero sigue en el archivo"));
            var row = new Style(typeof(ListBoxItem), list.TryFindResource(typeof(ListBoxItem)) as Style);
            row.Setters.Add(new Setter(AutomationProperties.NameProperty, new Binding(nameof(ShareItem.AccessibleName))));
            row.Setters.Add(new Setter(HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
            list.ItemContainerStyle = row;
            list.SelectionChanged += (_, _) =>
            {
                if (list.SelectedItem is ShareItem item) show?.Invoke(item.Finding);
            };
            list.PreviewKeyDown += (_, e) =>
            {
                if (e.Key != Key.Space || list.SelectedItem is not ShareItem item) return;
                item.Hide = !item.Hide;
                e.Handled = true;
            };
            hidden.Children.Add(list);
        }
        if (marked > 0) hidden.Children.Add(Hint(L.F($"También se ocultará lo que ya marcó en el documento: {marked} zona(s).")));
        if (partial > 0)
        {
            var warning = Hint(L.F($"No se pudo revisar por completo {partial} página(s): son demasiado complejas."));
            warning.Foreground = ThemeBrushes.Warning;
            warning.Opacity = 1;
            hidden.Children.Add(warning);
        }

        _clean = new SanitizePanel(report, mayAnnotate: true, mayFill: true);
        _protect = new CheckBox { Content = L.T("Proteger la copia con contraseña (se pide enseguida)"), IsChecked = isProtected, Margin = new Thickness(0, 6, 0, 0) };

        var ok = new Button { Content = L.T("Crear copia para compartir…"), IsDefault = true, MinWidth = 190, Margin = new Thickness(0, 0, 8, 0) };
        ok.Click += (_, _) => DialogResult = true;
        var cancel = new Button { Content = L.T("Cancelar"), IsCancel = true, MinWidth = 88 };

        var stack = new StackPanel
        {
            Margin = new Thickness(20),
            Children =
            {
                new TextBlock { Text = $"«{title}»", TextTrimming = TextTrimming.CharacterEllipsis, Opacity = 0.8, Margin = new Thickness(0, 0, 0, 10) },
                hidden,
                Heading(L.T("Datos ocultos, que se quitarán"), 16),
                _clean,
                Heading(L.T("Contraseña"), 16),
                _protect,
            },
        };
        if (isProtected) stack.Children.Add(Hint(L.T("El original está protegido. Si no marca esto, la copia no tendrá contraseña ni restricciones.")));
        stack.Children.Add(Heading(L.T("Esto no lo revisa THOR"), 16));
        stack.Children.Add(Hint(L.T("Lo que está a la vista: el texto que se lee y lo que muestran las fotos. El original no cambia; al terminar verá un informe de la copia.")));
        stack.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0),
            Children = { ok, cancel },
        });
        Content = stack;
    }

    public ShareChoice Choice => new(_clean.Request, _protect.IsChecked == true);

    private static TextBlock Heading(string text, double above = 0)
    {
        var heading = new TextBlock { Text = text, FontSize = 15, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, above, 0, 0) };
        AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level1);
        return heading;
    }

    private static TextBlock Hint(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, Opacity = 0.8, Margin = new Thickness(0, 4, 0, 0) };
}
