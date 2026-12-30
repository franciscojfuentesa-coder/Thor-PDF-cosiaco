using ThorPdf.Core.Ipc;
using ThorPdf.Core.Sharing;
using Xunit;

namespace ThorPdf.Core.Tests;

/// <summary>El informe de «Revisar antes de compartir»: no puede dar por limpia una copia en la que quedó algo.</summary>
public class ShareReviewTests
{
    private static HiddenFinding Item(int page, string text = "SECRETO 7731", HiddenReason reason = HiddenReason.Covered, bool byComment = false) =>
        new(page, new HiddenItem(reason, text, 0.1f, 0.2f, 0.5f, 0.3f, byComment));

    private static ProcessedDocument Made(Verification verification, params (NoteSection Section, string Text)[] notes) =>
        new([], [.. notes.Select(n => n.Text)]) { Sections = [.. notes.Select(n => n.Section)], Verification = verification };

    private static ProcessedDocument Report((HiddenFinding, bool)[] found, HiddenFinding[] after, bool commentsRemoved = false, int[]? unread = null, bool lost = false, Verification clean = Verification.Complete) =>
        ShareReview.Report([], Made(clean, (NoteSection.Removed, "Se quitó el autor.")), found.Any(f => f.Item2) ? Made(Verification.Complete, (NoteSection.Removed, "Se quitó el autor.")) : null,
            found, after, commentsRemoved, unread ?? [], false, lost);

    private static string[] In(ProcessedDocument report, NoteSection section) => [.. report.Notes.Where((_, i) => report.Sections[i] == section)];

    [Fact]
    public void WhenEverythingChosenIsGone_ItSaysSo_AndWhatItDoesNotCheck()
    {
        var report = Report([(Item(0), true)], []);
        Assert.Equal(Verification.Complete, report.Verification);
        Assert.Empty(In(report, NoteSection.Attention));
        Assert.Single(In(report, NoteSection.Checked));
        Assert.Single(In(report, NoteSection.Removed)); // lo que dicen los dos pasos, una vez
        Assert.Single(In(report, NoteSection.NotReviewed));
    }

    [Fact]
    public void WhatWasChosenAndRemains_IsAFailure()
    {
        var report = Report([(Item(0), true)], [Item(0)]);
        Assert.Equal(Verification.Failed, report.Verification);
        Assert.Contains("SECRETO 7731", Assert.Single(In(report, NoteSection.Attention)), StringComparison.Ordinal);
        Assert.Empty(In(report, NoteSection.Checked));
    }

    [Fact]
    public void WhatWasLeft_IsSaid()
    {
        var report = Report([(Item(0), true), (Item(3, "Otro dato"), false)], [Item(3, "Otro dato")]);
        string note = Assert.Single(In(report, NoteSection.Attention));
        Assert.Contains("página 4", note, StringComparison.Ordinal);
        Assert.Contains("Otro dato", note, StringComparison.Ordinal);
    }

    /// <summary>Al quitar los comentarios, lo que uno tapaba queda a la vista: la copia sería peor que el original.</summary>
    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    public void RemovingAComment_ThatCoveredSomething_IsSaid(bool removed, int expected) =>
        Assert.Equal(expected, In(Report([(Item(0, byComment: true), false)], [], commentsRemoved: removed), NoteSection.Attention).Length);

    [Fact]
    public void PartialReviews_AndTheWorstStep_AreNotHidden()
    {
        Assert.Equal(Verification.Partial, Report([], [], unread: [4, 7]).Verification);
        Assert.Equal(Verification.Failed, Report([], [], unread: [4], clean: Verification.Failed).Verification);
        Assert.Single(In(Report([], [], lost: true), NoteSection.Attention));
    }

    [Fact]
    public void ManyFindings_AreSummarized()
    {
        var many = Enumerable.Range(0, 40).Select(i => Item(i, $"Dato {i}")).ToArray();
        Assert.Equal(11, In(Report([.. many.Select(m => (m, false))], many), NoteSection.Attention).Length);
    }

    [Fact]
    public void TheArea_CoversTheFinding_AndStaysInThePage()
    {
        var area = ShareReview.AreaOf(new HiddenFinding(2, new HiddenItem(HiddenReason.OffPage, "x", 0, 0.5f, 0.002f, 1)));
        Assert.True(area is { PageIndex: 2, X1: 0, Y2: 1 } && area.X2 > 0.003f && area.Y1 < 0.5f, area.ToString());
        MessageCodec.DecodeRedact(MessageCodec.Encode(new RedactRequest([area])));
    }
}
