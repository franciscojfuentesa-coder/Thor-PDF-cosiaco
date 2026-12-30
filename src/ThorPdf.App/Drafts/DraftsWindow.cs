using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using ThorPdf.App.ViewModels;

namespace ThorPdf.App.Drafts;

/// <summary>Qué se eligió. Sin nada que recuperar ni descartar, quedan para la próxima vez.</summary>
internal sealed record DraftAnswer(IReadOnlyList<SavedDraft> Recover, bool Discard = false);

/// <summary>Los documentos que tenían cambios sin guardar cuando THOR se cerró de golpe. «Ahora no» y Esc no borran nada.</summary>
internal sealed class DraftsWindow : Window
{
    private readonly List<(CheckBox Box, SavedDraft Draft)> _items = [];
    private readonly Button _recover;

    public DraftsWindow(IReadOnlyList<SavedDraft> drafts, int unreadable, DateTime now)
    {
        Title = "THOR PDF";
        Width = 560;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        SetResourceReference(BackgroundProperty, "Thor.Base");
        SetResourceReference(ForegroundProperty, "Thor.Text");
        AutomationProperties.SetName(this, L.T("Recuperar cambios"));

        var heading = Text(L.T("Recuperar cambios sin guardar"));
        (heading.FontSize, heading.FontWeight) = (18, FontWeights.SemiBold);
        AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level1);
        string say = L.T("THOR se cerró antes de que los guardara. Sus archivos están como los dejó: si recupera los cambios, revíselos y guarde cada documento.");
        var intro = Text(say);
        intro.Margin = new Thickness(0, 8, 0, 12);

        var list = new StackPanel();
        foreach (var draft in drafts)
        {
            string name = Path.GetFileName(draft.Info.Path);
            string when = L.F($"Último cambio: {Dates.Recent(draft.Written.ToLocalTime(), now)}");
            string where = draft.Exists ? RecentEntry.FriendlyFolder(Path.GetDirectoryName(draft.Info.Path) ?? "") : L.T("El archivo ya no está en ese lugar");
            var title = Text(name);
            title.FontWeight = FontWeights.SemiBold;
            var detail = Text($"{when} · {where}");
            detail.FontSize = 12;
            detail.SetResourceReference(TextBlock.ForegroundProperty, draft.Exists ? "Thor.SubText" : "Thor.Danger");
            var box = new CheckBox
            {
                IsChecked = draft.Exists,
                IsEnabled = draft.Exists,
                Margin = new Thickness(0, 0, 0, 10),
                VerticalContentAlignment = VerticalAlignment.Top,
                Content = new StackPanel { Children = { title, detail } },
                ToolTip = draft.Info.Path,
            };
            ToolTipService.SetShowOnDisabled(box, true);
            AutomationProperties.SetName(box, $"{name}. {when}. {where}");
            box.Checked += (_, _) => Refresh();
            box.Unchecked += (_, _) => Refresh();
            _items.Add((box, draft));
            list.Children.Add(box);
        }
        var card = new Border { CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1), Padding = new Thickness(16, 14, 16, 4), Child = new ScrollViewer { Content = list, MaxHeight = 320, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false } };
        card.SetResourceReference(Border.BackgroundProperty, "Thor.Surface");
        card.SetResourceReference(Border.BorderBrushProperty, "Thor.Border");

        var body = new StackPanel { Children = { heading, intro, card } };
        if (unreadable > 0)
        {
            var note = Text(unreadable == 1 ? L.T("Hay otro borrador que no se puede leer: está dañado o es de otra versión. Se borrará solo.") : L.F($"Hay otros {unreadable} borradores que no se pueden leer: están dañados o son de otra versión. Se borrarán solos."));
            (note.FontSize, note.Margin) = (12, new Thickness(0, 8, 0, 0));
            note.SetResourceReference(TextBlock.ForegroundProperty, "Thor.SubText");
            body.Children.Add(note);
        }

        _recover = Button(L.T("_Recuperar"), new Thickness(0));
        _recover.IsDefault = true;
        _recover.SetResourceReference(StyleProperty, "AccentButtonStyle");
        AutomationProperties.SetHelpText(_recover, say);
        _recover.Click += (_, _) => Finish(new DraftAnswer([.. _items.Where(i => i.Box.IsChecked == true).Select(i => i.Draft)]));
        var later = Button(L.T("_Ahora no"), new Thickness(8, 0, 0, 0));
        later.IsCancel = true;
        later.ToolTip = L.T("Quedan guardados y THOR los ofrece otra vez, hasta que venzan.");
        later.Click += (_, _) => Finish(new DraftAnswer([]));
        var discard = Button(L.T("_Descartar todos"), new Thickness(0));
        discard.SetResourceReference(ForegroundProperty, "Thor.Danger");
        discard.Click += (_, _) =>
        {
            if (Confirm(L.T("Se borran los borradores y esos cambios ya no se podrán recuperar. Los archivos quedan como están."), L.T("Descartar los cambios"), L.T("_Descartar"))) Finish(new DraftAnswer([], Discard: true));
        };
        var buttons = new DockPanel { Margin = new Thickness(0, 20, 0, 0) };
        var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { _recover, later } };
        DockPanel.SetDock(discard, Dock.Left);
        buttons.Children.Add(discard);
        buttons.Children.Add(right);
        body.Children.Add(buttons);
        body.Margin = new Thickness(20);
        Content = body;
        Confirm = (text, title, action) => AskDialog.Confirm(this, text, title, action, Weight.Final);
        Refresh();
        Loaded += (_, _) => (_recover.IsEnabled ? _recover : later).Focus();
    }

    internal DraftAnswer Answer { get; private set; } = new([]);

    internal Func<string, string, string, bool> Confirm { get; set; }

    private void Refresh() => _recover.IsEnabled = _items.Any(i => i.Box.IsChecked == true);

    private void Finish(DraftAnswer answer)
    {
        Answer = answer;
        Close();
    }

    private static Button Button(string label, Thickness margin)
    {
        var button = new Button { Content = new AccessText { Text = label }, MinWidth = 104, Margin = margin };
        AutomationProperties.SetName(button, label.Replace("_", "", StringComparison.Ordinal));
        return button;
    }

    private static TextBlock Text(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };

    public static DraftAnswer Ask(Window owner, IReadOnlyList<SavedDraft> drafts, int unreadable)
    {
        var window = new DraftsWindow(drafts, unreadable, DateTime.Now) { Owner = owner };
        window.ShowDialog();
        return window.Answer;
    }
}
