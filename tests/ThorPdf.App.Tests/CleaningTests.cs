using System.IO;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using ThorPdf.App;
using ThorPdf.App.Engine;
using ThorPdf.Core;
using ThorPdf.Core.Ipc;
using ThorPdf.Engine.Tests;
using Xunit;

namespace ThorPdf.App.Tests;

/// <summary>«Limpiar datos ocultos» de punta a punta, en la ventana de verdad y con los motores aislados: lo elegido desaparece, lo visible queda, y si algo no se pudo quitar no se dice que terminó.</summary>
[Collection("Preferencias")]
public sealed class CleaningTests : ConversionWindow
{
    private const string Hidden = "CAPA-OCULTA-FICTICIA-3307", Loose = "CAPA-SUELTA-FICTICIA-5519";

    private string Target => Path.Combine(_dir, "Limpio.pdf");

    /// <summary>Tres páginas: la primera usa una capa apagada que hereda del documento, la segunda está girada y también la usa, y la tercera no.</summary>
    private static byte[] Layered(string catalog = "", params byte[][] extra) => MiniPdf.Build(
    [
        MiniPdf.Obj($"<< /Type /Catalog /Pages 2 0 R /OCProperties << /OCGs [7 0 R] /D << /OFF [7 0 R] >> >> {catalog} >>"),
        MiniPdf.Obj("<< /Type /Pages /Kids [3 0 R 4 0 R 5 0 R] /Count 3 /Resources << /Font << /F1 6 0 R >> /Properties << /Capa 7 0 R >> >> >>"),
        MiniPdf.Obj("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Contents 8 0 R >>"),
        MiniPdf.Obj("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Rotate 90 /Contents 8 0 R >>"),
        MiniPdf.Obj("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /Font << /F1 6 0 R >> >> /Contents 9 0 R >>"),
        MiniPdf.Obj("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>"),
        MiniPdf.Obj("<< /Type /OCG /Name (Capa) >>"),
        MiniPdf.Stream("", $"BT /F1 18 Tf 60 700 Td (A la vista) Tj ET 0.8 0.2 0.2 rg 60 400 200 150 re f /OC /Capa BDC BT /F1 18 Tf 60 600 Td ({Hidden}) Tj ET EMC"),
        MiniPdf.Stream("", "BT /F1 18 Tf 60 700 Td (Sin capas) Tj ET 0.2 0.2 0.8 rg 60 400 200 150 re f"),
        .. extra,
    ]);

    private (string Title, string Said, string Status) Clean(MainWindow w, string? choice = null)
    {
        string title = "", said = "";
        w.ChooseTarget = _ => Target;
        Answer<SanitizeDialog>(w, d =>
        {
            var layers = All<CheckBox>(d).Single(b => b.Content is TextBlock t && t.Text.Contains("capas", StringComparison.Ordinal));
            Assert.True(layers.IsEnabled && layers.IsChecked == true, "Con una capa oculta, quitarla viene elegido.");
            if (choice is not null) Assert.StartsWith(choice, ((TextBlock)layers.Content).Text, StringComparison.Ordinal);
            Click(d, "Limpiar y guardar como…");
        });
        bool read = false;
        Answer<ReportWindow>(w, d =>
        {
            (title, said, read) = (d.Title, string.Join('\n', All<TextBlock>(d).Select(t => t.Text)), true);
            d.Close();
        });
        typeof(MainWindow).GetMethod("Sanitize_Click", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(w, [w, new RoutedEventArgs()]);
        WpfThread.PumpUntil(() => read, "No apareció el informe de la limpieza.");
        WpfThread.Pump();
        return (title, said, ((TextBlock)w.FindName("StatusText")).Text);
    }

    /// <summary>Cuántos puntos de cada página no son blancos, y qué se encuentra al revisar la copia.</summary>
    private static (int[] Drawn, HiddenDataReport Report, string Text) Look(byte[] pdf)
    {
        var client = WpfThread.Wait(RenderClient.StartAsync(probeDirectory: null, CancellationToken.None));
        try
        {
            int pages = WpfThread.Wait(client.OpenAsync(pdf, null, CancellationToken.None)).PageCount;
            var drawn = new int[pages];
            for (int i = 0; i < pages; i++)
            {
                var page = WpfThread.Wait(client.RenderAsync(new RenderPageRequest(i, 400, 400, 0), CancellationToken.None));
                for (int p = page.Offset; p + 3 < page.Pixels.Length; p += 4) if (page.Pixels[p] < 230 || page.Pixels[p + 1] < 230 || page.Pixels[p + 2] < 230) drawn[i]++;
            }
            string text = string.Concat(Enumerable.Range(0, pages).Select(i => WpfThread.Wait(client.ExtractTextAsync(i, CancellationToken.None))));
            return (drawn, WpfThread.Wait(client.InspectHiddenAsync(CancellationToken.None)), text);
        }
        finally
        {
            WpfThread.Wait(client.DisposeAsync().AsTask());
        }
    }

    [Fact]
    public void TheHiddenLayerGoes_AndEveryPageLooksTheSame()
    {
        byte[] pdf = Layered();
        With(pdf, (w, _) =>
        {
            var (title, said, status) = Clean(w);
            Assert.Equal("Limpieza terminada", title);
            Assert.StartsWith("Documento limpio guardado", status, StringComparison.Ordinal);
            Assert.Contains("Verificación completa", said, StringComparison.Ordinal);
            Assert.DoesNotContain("en blanco", said, StringComparison.Ordinal);
        });
        byte[] copy = File.ReadAllBytes(Target);
        Assert.DoesNotContain(Hidden, Encoding.Latin1.GetString(copy), StringComparison.Ordinal);
        WpfThread.Run(() =>
        {
            var (had, has) = (Look(pdf), Look(copy));
            Assert.Equal((1, 1, 2), (had.Report.Layers, had.Report.HiddenLayers, had.Report.LayerPages.Length));
            Assert.Equal((0, 0, 0, false), (has.Report.Layers, has.Report.HiddenLayers, has.Report.LayerPages.Length, has.Report.Incomplete));
            Assert.Equal(3, has.Drawn.Length);
            for (int i = 0; i < 3; i++) Assert.InRange(has.Drawn[i], had.Drawn[i] * 0.95, had.Drawn[i] * 1.05); // ninguna en blanco, y con lo mismo a la vista
            Assert.Contains("Sin capas", has.Text, StringComparison.Ordinal); // la que no usa capas sigue siendo texto
        });
    }

    /// <summary>Una capa que sigue en el archivo aunque se pidió quitarla: la copia se entrega con el aviso, y nunca como terminada.</summary>
    [Theory]
    [InlineData(AppLanguage.Spanish)]
    [InlineData(AppLanguage.English)]
    public void WhatCouldNotBeRemoved_IsNeverCalledFinished(AppLanguage language)
    {
        byte[] pdf = Layered("/ViewerPreferences << /Guardado 10 0 R >>", MiniPdf.Stream("/Type /XObject /Subtype /Form /BBox [0 0 595 842] /OC 7 0 R", $"% {Loose}"));
        With(pdf, (w, _) =>
        {
            string title = "", said = "";
            if (language == AppLanguage.Spanish) (title, said) = Clean(w) is var c ? (c.Title, c.Said) : default;
            else
            {
                // El mismo resultado, dicho en inglés.
                Preferences.Language = language;
                Localization.Install();
                var made = WpfThread.Wait(CleanedAsync(pdf));
                var window = new ReportWindow(ReportWindow.CleaningTitle(made.Verification), Target, made) { Owner = w, ShowActivated = false };
                window.Show();
                WpfThread.Pump();
                (title, said) = (window.Title, string.Join('\n', All<TextBlock>(window).Select(t => t.Text)));
                window.Close();
            }
            bool spanish = language == AppLanguage.Spanish;
            Assert.Equal(spanish ? "La limpieza no se completó" : "Cleaning was not completed", title);
            Assert.DoesNotContain(spanish ? "Verificación completa" : "Full verification", said, StringComparison.Ordinal);
            Assert.Contains(spanish ? "capas" : "layers", said, StringComparison.Ordinal);
            if (spanish) Assert.StartsWith("La limpieza no se completó", ((TextBlock)w.FindName("StatusText")).Text, StringComparison.Ordinal);
        });
    }

    private static async Task<ProcessedDocument> CleanedAsync(byte[] pdf)
    {
        await using var client = await RenderClient.StartAsync(probeDirectory: null, CancellationToken.None);
        await client.OpenAsync(pdf, null, CancellationToken.None);
        return await client.SanitizeAsync(new SanitizeRequest(false, true, FormCleanup.Keep, true), CancellationToken.None);
    }

    /// <summary>Una capa oculta que ninguna página usa también se ofrece quitar: antes la ventana decía que no había.</summary>
    [Fact]
    public void ALayerNoPageUses_IsOfferedToo()
    {
        byte[] pdf = MiniPdf.Build(
        [
            MiniPdf.Obj("<< /Type /Catalog /Pages 2 0 R /OCProperties << /OCGs [6 0 R] /D << /OFF [6 0 R] >> >> >>"),
            MiniPdf.Obj("<< /Type /Pages /Kids [3 0 R] /Count 1 >>"),
            MiniPdf.Obj("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /Font << /F1 5 0 R >> >> /Contents 4 0 R >>"),
            MiniPdf.Stream("", "BT /F1 18 Tf 60 700 Td (A la vista) Tj ET"),
            MiniPdf.Obj("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>"),
            MiniPdf.Obj($"<< /Type /OCG /Name ({Loose}) >>"),
        ]);
        With(pdf, (w, _) => Assert.Equal("Limpieza terminada", Clean(w, "Quitar las capas (1)").Title));
        byte[] copy = File.ReadAllBytes(Target);
        Assert.DoesNotContain(Loose, Encoding.Latin1.GetString(copy), StringComparison.Ordinal);
        WpfThread.Run(() =>
        {
            var (_, report, text) = Look(copy);
            Assert.Equal(0, report.Layers);
            Assert.Contains("A la vista", text, StringComparison.Ordinal); // no hizo falta convertirla en imagen
        });
    }
}
