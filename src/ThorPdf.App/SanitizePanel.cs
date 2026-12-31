using System.Windows;
using System.Windows.Controls;
using ThorPdf.Core.Ipc;

namespace ThorPdf.App;

/// <summary>Los datos ocultos que se encontraron y qué hacer con ellos. Lo usan «Limpiar datos ocultos» y «Revisar antes de compartir».</summary>
internal sealed class SanitizePanel : StackPanel
{
    private readonly CheckBox _comments;
    private readonly CheckBox _outline;
    private readonly RadioButton _formKeep = new() { Content = L.T("Conservar los campos y lo escrito en ellos"), IsChecked = true, GroupName = "form" };
    private readonly RadioButton _formClear = new() { Content = L.T("Vaciar los campos (borra lo escrito, las casillas marcadas y las firmas)"), GroupName = "form" };
    private readonly RadioButton _formFlatten = new() { Content = L.T("Fijar lo escrito en la página y quitar el formulario (también fija los comentarios que queden)"), GroupName = "form" };
    private readonly CheckBox _layers;
    private readonly HiddenDataReport _report;

    public SanitizePanel(HiddenDataReport report, bool mayAnnotate, bool mayFill)
    {
        _report = report;
        var found = new StackPanel { Margin = new Thickness(12, 4, 0, 0) };
        void Add(StackPanel panel, string text) => panel.Children.Add(new TextBlock { Text = "• " + text, TextWrapping = TextWrapping.Wrap, MaxWidth = 520, HorizontalAlignment = HorizontalAlignment.Left });
        if (report.InfoFields.Length == 0) Add(found, L.T("Información del documento: vacía."));
        foreach (var f in report.InfoFields) Add(found, f);
        Add(found, report.HasXmp ? L.T("Metadatos XMP.") : report.Incomplete ? L.T("Metadatos XMP: no se pudo revisar todo el archivo.") : L.T("Metadatos XMP: no hay."));
        if (report.PrivateData > 0) Add(found, L.F($"Datos privados de aplicaciones de edición ({report.PrivateData})."));
        if (report.Attachments > 0) Add(found, L.F($"{report.Attachments} archivo(s) adjunto(s)."));
        if (report.Scripts > 0) Add(found, L.F($"{report.Scripts} script(s) de JavaScript."));
        Add(found, L.T("Acciones automáticas (al abrir o al pasar por la página) y acciones de enlaces que no sean ir a una página o a una web."));
        if (report.HasForm) Add(found, L.T("Scripts del formulario."));

        _comments = new CheckBox
        {
            Content = !mayAnnotate ? L.T("Quitar también los comentarios (su autor no lo permite)") : report.Comments > 0 ? L.F($"Quitar también los comentarios ({report.Comments}): resaltados, notas, dibujos, sellos y firmas manuscritas") : L.T("Quitar también los comentarios (no hay)"),
            IsChecked = mayAnnotate && report.Comments > 0,
            IsEnabled = mayAnnotate && report.Comments > 0,
            Margin = new Thickness(0, 12, 0, 0),
        };
        _outline = new CheckBox
        {
            Content = report.OutlineItems > 0 ? L.F($"Conservar el índice ({report.OutlineItems} entradas)") : L.T("Conservar el índice (no hay)"),
            IsChecked = report.OutlineItems > 0,
            IsEnabled = report.OutlineItems > 0,
            Margin = new Thickness(0, 6, 0, 0),
        };

        var formPanel = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        if (report.HasForm)
        {
            formPanel.Children.Add(new TextBlock
            {
                Text = report.FilledFields > 0 ? L.F($"Formulario: {report.FilledFields} campo(s) con datos escritos o marcados.") : L.T("Formulario: sin datos escritos."),
                FontWeight = FontWeights.SemiBold,
            });
            foreach (var r in new[] { _formKeep, _formClear, _formFlatten })
            {
                r.Margin = new Thickness(12, 4, 0, 0);
                r.IsEnabled = r == _formKeep || (r == _formClear ? mayFill : mayAnnotate); // fijarlo también fija los comentarios
                formPanel.Children.Add(r);
            }
        }

        _layers = new CheckBox
        {
            Content = report.LayerPages.Length > 0
                ? L.F($"Quitar el contenido de las capas ocultas: convierte en imagen {report.LayerPages.Length} página(s) con capas (su texto ya no se podrá seleccionar)")
                // Ninguna página las usa, o no se encontró cuál: su contenido puede seguir en el archivo. Si algo queda, el informe lo dice.
                : report.Layers > 0 ? L.F($"Quitar las capas ({report.Layers}): no se encontró ninguna página que las use")
                : L.T("Quitar capas ocultas (no hay)"),
            IsChecked = mayAnnotate && report.HiddenLayers > 0,
            IsEnabled = mayAnnotate && (report.LayerPages.Length > 0 || report.Layers > 0),
            Margin = new Thickness(0, 12, 0, 0),
        };
        var layerInfo = new TextBlock
        {
            Text = report.Layers > 0 ? L.F($"El documento tiene {report.Layers} capa(s), {report.HiddenLayers} oculta(s) al abrir: lo que está en una capa oculta no se ve, pero sigue en el archivo.") : "",
            TextWrapping = TextWrapping.Wrap, MaxWidth = 520, HorizontalAlignment = HorizontalAlignment.Left, Opacity = 0.75, Margin = new Thickness(24, 2, 0, 0),
            Visibility = report.Layers > 0 ? Visibility.Visible : Visibility.Collapsed,
        };

        var warnings = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        if (report.Signatures > 0)
        {
            warnings.Children.Add(new TextBlock
            {
                Text = L.F($"⚠ Firma digital: el documento tiene {report.Signatures} firma(s). Cualquier cambio, también esta limpieza, hace que la firma " +
                       $"deje de ser válida en la copia. Si necesita conservar la firma válida, comparta el original."),
                TextWrapping = TextWrapping.Wrap, MaxWidth = 520, HorizontalAlignment = HorizontalAlignment.Left, Foreground = ThemeBrushes.Warning, FontWeight = FontWeights.SemiBold,
            });
        }
        if (report.NotAnalyzed.Length > 0)
        {
            warnings.Children.Add(new TextBlock { Text = L.T("No analizado o no revisado:"), FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 8, 0, 0) });
            var notes = new StackPanel { Margin = new Thickness(12, 2, 0, 0) };
            foreach (string n in report.NotAnalyzed) Add(notes, L.M(n));
            warnings.Children.Add(notes);
        }

        foreach (var part in new UIElement[] { found, _comments, _outline, formPanel, _layers, layerInfo, warnings }) Children.Add(part);
        foreach (var option in new System.Windows.Controls.Primitives.ToggleButton[] { _comments, _outline, _layers, _formKeep, _formClear, _formFlatten }) Wrap(option);
    }

    /// <summary>Que el texto largo siga en otro renglón en vez de cortarse en el borde de la ventana.</summary>
    private static void Wrap(ContentControl option)
    {
        if (option.Content is not string text) return;
        option.Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        System.Windows.Automation.AutomationProperties.SetName(option, text);
    }

    public bool RemovesComments => _comments.IsChecked == true;

    public SanitizeRequest Request => new(_comments.IsChecked == true, _outline.IsChecked == true,
        !_report.HasForm ? FormCleanup.Keep : _formClear.IsChecked == true ? FormCleanup.ClearValues : _formFlatten.IsChecked == true ? FormCleanup.Flatten : FormCleanup.Keep,
        _layers.IsChecked == true);
}
