using iPath.Similarity.Storage;

namespace iPath.Similarity.Tests;

public sealed class NativeExtensionTests
{
    [Fact(Timeout = 60_000)]
    public void VecPath_InTheApplicationFolder_IsAnAbsolutePathToAnExistingFile()
    {
        var path = NativeExtension.VecPath();

        Path.IsPathRooted(path).Should().BeTrue();
        path.Should().StartWith(AppContext.BaseDirectory);
        File.Exists(path).Should().BeTrue();
    }

    [Fact(Timeout = 60_000)]
    public void VecPath_WhenTheLibraryIsMissing_FailsClosed()
    {
        var empty = Path.Combine(Path.GetTempPath(), "ipath-sim-tests", Guid.NewGuid().ToString("N"));

        var find = () => NativeExtension.VecPath(empty);

        find.Should().Throw<InvalidOperationException>().WithMessage("*does not start*");
    }
}
