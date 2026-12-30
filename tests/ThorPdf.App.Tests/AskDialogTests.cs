using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ThorPdf.App;
using ThorPdf.Core;
using Xunit;

namespace ThorPdf.App.Tests;

/// <summary>Las preguntas de THOR: qué elige Entrar, qué elige Esc, y que ninguna vuelva a decir solo «Sí» o «No».</summary>
[Collection("Preferencias")]
public sealed class AskDialogTests : ConversionWindow
{
    private const string Enter = "\r", Esc = "\u001B";

    private static List<Button> Buttons(Window w) => [.. Find(w)];

    private static IEnumerable<Button> Find(DependencyObject at)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(at); i++)
        {
            var child = VisualTreeHelper.GetChild(at, i);
            if (child is Button button) yield return button;
            else foreach (var inside in Find(child)) yield return inside;
        }
    }

    /// <summary>Abre la pregunta como en el programa, detenida esperando, y le manda esa tecla.</summary>
    private static MessageBoxResult Press(AskDialog ask, string key)
    {
        // Por aquí llegan también las teclas de verdad: Entrar y Esc son las letras del botón destacado y del que cancela.
        ask.ContentRendered += (_, _) => ask.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, () => AccessKeyManager.ProcessKey(PresentationSource.FromVisual(ask), key, false));
        ask.ShowDialog();
        return ask.Result;
    }

    [Fact]
    public void Enter_AndEsc_AreTheSafeAnswers() => WpfThread.Run(() =>
    {
        Localization.Install();
        ThorTheme.Refresh(Application.Current);
        AskDialog Final() => new("Se reemplazarán.", "Reemplazar", "_Reemplazar", weight: Weight.Final);
        Assert.Equal(MessageBoxResult.No, Press(Final(), Enter));
        Assert.Equal(MessageBoxResult.No, Press(Final(), Esc));
        Assert.Equal(MessageBoxResult.Yes, Press(Final(), "R")); // la letra subrayada
        AskDialog Save() => new("¿Guardar?", "Cambios sin guardar", "_Guardar", "_No guardar", cancel: true, preferred: MessageBoxResult.Yes);
        Assert.Equal(MessageBoxResult.Yes, Press(Save(), Enter));
        Assert.Equal(MessageBoxResult.Cancel, Press(Save(), Esc));
        AskDialog Open() => new("PDF creado.", "Crear PDF", "_Abrir", "Ahora _no", weight: Weight.Plain, preferred: MessageBoxResult.Yes);
        Assert.Equal(MessageBoxResult.Yes, Press(Open(), Enter));
        Assert.Equal(MessageBoxResult.No, Press(Open(), Esc));
    });

    [Fact]
    public void EachButton_GivesItsAnswer_AndSaysItsName() => WpfThread.Run(() =>
    {
        Localization.Install();
        ThorTheme.Refresh(Application.Current);
        (string Name, MessageBoxResult Result)[] expected = [("Guardar", MessageBoxResult.Yes), ("No guardar", MessageBoxResult.No), ("Cancelar", MessageBoxResult.Cancel)];
        for (int i = 0; i < expected.Length; i++)
        {
            var ask = new AskDialog("«Contrato.pdf» tiene cambios sin guardar.\n\n¿Desea guardarlos antes de cerrar?", "Cambios sin guardar", "_Guardar", "_No guardar", cancel: true, preferred: MessageBoxResult.Yes);
            ask.Show();
            WpfThread.Pump();
            if (i == 0) SaveProblemDialogTests.Picture(ask, "pregunta-guardar");
            var buttons = Buttons(ask);
            Assert.Equal(expected.Select(e => e.Name), buttons.Select(AutomationProperties.GetName));
            Assert.Equal("Cambios sin guardar", AutomationProperties.GetName(ask));
            Assert.Contains("Contrato.pdf", AutomationProperties.GetHelpText(buttons[0]), StringComparison.Ordinal);
            Click(ask, expected[i].Name);
            WpfThread.Pump();
            Assert.False(ask.IsVisible);
            Assert.Equal(expected[i].Result, ask.Result);
        }
        var final = new AskDialog("Ese archivo está abierto en otra pestaña y se reemplazará.\n\n¿Desea continuar?", "Reemplazar archivo", "_Reemplazar", weight: Weight.Final);
        final.Show();
        WpfThread.Pump();
        SaveProblemDialogTests.Picture(final, "pregunta-definitiva");
        Assert.Equal([false, true], Buttons(final).Select(b => b.IsDefault)); // lo definitivo no se acepta con Entrar
        final.Close();
        Assert.Equal(MessageBoxResult.No, final.Result);
    });
}
