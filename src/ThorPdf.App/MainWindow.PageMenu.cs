using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using ThorPdf.App.ViewModels;
using ThorPdf.Core.Ipc;

namespace ThorPdf.App;

/// <summary>
/// Clic derecho (o Mayús+F10) sobre la página: lo que sirve justo ahí. Un menú corto para cada cosa: texto seleccionado, comentario, enlace, campo, imagen o la página. Lo que no se
/// puede queda apagado y dice por qué.
/// </summary>
public partial class MainWindow
{
    /// <summary>El último menú abierto (lo miran las pruebas).</summary>
    internal ContextMenu? PageMenu { get; private set; }

    private void Pages_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        e.Handled = true;
        bool keyboard = e.CursorLeft < 0;
        Border? border = null;
        if (!keyboard)
        {
            for (var at = e.OriginalSource as DependencyObject; at is not null && border is null; at = ParentOf(at))
            {
                if (at is Border { DataContext: PageViewModel } b && _pageElements.ContainsValue(b)) border = b;
            }
        }
        _ = OpenPageMenuAsync(border, border is null ? default : Mouse.GetPosition(border), (e.OriginalSource as FrameworkElement)?.DataContext, keyboard);
    }

    /// <summary>
    /// Los campos de un formulario se leen la primera vez que hacen falta. Con el ratón ya suelen estar, de pasar por encima; con la tecla de menú esta puede ser la primera, y el menú no
    /// ofrecía escribir en el campo. Se los espera un momento, y si demoran se abre igual.
    /// </summary>
    internal async Task<bool> OpenPageMenuAsync(Border? border, Point at, object? under, bool keyboard)
    {
        if (Current is { IsLoaded: true, FormKind: FormKind.AcroForm, FormFieldsLoaded: false } doc)
        {
            await Task.WhenAny(doc.EnsureFormFields(), Task.Delay(400));
            if (Current != doc) return false;
        }
        return ShowPageMenu(border, at, under, keyboard);
    }

    private static DependencyObject? ParentOf(DependencyObject at) =>
        at is System.Windows.Media.Visual ? System.Windows.Media.VisualTreeHelper.GetParent(at) : LogicalTreeHelper.GetParent(at);

    /// <param name="border">La página bajo el cursor. Con el teclado, o en el fondo, la que se está leyendo.</param>
    /// <param name="under">El enlace o la imagen que se marcó, si hay.</param>
    internal bool ShowPageMenu(Border? border, Point at, object? under, bool keyboard)
    {
        if (_working || _organizing || _tool != AnnotTool.None || InFormReview || InTextEdit || Current is not { IsLoaded: true } doc || GetPagesHost() is not { } host) return false;
        HideNoteTip();
        var page = border?.DataContext as PageViewModel ?? doc.CurrentPageItem;
        if (page is null || page.Owner != doc) return false;
        if (border is null && _pageElements.TryGetValue(page, out var shown) && shown is Border current)
        {
            // Sin cursor: el medio de lo que se ve de la página actual.
            border = current;
            var seen = Rect.Intersect(new Rect(border.RenderSize), host.TransformToDescendant(border)?.TransformBounds(new Rect(host.RenderSize)) ?? new Rect(border.RenderSize));
            at = seen.IsEmpty ? new Point(border.ActualWidth / 2, 40) : new Point(seen.X + seen.Width / 2, seen.Y + seen.Height / 2);
        }
        if (border is null || border.ActualWidth <= 0 || border.ActualHeight <= 0) return false;

        var menu = new ContextMenu { PlacementTarget = keyboard ? border : host, Placement = keyboard ? PlacementMode.Relative : PlacementMode.MousePoint };
        if (keyboard) (menu.HorizontalOffset, menu.VerticalOffset) = (at.X, at.Y);
        FillPageMenu(menu, doc, page, border, at, under);
        // Lo que se elige actúa sobre el documento; y al cerrar sin elegir, el teclado vuelve a la página y no a la barra.
        menu.Closed += (_, _) => { if (Keyboard.FocusedElement is null or MenuItem) FocusTheDocument(); };
        PageMenu = menu;
        menu.IsOpen = true;
        return true;
    }

    private void FillPageMenu(ContextMenu menu, DocumentViewModel doc, PageViewModel page, Border border, Point at, object? under)
    {
        string? noNotes = doc.CanAnnotate ? null : L.T("El autor de este PDF no permite añadir ni cambiar comentarios.");
        string? noCopy = doc.CanCopy ? null : L.T("El autor de este PDF no permite copiar su contenido.");

        void Add(string text, Action act, string? why = null, string? keys = null)
        {
            var item = new MenuItem { Header = new TextBlock { Text = text }, IsEnabled = why is null, InputGestureText = keys ?? "", ToolTip = why };
            System.Windows.Automation.AutomationProperties.SetName(item, text); // sin esto el lector diría el tipo del control
            if (why is not null) System.Windows.Automation.AutomationProperties.SetHelpText(item, why);
            ToolTipService.SetShowOnDisabled(item, true);
            item.Click += (_, _) => act();
            menu.Items.Add(item);
        }
        void Line() => menu.Items.Add(new Separator());
        void Run(RoutedUICommand command) => command.Execute(null, GetPagesHost());

        if (InImageEdit)
        {
            if (under is ImageOverlay image) SelectImage(page, image);
            if (under is ImageOverlay)
            {
                Add(L.T("Copiar imagen"), () => _ = CopyImageAsync(), noCopy, "Ctrl+C");
                Add(L.T("Reemplazar imagen…"), () => ReplaceImage_Click(this, new RoutedEventArgs()));
                Add(L.T("Eliminar imagen"), () => _ = DeleteSelectedImageAsync(), keys: L.T("Supr"));
                Line();
            }
            Add(L.T("Pegar imagen"), () => _ = PasteImageAsync(), CopiedImage.Current is null ? L.T("Todavía no ha copiado ninguna imagen.") : null, "Ctrl+V");
            Add(L.T("Terminar con las imágenes"), EndImageEdit, keys: "Esc");
            return;
        }

        if (doc.HasSelection)
        {
            string? noMarks = noNotes ?? (doc.HasMarkableSelection ? null : L.T("Todavía se está calculando la selección."));
            Add(L.T("Copiar"), () => Run(ApplicationCommands.Copy), noCopy, "Ctrl+C");
            Line();
            Add(L.T("Resaltar"), () => Run(AppCommands.Highlight), noMarks, L.T("Ctrl+Mayús+H"));
            Add(L.T("Subrayar"), () => Run(AppCommands.Underline), noMarks, L.T("Ctrl+Mayús+U"));
            Add(L.T("Tachar"), () => Run(AppCommands.StrikeOut), noMarks, L.T("Ctrl+Mayús+X"));
            Line();
            string sought = string.Join(' ', doc.SelectedText.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            if (sought.Length is > 0 and <= ThorPdf.Core.Limits.MaxSearchQueryChars)
            {
                string brief = sought.Length > 30 ? sought[..30] + "…" : sought;
                Add(L.F($"Buscar «{brief}»"), () => SearchFor(doc, sought));
            }
            Add(L.T("Traducir la selección"), () =>
            {
                OpenTranslatePanel_Click(this, new RoutedEventArgs());
                TranslateSelection_Click(this, new RoutedEventArgs());
            });
            return;
        }

        if (under is LinkOverlay { Link: var link })
        {
            Add(link.Kind == LinkKind.Internal ? L.F($"Ir a la página {link.TargetPage + 1}") : L.T("Abrir enlace…"), () => OpenLink(link));
            if (link.Kind == LinkKind.Uri) Add(L.T("Copiar la dirección"), () => CopyText(link.Target, L.T("Dirección copiada.")), noCopy);
            return;
        }

        if ((NoteAt(doc, page, border, at) ?? MovableAt(doc, page, border, at, out _)) is { } comment &&
            (doc.PageAnnotations(page) is { } annots ? CommentThread.Build(annots).Select(t => t.Root).FirstOrDefault(c => c.Info.Index == comment.Index) : null) is { } entry)
        {
            string? locked = noNotes ?? (comment.IsLocked ? L.T("Su autor bloqueó este comentario: se puede leer, pero no cambiar.") : null);
            if (OpensAsNote(comment.Subtype)) Add(L.T("Abrir comentario"), () => _ = OpenNoteAsync(doc, comment));
            if (comment.Subtype == 3) Add(L.T("Cambiar el texto…"), () => _ = EditFreeTextAsync(doc, page, comment), locked);
            if (OpensAsNote(comment.Subtype))
            {
                var states = new MenuItem { Header = new TextBlock { Text = L.T("Estado") }, IsEnabled = locked is null, ToolTip = locked };
                System.Windows.Automation.AutomationProperties.SetName(states, L.T("Estado"));
                ToolTipService.SetShowOnDisabled(states, true);
                FillStates(states, entry, async state =>
                {
                    if (AnnotatableDocument() == doc && await FinishNoteAsync()) await SetStateAsync(doc, comment, state);
                });
                menu.Items.Add(states);
            }
            Add(L.T("Ver en el panel"), () =>
            {
                OpenSidePanel(L.T("Comentarios"));
                doc.SelectComment(comment);
            });
            Line();
            Add(L.T("Eliminar"), () => _ = DeleteFromPanelAsync(entry), locked);
            return;
        }

        if (FieldAt(doc, page, border, at) is { } field)
        {
            Add(field.Entry.IsText ? L.T("Escribir en el campo") : L.T("Cambiar el campo"), () => ActivateField(doc, page, border, field.Entry, field.Widget));
            Line();
        }
        double u = at.X / border.ActualWidth, v = at.Y / border.ActualHeight;
        Add(L.T("Poner una nota aquí…"), () => { if (AnnotatableDocument() == doc) { ShowComments(); _ = PlaceNoteAsync(doc, page, u, v); } }, noNotes);
        Add(L.T("Escribir texto aquí…"), () => { if (AnnotatableDocument() == doc) { ShowComments(); _ = PlaceFreeTextAsync(doc, page, u, v); } }, noNotes);
        Line();
        Add(L.F($"Copiar el texto de la página {page.Number}"), () => { doc.CurrentPage = page.Number; Run(AppCommands.CopyPageText); }, noCopy, L.T("Ctrl+Mayús+C"));
        Add(L.T("Buscar…"), () => Run(ApplicationCommands.Find), keys: "Ctrl+F");
        Add(L.F($"Girar la página {page.Number}"), () => { doc.CurrentPage = page.Number; RotateCurrentPage_Click(new MenuItem { Tag = "1" }, new RoutedEventArgs()); },
            doc.CanAssemble ? null : L.T("El autor de este PDF no permite reorganizar sus páginas."));
        Line();
        Add(L.T("Propiedades del documento…"), () => Run(AppCommands.Properties), keys: "Ctrl+D");
    }

    private void SearchFor(DocumentViewModel doc, string text)
    {
        doc.IsSearchOpen = true;
        Dispatcher.InvokeAsync(() =>
        {
            if (Current != doc || FindDescendant<TextBox>(Tabs, "SearchBox") is not { } box) return;
            box.Text = text;
            StatusText.Text = L.F($"Buscando «{text}»…");
            _ = doc.SearchAsync(text, () => { if (Current == doc) GoToMatch(doc.CurrentMatchLocation()); });
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void CopyText(string text, string done)
    {
        try
        {
            Clipboard.SetText(text);
            StatusText.Text = done;
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            StatusText.Text = L.T("No se pudo acceder al portapapeles; inténtelo de nuevo.");
        }
    }
}
