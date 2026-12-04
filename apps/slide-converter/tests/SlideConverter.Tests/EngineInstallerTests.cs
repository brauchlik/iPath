using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace SlideConverter.Tests;

public sealed class EngineInstallerTests : IDisposable
{
    private readonly Fixture _f = new();
    private readonly HttpListener _server = new();
    private readonly string _prefix;
    private readonly byte[] _zip;
    private readonly byte[] _jar = Encoding.UTF8.GetBytes("pretend jar");
    private readonly CancellationTokenSource _stop = new();

    public EngineInstallerTests()
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create))
        {
            using var w = new StreamWriter(zip.CreateEntry("vips-dev-9.9/bin/vips.exe").Open());
            w.Write("fake exe");
        }
        _zip = ms.ToArray();

        var port = new Random().Next(20000, 40000);
        _prefix = $"http://127.0.0.1:{port}/";
        _server.Prefixes.Add(_prefix);
        _server.Start();
        _ = Task.Run(async () =>
        {
            while (!_stop.IsCancellationRequested)
            {
                try
                {
                    var ctx = await _server.GetContextAsync();
                    if (ctx.Request.Url!.AbsolutePath.EndsWith("stall.zip", StringComparison.Ordinal))
                    {
                        // Announces the pinned size, sends one byte, then says nothing.
                        ctx.Response.ContentLength64 = _zip.Length;
                        await ctx.Response.OutputStream.WriteAsync(_zip.AsMemory(0, 1));
                        await ctx.Response.OutputStream.FlushAsync();
                        var stalled = ctx;
                        _ = Task.Run(async () =>
                        {
                            await Task.Delay(4000);
                            stalled.Response.Abort();
                        });
                        continue;
                    }
                    var body = ctx.Request.Url!.AbsolutePath.EndsWith("vips.zip", StringComparison.Ordinal) ? _zip
                        : ctx.Request.Url!.AbsolutePath.EndsWith("bf.jar", StringComparison.Ordinal) ? _jar : null;
                    if (body is null)
                    {
                        ctx.Response.StatusCode = 404;
                    }
                    else
                    {
                        await ctx.Response.OutputStream.WriteAsync(body);
                    }
                    ctx.Response.Close();
                }
                catch (Exception e) when (e is HttpListenerException or ObjectDisposedException or InvalidOperationException)
                {
                    return;
                }
            }
        });
    }

    private static string Sha(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));

    private EngineManifest Manifest(string? vipsSha = null, string? mirror = null) => new()
    {
        Mirror = mirror,
        Components =
        [
            new EngineComponent
            {
                Id = "vips", Title = "libvips", Version = "9.9", Url = _prefix + "vips.zip", Sha256 = vipsSha ?? Sha(_zip), Size = _zip.Length,
                StripTopFolder = true, Main = "bin/vips.exe", Licence = "LGPL", Source = "https://example.org/vips", Platforms = [EngineManifest.CurrentPlatform()],
            },
            new EngineComponent
            {
                Id = "bioformats", Title = "Bio-Formats", Version = "1", Url = _prefix + "bf.jar", Sha256 = Sha(_jar), Size = _jar.Length,
                Kind = "file", Main = "bioformats_package.jar", Licence = "GPL-2.0", Source = "https://example.org/bf", Platforms = [EngineManifest.CurrentPlatform()],
            },
        ],
    };

    [Fact]
    public async Task Download_check_unpack_and_mark_as_installed()
    {
        var manifest = Manifest();
        var store = new EngineStore(_f.Paths.Engines);
        await new EngineInstaller(manifest, store, new HttpClient()).InstallAsync(manifest.Components, null, CancellationToken.None);
        manifest.Components.Should().OnlyContain(c => store.IsInstalled(c));
        File.ReadAllText(store.MainPathOf(manifest.Components[0])).Should().Be("fake exe");
        EngineSet.Locate(manifest, store, _ => null, _ => null).BioFormatsJar.Should().NotBeNull();
        Directory.GetFiles(_f.Paths.Engines, "*.download").Should().BeEmpty();
    }

    [Fact]
    public async Task A_file_with_the_wrong_checksum_is_deleted_and_reported()
    {
        var manifest = Manifest(vipsSha: new string('0', 64));
        var store = new EngineStore(_f.Paths.Engines);
        var act = () => new EngineInstaller(manifest, store, new HttpClient()).InstallAsync([manifest.Components[0]], null, CancellationToken.None);
        (await act.Should().ThrowAsync<EngineException>()).Which.Problem.Should().Be(EngineProblem.HashMismatch);
        store.IsInstalled(manifest.Components[0]).Should().BeFalse();
        Directory.GetFileSystemEntries(_f.Paths.Engines).Should().BeEmpty();
    }

    [Fact]
    public async Task A_mirror_replaces_the_official_address()
    {
        var manifest = Manifest() with { Components = [Manifest().Components[0] with { Url = "http://127.0.0.1:1/never/vips.zip" }] };
        manifest = manifest with { Mirror = _prefix };
        var store = new EngineStore(_f.Paths.Engines);
        await new EngineInstaller(manifest, store, new HttpClient()).InstallAsync(manifest.Components, null, CancellationToken.None);
        store.IsInstalled(manifest.Components[0]).Should().BeTrue();
    }

    [Fact]
    public async Task A_download_larger_than_the_pinned_size_is_stopped_and_removed()
    {
        var manifest = Manifest() with { Components = [Manifest().Components[0] with { Size = _zip.Length - 5, Url = _prefix + "vips.zip" }] };
        var store = new EngineStore(_f.Paths.Engines);
        var act = () => new EngineInstaller(manifest, store, new HttpClient()).InstallAsync(manifest.Components, null, CancellationToken.None);
        (await act.Should().ThrowAsync<EngineException>()).Which.Problem.Should().Be(EngineProblem.DownloadFailed);
        Directory.GetFileSystemEntries(_f.Paths.Engines).Should().BeEmpty();
    }

    [Fact]
    public async Task A_download_that_goes_quiet_ends_as_a_failed_download()
    {
        var manifest = Manifest() with { Components = [Manifest().Components[0] with { Url = _prefix + "stall.zip" }] };
        var store = new EngineStore(_f.Paths.Engines);
        var act = () => new EngineInstaller(manifest, store, new HttpClient(), idleTimeout: TimeSpan.FromMilliseconds(600))
            .InstallAsync(manifest.Components, null, CancellationToken.None);
        (await act.Should().ThrowAsync<EngineException>()).Which.Problem.Should().Be(EngineProblem.DownloadFailed);
        Directory.GetFileSystemEntries(_f.Paths.Engines).Should().BeEmpty();
    }

    [Theory]
    [InlineData("https://mirror.example.org/engines", true)]
    [InlineData("http://127.0.0.1:8080/engines", true)]
    [InlineData("http://mirror.example.org/engines", false)]
    [InlineData("ftp://mirror.example.org/", false)]
    [InlineData("not a url", false)]
    [InlineData("https://user:pw@mirror.example.org/", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Only_a_https_mirror_is_accepted(string? mirror, bool accepted) =>
        EngineManifest.IsAcceptableMirror(mirror).Should().Be(accepted);

    [Fact]
    public void A_plain_http_mirror_in_the_user_file_is_ignored_and_an_unreadable_file_does_not_crash()
    {
        var file = Path.Combine(_f.Root, "engines.user.json");
        File.WriteAllText(file, """{ "mirror": "http://mirror.example.org/x" }""");
        Manifest().WithUserOverrides(file).Mirror.Should().BeNull();
        File.WriteAllText(file, """{ "mirror": "https://mirror.example.org/x" }""");
        Manifest().WithUserOverrides(file).Mirror.Should().Be("https://mirror.example.org/x");
        var asFolder = Path.Combine(_f.Root, "folder.json");
        Directory.CreateDirectory(asFolder);
        Manifest().WithUserOverrides(asFolder).Mirror.Should().BeNull();
    }

    [Fact]
    public async Task Whatever_goes_wrong_in_the_setup_ends_as_a_message_and_not_busy()
    {
        var store = new EngineStore(_f.Paths.Engines);
        var service = new EngineSetupService(Manifest(), store, _f.Log, () => new HttpClient(new ThrowingHandler()));
        await service.InstallAsync(includeVsi: true);
        var state = service.Snapshot();
        state.Busy.Should().BeFalse();
        state.Error.Should().NotBeNullOrEmpty();
    }

    private sealed class ThrowingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new UriFormatException("bad address");
    }

    [Fact]
    public async Task Install_from_file_matches_by_checksum_not_by_name()
    {
        var manifest = Manifest();
        var store = new EngineStore(_f.Paths.Engines);
        var odd = Path.Combine(_f.Root, "renamed-package.bin");
        await File.WriteAllBytesAsync(odd, _zip);
        var installer = new EngineInstaller(manifest, store, new HttpClient());
        (await installer.InstallFromFileAsync(odd, null, CancellationToken.None)).Id.Should().Be("vips");

        var other = Path.Combine(_f.Root, "other.zip");
        await File.WriteAllTextAsync(other, "something else");
        var act = () => installer.InstallFromFileAsync(other, null, CancellationToken.None);
        (await act.Should().ThrowAsync<EngineException>()).Which.Problem.Should().Be(EngineProblem.NotAnExpectedPackage);
    }

    [Fact]
    public void A_zip_entry_that_leaves_the_folder_is_refused()
    {
        var evil = Path.Combine(_f.Root, "evil.zip");
        using (var zip = ZipFile.Open(evil, ZipArchiveMode.Create))
        {
            using var w = new StreamWriter(zip.CreateEntry("top/../../escape.txt").Open());
            w.Write("x");
        }
        var target = Path.Combine(_f.Root, "target");
        Directory.CreateDirectory(target);
        var act = () => EngineInstaller.ExtractZip(evil, target, stripTopFolder: true);
        act.Should().Throw<InvalidDataException>();
        File.Exists(Path.Combine(_f.Root, "escape.txt")).Should().BeFalse();
    }

    public void Dispose()
    {
        _stop.Cancel();
        _server.Close();
        _f.Dispose();
    }
}
