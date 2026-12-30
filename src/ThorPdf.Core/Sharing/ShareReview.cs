using ThorPdf.Core.Ipc;

namespace ThorPdf.Core.Sharing;

/// <summary>Algo que no se ve, y en qué página está (desde 0).</summary>
public sealed record HiddenFinding(int Page, HiddenItem Item);

/// <summary>
/// «Revisar antes de compartir»: qué se propone ocultar y qué se dice al terminar. El informe nunca promete que no quede nada: dice qué se buscó, qué se dejó por decisión de la persona y qué no se revisa.
/// </summary>
public static class ShareReview
{
    /// <summary>Lo que alguien tapó se propone ocultar. Lo demás puede ser normal (marcas de imprenta, textos de una plantilla) y ocultarlo convierte la página en imagen.</summary>
    public static bool IsSuggested(HiddenReason reason) => reason is HiddenReason.Covered or HiddenReason.Unapplied or HiddenReason.CoveredPicture;

    public static string Describe(HiddenReason reason) => reason switch
    {
        HiddenReason.Covered => L.T("Tapado, pero sigue ahí: se puede copiar y buscar"),
        HiddenReason.Unapplied => L.T("Marcado para ocultar con otro programa, sin aplicar"),
        HiddenReason.OffPage => L.T("Fuera de la hoja o del recorte"),
        HiddenReason.SameColor => L.T("Del color del fondo o en una capa apagada"),
        HiddenReason.Invisible => L.T("Texto transparente"),
        _ => L.T("Un recuadro tapa parte de una imagen, que sigue entera debajo"),
    };

    /// <summary>La zona que hay que ocultar, con un pequeño margen.</summary>
    public static RedactArea AreaOf(HiddenFinding finding)
    {
        const float Pad = 0.002f;
        var i = finding.Item;
        return new RedactArea(finding.Page, Math.Max(0, i.X1 - Pad), Math.Max(0, i.Y1 - Pad), Math.Min(1, i.X2 + Pad), Math.Min(1, i.Y2 + Pad));
    }

    /// <param name="clean">El informe de la limpieza.</param>
    /// <param name="redacted">El de la ocultación, si hubo.</param>
    /// <param name="found">Todo lo que se encontró al revisar, y si se pidió ocultar.</param>
    /// <param name="after">Lo que se volvió a encontrar en la copia terminada.</param>
    /// <param name="commentsRemoved">Lo que solo tapaba un comentario ahora se ve.</param>
    /// <param name="unread">Páginas que no se pudieron revisar enteras (desde 0).</param>
    /// <param name="lostProtection">El original tenía contraseña o restricciones y la copia, no.</param>
    public static ProcessedDocument Report(byte[] pdf, ProcessedDocument clean, ProcessedDocument? redacted, IReadOnlyList<(HiddenFinding Finding, bool Hide)> found, IReadOnlyList<HiddenFinding> after,
        bool commentsRemoved, IReadOnlyList<int> unread, bool isProtected, bool lostProtection)
    {
        const int Shown = 10;
        var notes = new List<(NoteSection Section, string Text)>();
        var verification = clean.Verification;
        void Add(NoteSection section, string text)
        {
            if (!notes.Contains((section, text))) notes.Add((section, text));
        }
        void AddSome(IReadOnlyList<HiddenFinding> items, Func<HiddenFinding, string> say)
        {
            foreach (var item in items.Take(Shown)) Add(NoteSection.Attention, say(item));
            if (items.Count > Shown) Add(NoteSection.Attention, L.F($"…y {items.Count - Shown} más."));
        }

        var hidden = found.Where(f => f.Hide).Select(f => f.Finding.Page).ToHashSet();
        var left = found.Where(f => !f.Hide).Select(f => f.Finding).ToList();
        var failed = after.Where(a => hidden.Contains(a.Page)).ToList();
        if (failed.Count > 0) verification = Verification.Failed;
        AddSome(failed, f => L.F($"ATENCIÓN: en la página {f.Page + 1} todavía queda algo que no se ve: {Quote(f)}."));
        // Lo que tapaba un comentario deja de estar oculto al quitarlo: nadie espera eso de una limpieza.
        var uncovered = commentsRemoved ? left.Where(f => f.Item.ByComment).ToList() : [];
        AddSome(uncovered, f => L.F($"En la página {f.Page + 1} quedó a la vista {Quote(f)}: lo tapaba un comentario, y se quitaron."));
        AddSome([.. after.Where(a => !hidden.Contains(a.Page))], f => L.F($"En la página {f.Page + 1} sigue sin verse, porque no se marcó: {Quote(f)}."));
        if (lostProtection) Add(NoteSection.Attention, L.T("El original pide contraseña o tiene restricciones, y esta copia no."));

        foreach (var made in new[] { clean, redacted })
        {
            if (made is null) continue;
            if (made.Verification > verification) verification = made.Verification;
            for (int i = 0; i < made.Notes.Length; i++) Add(made.Sections.Length == made.Notes.Length ? made.Sections[i] : NoteSection.NotReviewed, made.Notes[i]);
        }
        if (hidden.Count > 0 && failed.Count == 0) Add(NoteSection.Checked, L.F($"Se volvieron a revisar las páginas en que se ocultó algo ({hidden.Count}): ya no tienen texto ni imágenes tapados."));
        if (isProtected) Add(NoteSection.Kept, L.T("La copia quedó protegida con la contraseña que eligió."));
        if (unread.Count > 0)
        {
            if (verification < Verification.Partial) verification = Verification.Partial;
            Add(NoteSection.NotReviewed, L.F($"No se pudo buscar texto tapado en todo el documento: {unread.Count} página(s) son demasiado complejas. La primera es la {unread[0] + 1}."));
        }
        Add(NoteSection.NotReviewed, L.T("Lo que está a la vista, el texto y lo que muestran las fotos, no se revisa: léalo antes de compartir."));
        return new ProcessedDocument(pdf, [.. notes.Select(n => n.Text)]) { Sections = [.. notes.Select(n => n.Section)], Verification = verification };
    }

    private static string Quote(HiddenFinding f)
    {
        string text = f.Item.Text;
        return text.Length == 0 ? L.T("una imagen tapada") : $"«{(text.Length > 60 ? text[..60] + "…" : text)}»";
    }
}
