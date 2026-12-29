using System.Windows;
using System.Windows.Controls;
using ThorPdf.Core.Ipc;

namespace ThorPdf.App;

/// <summary>
/// Informe previo de la limpieza: lo que se encontró y se quitará, las opciones (comentarios, índice, formulario, capas
/// ocultas), los avisos (firmas digitales) y lo que no se pudo analizar. Devuelve las opciones elegidas.
/// </summary>
public sealed class SanitizeDialog : Window
{
    private readonly SanitizePanel _panel;

    private SanitizeDialog(string title, HiddenDataReport report, bool mayAnnotate = true, bool mayFill = true)
    {
        Title = L.T("Limpiar datos ocultos");
        SizeToContent = SizeToContent.WidthAndHeight;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        _panel = new SanitizePanel(report, mayAnnotate, mayFill);

        var ok = new Button { Content = L.T("Limpiar y guardar como…"), IsDefault = true, MinWidth = 160, Margin = new Thickness(0, 0, 8, 0) };
        ok.Click += (_, _) => DialogResult = true;
        var cancel = new Button { Content = L.T("Cancelar"), IsCancel = true, MinWidth = 88 };

        Content = new StackPanel
        {
            Margin = new Thickness(20),
            Children =
            {
                new TextBlock { Text = L.F($"«{title}» contiene estos datos, que se quitarán:"), FontWeight = FontWeights.SemiBold },
                _panel,
                new TextBlock
                {
                    Text = L.T("El resultado se guarda como un archivo nuevo; el original no se modifica. Al terminar verá un informe de lo " +
                           "que se hizo y de lo que se pudo verificar en la copia."),
                    TextWrapping = TextWrapping.Wrap, MaxWidth = 520, HorizontalAlignment = HorizontalAlignment.Left, Opacity = 0.75, Margin = new Thickness(0, 12, 0, 0),
                },
                new StackPanel
                {
                    Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0),
                    Children = { ok, cancel },
                },
            },
        };
    }

    public static SanitizeRequest? Ask(Window owner, string title, HiddenDataReport report, bool mayAnnotate, bool mayFill)
    {
        var dialog = new SanitizeDialog(title, report, mayAnnotate, mayFill) { Owner = owner };
        return dialog.ShowDialog() == true ? dialog._panel.Request : null;
    }
}
