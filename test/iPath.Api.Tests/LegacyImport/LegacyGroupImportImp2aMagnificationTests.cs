using iPath.Api.Tests.Infrastructure;
using iPath.Application.LegacyImport;
using iPath.Domain.Cases;
using iPath.Domain.LegacyImport;
using iPath.Infrastructure.LegacyImport;
using Microsoft.EntityFrameworkCore;

namespace iPath.Api.Tests.LegacyImport;

// IMP2A: the legacy image's magnification text. Synthetic values only.
public abstract partial class LegacyGroupImportTests
{
    private sealed record MagnificationScene(int Group, int Case, int Plain, int Padded, int Dot, int TooLong, int Empty, int None);

    private async Task<MagnificationScene> MagnificationSceneAsync()
    {
        var (group, @case, owner) = await SmallGroupAsync();
        int Next() => LegacyMySql.NextId();
        var scene = new MagnificationScene(group, @case, Next(), Next(), Next(), Next(), Next(), Next());
        await AddImageAsync(scene.Plain, @case, owner, 1, magnification: "40");
        await AddImageAsync(scene.Padded, @case, owner, 2, magnification: "  100x ");
        await AddImageAsync(scene.Dot, @case, owner, 3, magnification: ".");
        await AddImageAsync(scene.TooLong, @case, owner, 4, magnification: new string('9', CaseDocument.MagnificationMaxLength + 1));
        await AddImageAsync(scene.Empty, @case, owner, 5, magnification: "   ");
        await AddImageAsync(scene.None, @case, owner, 6);
        return scene;
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_ImageMagnification_TrimmedDotKeptTooLongCutEmptyIsNull()
    {
        var s = await MagnificationSceneAsync();
        var client = await DeveloperAdminAsync();

        var details = await ImportAsync(client, s.Group);

        var values = new List<string?>();
        foreach (var id in new[] { s.Plain, s.Padded, s.Dot, s.TooLong, s.Empty, s.None })
        {
            var document = await DocumentOfAsync(id);
            values.Add(document.Magnification);
            (document.Title, document.Description, document.Stain).Should().Be((null, null, null));
        }

        values.Should().Equal("40", "100x", ".", new string('9', CaseDocument.MagnificationMaxLength), null, null);
        details.Counts.Should().Contain(new LegacyImportCount("Magnification", LegacyRowOutcome.Imported, null, 4))
            .And.Contain(new LegacyImportCount("Problem", LegacyRowOutcome.Skipped, "magnification:Truncated", 1));
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_ImageMagnification_TheApiTreeCarriesIt()
    {
        var s = await MagnificationSceneAsync();
        var client = await DeveloperAdminAsync();
        await ImportAsync(client, s.Group);

        var view = await CaseViewAsync(client, s.Case);

        view.Documents.Select(d => d.Magnification).Should().Equal("40", "100x", ".", new string('9', CaseDocument.MagnificationMaxLength), null, null);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_ImageMagnification_SecondRunUnchangedThenLegacyChangeWins()
    {
        var s = await MagnificationSceneAsync();
        var client = await DeveloperAdminAsync();
        await ImportAsync(client, s.Group);

        var second = await ImportAsync(client, s.Group);
        await _content.SetObjectDataAsync(s.Plain, LegacyContent.ImageData($"{s.Plain}.jpg", "image/jpeg", magnification: "63"), Ct);
        var third = await ImportAsync(client, s.Group);

        second.Counts.Where(c => c.Kind == "Image").Should().Equal(new LegacyImportCount("Image", LegacyRowOutcome.Unchanged, null, 6));
        second.Counts.Should().Contain(new LegacyImportCount("Magnification", LegacyRowOutcome.Unchanged, null, 4));
        third.Counts.Should().Contain(new LegacyImportCount("Image", LegacyRowOutcome.Updated, LegacyImportReasons.ChangedHere, 1));
        (await DocumentOfAsync(s.Plain)).Magnification.Should().Be("63");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_ImageMagnification_LogsAndReportCarryNoValue()
    {
        var (group, @case, owner) = await SmallGroupAsync();
        await AddImageAsync(LegacyMySql.NextId(), @case, owner, 1, magnification: "4711-secret-x");
        var client = await DeveloperAdminAsync();
        var skip = _factory.Logs.Events.Count;

        var first = await ImportAsync(client, group);
        var second = await ImportAsync(client, group);

        foreach (var line in first.Log.Concat(second.Log))
        {
            line.Text.Should().NotContain("4711-secret");
        }

        first.Counts.Concat(second.Counts).Should().OnlyContain(c => c.Reason == null || !c.Reason.Contains("4711-secret", StringComparison.Ordinal));
        foreach (var logEvent in _factory.Logs.Events.Skip(skip))
        {
            LogCapture.FullText(logEvent).Should().NotContain("4711-secret");
        }
    }
}
