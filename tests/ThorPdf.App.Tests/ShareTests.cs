using System.IO;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using ThorPdf.App;
using ThorPdf.App.Engine;
using ThorPdf.App.ViewModels;
using ThorPdf.Core;
using ThorPdf.Core.Ipc;
using ThorPdf.Core.Sharing;
using ThorPdf.Engine.Tests;
using Xunit;

namespace ThorPdf.App.Tests;

/// <summary>«Revisar antes de compartir» de punta a punta, en la ventana de verdad y con los motores aislados.</summary>
[Collection("Preferencias")]
public sealed class ShareTests : ConversionWindow
{
    private string Target => Path.Combine(_dir, "Para compartir.pdf");

    private static T Get<T>(object target, string field) => (T)target.GetType().GetField(field, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(target)!;

    private static List<ShareItem> Rows(ShareDialog d) => [.. All<ListBox>(d).Single().Items.Cast<ShareItem>()];

    private void Review(MainWindow w, Action<ShareDialog> choose, Action<ReportWindow>? read = null, bool finishes = true)
    {
        w.ChooseTarget = _ => Target;
        Answer(w, choose);
        if (finishes) Answer<ReportWindow>(w, d =>
        {
            try { read?.Invoke(d); }
            finally { d.Close(); }
        });
        WpfThread.Wait(w.ReviewToShareAsync());
    }

    private static List<HiddenItem> Left(byte[] pdf, string? password = null)
    {
        var client = WpfThread.Wait(RenderClient.StartAsync(probeDirectory: null, CancellationToken.None));
        try
        {
            int pages = WpfThread.Wait(client.OpenAsync(pdf, password, CancellationToken.None)).PageCount;
            return [.. Enumerable.Range(0, pages).SelectMany(p => WpfThread.Wait(client.FindHiddenContentAsync(p, CancellationToken.None)).Items)];
        }
        finally
        {
            WpfThread.Wait(client.DisposeAsync().AsTask());
        }
    }

    [Fact]
    public void WhatWasOnlyCovered_IsShown_AndIsNotInTheCopy() => With(MiniPdf.ToShare(), (w, doc) =>
    {
        string said = "";
        Review(w, d =>
        {
            SaveProblemDialogTests.Picture(d, "revisar-antes-de-compartir");
            // Lo tapado viene marcado; lo que puede ser normal lo decide la persona.
            Assert.Equal([(MiniPdf.CoveredSecret, true), (MiniPdf.CommentSecret, true), (MiniPdf.LayerSecret, false), ("Texto blanco", false)], Rows(d).Select(r => (r.Finding.Item.Text, r.Hide)));
            var list = All<ListBox>(d).Single();
            list.SelectedIndex = 3;
            WpfThread.PumpUntil(() => doc.CurrentPage == 2, "No se mostró la página del hallazgo.");
            foreach (var row in Rows(d)) row.Hide = true;
            Click(d, "Crear copia para compartir…");
        }, d =>
        {
            SaveProblemDialogTests.Picture(d, "informe-para-compartir");
            said = string.Join('\n', All<TextBlock>(d).Select(t => t.Text));
        });
        Assert.DoesNotContain("ATENCIÓN", said, StringComparison.Ordinal);
        Assert.Contains("Se volvieron a revisar las páginas", said, StringComparison.Ordinal);
        byte[] copy = File.ReadAllBytes(Target);
        Assert.Empty(Left(copy));
        string raw = Encoding.Latin1.GetString(copy);
        foreach (string secret in new[] { MiniPdf.CoveredSecret, MiniPdf.CommentSecret, MiniPdf.LayerSecret, MiniPdf.AttachmentSecret, MiniPdf.AuthorSecret }) Assert.DoesNotContain(secret, raw, StringComparison.Ordinal);
    });

    /// <summary>Si se deja sin marcar lo que tapaba un comentario y los comentarios se quitan, hay que decirlo: ahora se lee.</summary>
    [Fact]
    public void WhatStays_OrComesIntoView_IsInTheReport() => With(MiniPdf.ToShare(), (w, _) =>
    {
        string said = "";
        Review(w, d =>
        {
            foreach (var row in Rows(d)) row.Hide = false;
            Click(d, "Crear copia para compartir…");
        }, d => said = string.Join('\n', All<TextBlock>(d).Select(t => t.Text)));
        Assert.Contains($"quedó a la vista «{MiniPdf.CommentSecret}»", said, StringComparison.Ordinal);
        Assert.Contains("no se marcó: «Texto blanco»", said, StringComparison.Ordinal);
    });

    [Fact]
    public void Cancelling_LeavesNothing() => With(MiniPdf.ToShare(), (w, doc) =>
    {
        Review(w, d => Click(d, "Cancelar"), finishes: false);
        Assert.False(File.Exists(Target));
        Assert.False(doc.HasUnsavedChanges);
        Assert.False(Get<bool>(w, "_organizing"));
    });

    /// <summary>Con contraseña en el original: la copia la lleva solo si se pide, y si no, se avisa.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AProtectedOriginal_IsNotLeftOpenInSilence(bool protect)
    {
        byte[] locked = [];
        WpfThread.Run(() =>
        {
            var client = WpfThread.Wait(RenderClient.StartAsync(probeDirectory: null, CancellationToken.None));
            WpfThread.Wait(client.OpenAsync(MiniPdf.ToShare(), null, CancellationToken.None));
            // Solo restricciones: se abre sin preguntar, y para ocultar hace falta la contraseña de permisos.
            locked = WpfThread.Wait(client.ProtectAsync(new ProtectRequest("", "permisos-ficticios", true, true, true, true, true, true), CancellationToken.None));
            WpfThread.Wait(client.DisposeAsync().AsTask());
        });
        With(locked, (w, doc) =>
        {
            Assert.True(doc.IsEncrypted);
            string said = "";
            if (!doc.HasFullAccess) Answer<PasswordDialog>(w, d =>
            {
                All<PasswordBox>(d).First().Password = "permisos-ficticios";
                Press(All<Button>(d).First(b => b.IsDefault));
            });
            Review(w, d =>
            {
                var box = Get<CheckBox>(d, "_protect");
                Assert.True(box.IsChecked); // viene marcado, porque el original está protegido
                box.IsChecked = protect;
                if (protect) Answer<ProtectDialog>(w, p =>
                {
                    Get<PasswordBox>(p, "_open").Password = "clave-ficticia-1";
                    Get<PasswordBox>(p, "_openConfirm").Password = "clave-ficticia-1";
                    Click(p, "Proteger y guardar como…");
                });
                Click(d, "Crear copia para compartir…");
            }, d => said = string.Join('\n', All<TextBlock>(d).Select(t => t.Text)));
            Assert.Equal(!protect, said.Contains("y esta copia no.", StringComparison.Ordinal));
            byte[] copy = File.ReadAllBytes(Target);
            if (protect) Assert.Throws<EngineErrorException>(() => Left(copy));
            Assert.DoesNotContain(Left(copy, protect ? "clave-ficticia-1" : null), i => i.Reason == HiddenReason.Covered);
        });
    }
}
