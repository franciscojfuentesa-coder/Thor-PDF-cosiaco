using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Threading;
using ThorPdf.Core;

namespace ThorPdf.App;

/// <summary>
/// Esc con el botón del ratón apretado. WPF entrega cada tecla al elemento que tiene el teclado; si en ese momento no lo tiene ninguno, o la tecla se la queda otra cosa (un menú que se
/// cierra, un método de escritura), la ventana no se entera y lo arrastrado sigue pegado al cursor. Por eso, solo mientras se arrastra, se le pregunta además a Windows si Esc está pulsada.
/// </summary>
public partial class MainWindow
{
    private const int VK_ESCAPE = 0x1B;

    private DispatcherTimer? _escWatch;

    /// <summary>El arrastre ya se canceló con esta pulsación: si la tecla llega después, o se repite por seguir apretada, no debe cerrar además la herramienta.</summary>
    private bool _escSpent;

    /// <summary>Hay algo pegado al cursor.</summary>
    private bool IsDraggingSomething => _moveBorder is not null || _drawBorder is not null || _dragText is not null || _dragImage is not null;

    /// <summary>Se apretó el botón: desde ahora y hasta que se suelte.</summary>
    private void WatchEsc()
    {
        _ = GetAsyncKeyState(VK_ESCAPE); // olvida una pulsación de antes
        _escSpent = false;
        if (_escWatch is null)
        {
            _escWatch = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(30) };
            _escWatch.Tick += (_, _) => LookForEsc();
        }
        _escWatch.Start();
    }

    private void StopWatchingEsc() => _escWatch?.Stop();

    private void LookForEsc()
    {
        bool pressed = GetAsyncKeyState(VK_ESCAPE) != 0; // apretada ahora, o entre una mirada y otra
        if (Mouse.LeftButton != MouseButtonState.Pressed && !pressed)
        {
            StopWatchingEsc();
            _escSpent = false;
            return;
        }
        if (!pressed || !IsDraggingSomething) return;
        if (!CancelWithEsc()) return;
        _escSpent = true;
        if (IsBeta) StatusText.Text += $" (beta: Esc llegó por el segundo camino; teclado en {Keyboard.FocusedElement?.GetType().Name ?? "ninguna parte"})";
    }

    /// <summary>Cancela lo que se arrastra. Es lo mismo por los dos caminos.</summary>
    private bool CancelWithEsc()
    {
        if (CancelTabDrag() || CancelDragWithEsc()) return true;
        if (_dragImage is not null)
        {
            CancelImageDrag();
            StatusText.Text = L.T("La imagen quedó donde estaba.");
            return true;
        }
        if (_drawBorder is null) return false;
        CancelDrawing();
        SetTool(AnnotTool.None);
        return true;
    }

    private static bool IsBeta { get; } =
        typeof(MainWindow).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0].Contains('-') == true;

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);
}
