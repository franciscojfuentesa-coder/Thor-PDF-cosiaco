using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace ThorPdf.App;

/// <summary>Qué tan en serio va una pregunta: decide el icono, y si la acción lleva el color de peligro.</summary>
internal enum Weight
{
    Plain,
    Warning,

    /// <summary>Lo que se pierde no vuelve.</summary>
    Final,
}

/// <summary>
/// Las preguntas de THOR, con botones que dicen lo que hacen en vez de «Sí» y «No». Devuelve lo mismo que un mensaje de Windows, para que la respuesta signifique lo de siempre. Entrar elige lo que no
/// hace daño, salvo que se diga otra cosa; Esc y cerrar la ventana, cancelar.
/// </summary>
internal sealed class AskDialog : Window
{
    private MessageBoxResult _result;

    /// <param name="yes">Lo que se hace, con su letra: «_Guardar».</param>
    /// <param name="no">La otra respuesta; sin ella, solo se puede cancelar.</param>
    /// <param name="cancel">Con dos respuestas, si además se puede cancelar.</param>
    internal AskDialog(string text, string title, string yes, string? no = null, bool cancel = false, Weight weight = Weight.Warning, MessageBoxResult preferred = MessageBoxResult.None)
    {
        Title = "THOR PDF";
        AutomationProperties.SetName(this, title);
        SizeToContent = SizeToContent.WidthAndHeight;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        // Con una sola respuesta, no hacerlo es cancelar, y vale como el «No» de siempre.
        MessageBoxResult leave = cancel ? MessageBoxResult.Cancel : MessageBoxResult.No;
        _result = leave;
        if (preferred == MessageBoxResult.None) preferred = leave;

        var heading = Text(title);
        (heading.FontSize, heading.FontWeight) = (16, FontWeights.SemiBold);
        AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level1);
        var said = Text(text);
        said.Margin = new Thickness(0, 8, 0, 0);
        var icon = new TextBlock
        {
            Text = weight == Weight.Plain ? "\uE9CE" : "\uE7BA",
            FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
            FontSize = 26,
            Margin = new Thickness(0, 0, 16, 0),
        };
        icon.SetResourceReference(TextBlock.ForegroundProperty, weight == Weight.Plain ? "Thor.Accent" : "Thor.Danger");
        DockPanel.SetDock(icon, Dock.Left);
        var body = new DockPanel { Width = 460, Children = { icon, new StackPanel { Children = { heading, said } } } };

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0) };
        Add(yes, MessageBoxResult.Yes);
        if (no is not null) Add(no, MessageBoxResult.No);
        if (no is null || cancel) Add(L.T("Cancelar"), leave);
        Content = new StackPanel { Margin = new Thickness(20), Children = { body, buttons } };

        void Add(string label, MessageBoxResult result)
        {
            var button = new Button
            {
                Content = new AccessText { Text = label },
                IsCancel = result == leave,
                IsDefault = result == preferred,
                MinWidth = 96,
                Margin = new Thickness(buttons.Children.Count == 0 ? 0 : 8, 0, 0, 0),
            };
            string name = label.Replace("_", "", StringComparison.Ordinal);
            AutomationProperties.SetName(button, name);
            if (result == preferred)
            {
                button.SetResourceReference(StyleProperty, "AccentButtonStyle");
                AutomationProperties.SetHelpText(button, $"{title}. {text}"); // el lector anuncia lo que recibe el foco: así dice también qué se pregunta
                Loaded += (_, _) => button.Focus();
            }
            else if (weight == Weight.Final && result == MessageBoxResult.Yes) button.SetResourceReference(ForegroundProperty, "Thor.Danger");
            button.Click += (_, _) =>
            {
                _result = result;
                Close();
            };
            buttons.Children.Add(button);
        }
    }

    internal MessageBoxResult Result => _result;

    private static TextBlock Text(string text)
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        block.SetResourceReference(TextBlock.ForegroundProperty, "Thor.Text");
        return block;
    }

    /// <summary>¿Se hace o no? Entrar elige cancelar, salvo que hacerlo sea lo esperado (<paramref name="expected"/>).</summary>
    public static bool Confirm(Window owner, string text, string title, string action, Weight weight = Weight.Warning, bool expected = false, string? refuse = null) =>
        Choose(owner, text, title, action, refuse, weight: weight, preferred: expected ? MessageBoxResult.Yes : MessageBoxResult.None) == MessageBoxResult.Yes;

    public static MessageBoxResult Choose(Window owner, string text, string title, string yes, string? no = null, bool cancel = false, Weight weight = Weight.Warning, MessageBoxResult preferred = MessageBoxResult.None)
    {
        var ask = new AskDialog(text, title, yes, no, cancel, weight, preferred);
        if (owner.IsVisible && new WindowInteropHelper(owner).Handle != 0) ask.Owner = owner;
        else ask.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        (weight == Weight.Plain ? System.Media.SystemSounds.Asterisk : System.Media.SystemSounds.Exclamation).Play();
        ask.ShowDialog();
        return ask._result;
    }
}
