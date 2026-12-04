using System.Diagnostics;
using iPath.Similarity.Evaluation;
using iPath.Similarity.Storage;
using iPath.Similarity.Tests.Support;

namespace iPath.Similarity.Tests;

public sealed class FolderGuardTests : IDisposable
{
    private readonly string root = SidecarHost.NewTempFolder();

    public FolderGuardTests() => Directory.CreateDirectory(root);

    public void Dispose() => SidecarHost.DeleteTemp(Path.Combine(root, "x"));

    // A symbolic link, or on Windows without the privilege a junction; null when neither can be made here.
    private string? Link(string link, string target)
    {
        try
        {
            Directory.CreateSymbolicLink(link, target);
            return link;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            if (!OperatingSystem.IsWindows())
            {
                return null;
            }

            using var process = Process.Start(new ProcessStartInfo("cmd", $"/c mklink /J \"{link}\" \"{target}\"") { CreateNoWindow = true, RedirectStandardOutput = true });
            process!.WaitForExit();
            return Directory.Exists(link) ? link : null;
        }
    }

    [Fact(Timeout = 60_000)]
    public void CheckDataFolder_LinkAboveTheFolderPointingIntoARepo_IsRefused()
    {
        var repo = Path.Combine(root, "repo");
        Directory.CreateDirectory(Path.Combine(repo, ".git"));
        Directory.CreateDirectory(Path.Combine(repo, "inner"));
        var elsewhere = Path.Combine(root, "elsewhere");
        Directory.CreateDirectory(elsewhere);
        if (Link(Path.Combine(elsewhere, "ancestor"), repo) is null)
        {
            return;
        }

        var check = () => DataFolderGuard.CheckDataFolder(Path.Combine(elsewhere, "ancestor", "inner", "vectors"), null);

        check.Should().Throw<InvalidOperationException>().WithMessage("*git checkout*");
    }

    [Fact(Timeout = 60_000)]
    public void CheckDataFolder_LinkAboveTheFolderPointingIntoTheFilesRoot_IsRefused()
    {
        var files = Path.Combine(root, "files");
        Directory.CreateDirectory(files);
        var elsewhere = Path.Combine(root, "elsewhere");
        Directory.CreateDirectory(elsewhere);
        if (Link(Path.Combine(elsewhere, "ancestor"), files) is null)
        {
            return;
        }

        var check = () => DataFolderGuard.CheckDataFolder(Path.Combine(elsewhere, "ancestor", "vectors"), files);

        check.Should().Throw<InvalidOperationException>().WithMessage("*Files root*");
    }

    [Fact(Timeout = 60_000)]
    public void CheckDataFolder_ExistingFolderWithOtherContent_IsRefused()
    {
        var broad = Path.Combine(root, "documents");
        Directory.CreateDirectory(broad);
        File.WriteAllText(Path.Combine(broad, "letter.txt"), "x");

        var check = () => DataFolderGuard.CheckDataFolder(broad, null);

        check.Should().Throw<InvalidOperationException>().WithMessage("*not empty*");
    }

    [Fact(Timeout = 60_000)]
    public void CheckDataFolder_NewEmptyOrEarlierSidecarFolder_IsAccepted()
    {
        var empty = Path.Combine(root, "empty");
        Directory.CreateDirectory(empty);
        var earlier = Path.Combine(root, "earlier");
        Directory.CreateDirectory(earlier);
        File.WriteAllText(Path.Combine(earlier, "similarity.db"), "x");

        var check = () =>
        {
            DataFolderGuard.CheckDataFolder(Path.Combine(root, "new"), null);
            DataFolderGuard.CheckDataFolder(empty, null);
            DataFolderGuard.CheckDataFolder(earlier, null);
        };

        check.Should().NotThrow();
    }

    [Theory(Timeout = 60_000)]
    [InlineData("OneDrive", true)]
    [InlineData("OneDrive - Contoso", true)]
    [InlineData("Dropbox", true)]
    [InlineData("Google Drive", true)]
    [InlineData("local", false)]
    public void CloudSyncWarning_RecognisesSyncFolders(string folder, bool warns)
    {
        var warning = DataFolderGuard.CloudSyncWarning(Path.Combine(root, folder, "out", "page.html"));

        (warning is not null).Should().Be(warns);
        warning?.Should().NotContain(root);
    }

    [Fact(Timeout = 60_000)]
    public async Task SpotCheck_FilePathThatIsALink_IsRefused()
    {
        var real = Path.Combine(root, "real.html");
        await File.WriteAllTextAsync(real, "x", TestContext.Current.CancellationToken);
        var link = Path.Combine(root, "link.html");
        try
        {
            File.CreateSymbolicLink(link, real);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return;
        }

        var write = async () => await SpotCheckPage.WriteAsync(link, null, new EmptySource(), [], TestContext.Current.CancellationToken);

        await write.Should().ThrowAsync<InvalidOperationException>().WithMessage("*link*");
        (await File.ReadAllTextAsync(real, TestContext.Current.CancellationToken)).Should().Be("x");
    }

    [Fact(Timeout = 60_000)]
    public async Task SpotCheck_InACloudSyncedFolder_ReturnsAWarning()
    {
        var page = Path.Combine(root, "OneDrive", "out", "spot.html");

        var warnings = await SpotCheckPage.WriteAsync(page, null, new EmptySource(), [], TestContext.Current.CancellationToken);

        warnings.Should().ContainSingle().Which.Should().Contain("cloud-synced");
    }

    private sealed class EmptySource : iPath.Similarity.Source.ICaseSource
    {
        public async IAsyncEnumerable<iPath.Similarity.Source.CaseRecord> ReadAsync([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            await Task.CompletedTask;
            yield break;
        }
    }
}
