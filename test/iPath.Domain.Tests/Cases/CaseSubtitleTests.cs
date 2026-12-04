using iPath.Domain.Common;
using iPath.Domain.Cases;

namespace iPath.Domain.Tests.Cases;

// SUB1: the subtitle is one trimmed line of at most Case.SubtitleMaxLength characters in the content json. The old way of
// importing put it into the description as a first paragraph; a re-import moves it (Updated once, then Unchanged).
// Domain.Tests has no TestTimeouts; 120_000 is its Flow value.
public sealed class CaseSubtitleTests
{
    private const int Flow = 120_000;

    private static readonly DateTimeOffset Now = new(2026, 11, 21, 9, 0, 0, TimeSpan.Zero);

    private static CaseValues Values(string? subtitle, string? description = "Text", DescriptionFormat format = DescriptionFormat.Plain) =>
        new("Title", null, description, format, null, null, subtitle);

    private static Case Draft(string? subtitle = null) =>
        Case.StartDraft(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Values(subtitle), Now).Value;

    [Theory(Timeout = Flow)]
    [InlineData("  Colon biopsy  ", "Colon biopsy")]
    [InlineData("   ", null)]
    [InlineData(null, null)]
    public void Validate_Subtitle_IsTrimmedAndBlankIsNone(string? typed, string? expected) =>
        Case.Validate(Values(typed)).Value.Subtitle.Should().Be(expected);

    [Fact(Timeout = Flow)]
    public void Validate_SubtitleAtTheLimit_IsAcceptedAndOneMoreIsTheTypedError()
    {
        Case.Validate(Values(new string('s', Case.SubtitleMaxLength))).IsSuccess.Should().BeTrue();

        Case.Validate(Values(new string('s', Case.SubtitleMaxLength + 1))).Error.Should().Be(CaseErrors.SubtitleLength);
    }

    [Theory(Timeout = Flow)]
    [InlineData("one\ntwo")]
    [InlineData("one\r\ntwo")]
    [InlineData("one\rtwo")]
    [InlineData("one\u2028two")]
    public void Validate_SubtitleWithLineBreak_IsTheTypedError(string typed) =>
        Case.Validate(Values(typed)).Error.Should().Be(CaseErrors.SubtitleLineBreak);

    [Fact(Timeout = Flow)]
    public void Edit_Subtitle_SetsAndNamesTheFieldOnlyWhenItChanges()
    {
        var @case = Draft();

        @case.Edit("Title", null, null, "Text", Now, subtitle: "First").IsSuccess.Should().BeTrue();
        @case.Edit("Title", null, null, "Text", Now, subtitle: "First").IsSuccess.Should().BeTrue();

        (@case.Subtitle, @case.Version).Should().Be(("First", 1));
        @case.DomainEvents.OfType<CaseEdited>().Select(e => string.Join(',', e.Fields)).Should().Equal(nameof(Case.Subtitle));
    }

    [Fact(Timeout = Flow)]
    public void Edit_SubtitleOmitted_KeepsTheStoredOne()
    {
        var @case = Draft("Keep me");

        @case.Edit("New title", null, null, "Text", Now).IsSuccess.Should().BeTrue();

        @case.Subtitle.Should().Be("Keep me");
    }

    [Theory(Timeout = Flow)]
    [InlineData("")]
    [InlineData("   ")]
    public void Edit_SubtitleBlank_ClearsTheStoredOne(string blank)
    {
        var @case = Draft("Clear me");

        @case.Edit("Title", null, null, "Text", Now, subtitle: blank).IsSuccess.Should().BeTrue();

        (@case.Subtitle, @case.Version).Should().Be(((string?)null, 1));
    }

    [Fact(Timeout = Flow)]
    public void Edit_SubtitleWithLineBreak_RefusedAndNothingChanges()
    {
        var @case = Draft("Keep");

        var edited = @case.Edit("Title", null, null, "Text", Now, subtitle: "a\nb");

        (edited.Error, @case.Subtitle, @case.Version).Should().Be((CaseErrors.SubtitleLineBreak, "Keep", 0));
    }

    [Fact(Timeout = Flow)]
    public void Reimport_CaseImportedTheOldWay_MovesTheParagraphToTheSubtitleOnceThenIsUnchanged()
    {
        var old = Values(null, "<p>Colon biopsy</p><p>Befund</p>", DescriptionFormat.LegacyHtml);
        var @case = Case.Import(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), old, LegacyCaseFields.None, CaseState.Published, Now, 7, Now).Value;
        var current = Values("Colon biopsy", "<p>Befund</p>", DescriptionFormat.LegacyHtml);

        var first = @case.Reimport(@case.OwnerId, current, LegacyCaseFields.None, CaseState.Published, Now, Now.AddDays(1));
        var second = @case.Reimport(@case.OwnerId, current, LegacyCaseFields.None, CaseState.Published, Now, Now.AddDays(2));

        (first.Value, second.Value).Should().Be((ReimportChange.Updated, ReimportChange.Unchanged));
        (@case.Subtitle, @case.Description).Should().Be(("Colon biopsy", "<p>Befund</p>"));
    }

    [Fact(Timeout = Flow)]
    public void Reimport_SubtitleEditedHere_LegacyWinsAndAnEmptyLegacySubtitleClearsIt()
    {
        var @case = Case.Import(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Values("Legacy"), LegacyCaseFields.None, CaseState.Published, Now, 7, Now).Value;
        @case.Edit("Title", null, null, "Text", Now, subtitle: "Mine");

        var restored = @case.Reimport(@case.OwnerId, Values("Legacy"), LegacyCaseFields.None, CaseState.Published, Now, Now.AddDays(1));
        var cleared = @case.Reimport(@case.OwnerId, Values(null), LegacyCaseFields.None, CaseState.Published, Now, Now.AddDays(2));

        (restored.Value, cleared.Value, @case.Subtitle).Should().Be((ReimportChange.Updated, ReimportChange.Updated, (string?)null));
    }
}
