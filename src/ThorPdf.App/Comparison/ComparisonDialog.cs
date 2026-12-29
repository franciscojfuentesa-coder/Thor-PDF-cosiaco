using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Microsoft.Win32;

namespace ThorPdf.App;

/// <summary>Qué dos documentos se comparan y cuál es el anterior. Ofrece los que ya están abiertos; si hay dos, los deja elegidos por fecha.</summary>
internal sealed class ComparisonDialog : Window
{
    private readonly ComboBox _old = Files(), _new = Files();
    private readonly TextBlock _error = PageDialogParts.Error(), _unsaved = PageDialogParts.Note("");
    private readonly HashSet<string> _changed;

    public (string Old, string New)? Choice { get; private set; }

    /// <summary>Para elegir un archivo del disco (las pruebas lo reemplazan).</summary>
    internal Func<string?>? AskFile { get; set; }

    /// <param name="open">Los documentos abiertos, el que se está leyendo primero.</param>
    /// <param name="changed">Los que tienen cambios sin guardar.</param>
    public ComparisonDialog(IReadOnlyList<string> open, IEnumerable<string> changed)
    {
        PageDialogParts.Prepare(this, L.T("Comparar documentos"));
        _changed = new HashSet<string>(changed, StringComparer.OrdinalIgnoreCase);
        foreach (string path in open) Add(path);

        var compare = new Button { Content = L.T("Comparar"), IsDefault = true };
        compare.Click += (_, _) => Accept();
        var swap = new Button { Content = L.T("Intercambiar"), ToolTip = L.T("El anterior pasa a ser el nuevo, y al revés"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 10, 0, 0) };
        swap.Click += (_, _) => (_old.SelectedItem, _new.SelectedItem) = (_new.SelectedItem, _old.SelectedItem);
        Content = new StackPanel
        {
            Margin = new Thickness(20),
            Children =
            {
                new TextBlock { Text = L.T("Muestra qué cambió entre dos versiones de un documento."), TextWrapping = TextWrapping.Wrap, MaxWidth = 440, HorizontalAlignment = HorizontalAlignment.Left },
                Choose(L.T("Documento anterior:"), _old), Choose(L.T("Documento nuevo:"), _new), swap, _unsaved, _error,
                PageDialogParts.Buttons(compare, new Button { Content = L.T("Cancelar"), IsCancel = true }),
            },
        };
        _old.SelectionChanged += (_, _) => Told();
        _new.SelectionChanged += (_, _) => Told();
        if (open.Count == 1) _new.SelectedIndex = 0; // lo que se está leyendo suele ser lo último
        else if (open.Count == 2)
        {
            int older = Written(open[0]) <= Written(open[1]) ? 0 : 1;
            (_old.SelectedIndex, _new.SelectedIndex) = (older, 1 - older);
        }
        Told();
    }

    internal ComboBox OldFile => _old;
    internal ComboBox NewFile => _new;
    internal string Problem => _error.Text;
    internal string Warning => _unsaved.Text;

    private static ComboBox Files() => new() { Width = 300, DisplayMemberPath = nameof(FileChoice.Name) };

    private sealed record FileChoice(string Path)
    {
        public string Name => System.IO.Path.GetFileName(Path);
        public override string ToString() => Name;
    }

    private StackPanel Choose(string label, ComboBox box)
    {
        var row = PageDialogParts.Row(label, box);
        var browse = new Button { Content = L.T("Buscar…"), Margin = new Thickness(8, 0, 0, 0), MinWidth = 88 };
        AutomationProperties.SetName(browse, L.T("Buscar…") + " " + label.TrimEnd(':'));
        browse.Click += (_, _) => Browse(box);
        row.Children.Add(browse);
        box.SetBinding(ToolTipProperty, new System.Windows.Data.Binding("SelectedItem.Path") { Source = box });
        return row;
    }

    internal void Browse(ComboBox box)
    {
        string? path = AskFile is { } ask ? ask() : FromDisk();
        if (path is not null) box.SelectedItem = Add(path);
    }

    private string? FromDisk()
    {
        var dialog = new OpenFileDialog { Filter = L.T("Documentos PDF (*.pdf)|*.pdf"), Title = L.T("Elija el PDF que quiere comparar") };
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }

    private FileChoice Add(string path)
    {
        if (_old.Items.OfType<FileChoice>().FirstOrDefault(f => string.Equals(f.Path, path, StringComparison.OrdinalIgnoreCase)) is { } known) return known;
        var file = new FileChoice(path);
        _old.Items.Add(file);
        _new.Items.Add(file);
        return file;
    }

    private static DateTime Written(string path)
    {
        try { return File.GetLastWriteTimeUtc(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return DateTime.MaxValue; }
    }

    private void Told()
    {
        _error.Text = "";
        var names = new[] { _old, _new }.Select(b => b.SelectedItem).OfType<FileChoice>().Where(f => _changed.Contains(f.Path)).Select(f => $"«{f.Name}»").Distinct().ToArray();
        string all = string.Join(", ", names);
        _unsaved.Text = names.Length == 0 ? "" : L.F($"{all}: hay cambios sin guardar. Se compara lo que está guardado.");
        _unsaved.Visibility = names.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    internal void Accept()
    {
        if (_old.SelectedItem is not FileChoice old || _new.SelectedItem is not FileChoice @new) _error.Text = L.T("Elija los dos documentos.");
        else if (string.Equals(old.Path, @new.Path, StringComparison.OrdinalIgnoreCase)) _error.Text = L.T("Es el mismo archivo. Elija otro.");
        else
        {
            Choice = (old.Path, @new.Path);
            if (IsVisible) DialogResult = true;
        }
    }
}
