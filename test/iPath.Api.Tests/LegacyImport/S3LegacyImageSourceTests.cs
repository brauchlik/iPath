using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Docker.DotNet;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using iPath.Api.Tests.Infrastructure;
using iPath.Application.LegacyImport;
using iPath.Infrastructure.LegacyImport;

namespace iPath.Api.Tests.LegacyImport;

// The S3 adapter against a real S3 server: SeaweedFS (Apache-2.0), never MinIO. Without identities SeaweedFS accepts any
// credentials, so the test checks addressing, the key template and "missing", not authentication.
public sealed class SeaweedFs : IAsyncLifetime
{
    public const string Image = "chrislusf/seaweedfs:4.46";
    public const int S3Port = 8333;

    private IContainer _container = Create();

    public string? SkipReason { get; private set; }

    public string ServiceUrl => $"http://{_container.Hostname}:{_container.GetMappedPublicPort(S3Port)}";

    public async ValueTask InitializeAsync()
    {
        try
        {
            _container = await TestBackend.StartWithFreshPortAsync(_container, Create, CancellationToken.None);
        }
        catch (DockerUnavailableException ex)
        {
            SkipReason = $"Docker is not reachable, tests skipped: {ex.Message}";
        }
    }

    public ValueTask DisposeAsync() => _container.DisposeAsync();

    private static IContainer Create() => new ContainerBuilder(Image)
        .WithCommand("server", "-dir=/data", "-s3", $"-s3.port={S3Port}", "-master.volumeSizeLimitMB=64", "-volume.max=4")
        .WithPortBinding(S3Port, assignRandomHostPort: true)
        .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(r => r.ForPort(S3Port).ForPath("/").ForStatusCodeMatching(_ => true)))
        .Build();
}

public sealed class S3LegacyImageSourceTests(SeaweedFs s3) : IClassFixture<SeaweedFs>
{
    private const string Bucket = "legacy-originals";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("{dir}/{id}.data", "12/12345.data")]
    [InlineData("objects/{id}/{origname}", "objects/12345/slide 1.jpg")]
    public async Task OpenAsync_ObjectUnderTheTemplatedKey_TheStoredBytes(string template, string key)
    {
        Assert.SkipWhen(s3.SkipReason is not null, s3.SkipReason ?? string.Empty);
        var bytes = TestContent.ImageBytes(ImageMagick.MagickFormat.Png, 32, 24);
        await PutAsync(key, bytes);
        using var source = new S3LegacyImageSource(Settings(template));

        await using var stream = await source.OpenAsync(new LegacyImageKey(12345, "stored.jpg", "slide 1.jpg"), Ct);

        stream.Should().NotBeNull();
        using var read = new MemoryStream();
        await stream!.CopyToAsync(read, Ct);
        read.ToArray().Should().Equal(bytes);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task OpenAsync_NoObjectUnderTheKey_Null()
    {
        Assert.SkipWhen(s3.SkipReason is not null, s3.SkipReason ?? string.Empty);
        await PutAsync("placeholder/0.data", [0]);
        using var source = new S3LegacyImageSource(Settings(LegacyImageSourceSettings.DefaultKeyTemplate));

        (await source.OpenAsync(new LegacyImageKey(987654, null, null), Ct)).Should().BeNull();
    }

    private LegacyImageSourceSettings Settings(string template) =>
        new(s3.ServiceUrl, Bucket, "test-access", "test-secret", "us-east-1", template);

    private async Task PutAsync(string key, byte[] content)
    {
        using var client = new AmazonS3Client(
            new BasicAWSCredentials("test-access", "test-secret"),
            new AmazonS3Config
            {
                ServiceURL = s3.ServiceUrl,
                ForcePathStyle = true,
                AuthenticationRegion = "us-east-1",
                RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
                ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED,
            });
        try
        {
            await client.PutBucketAsync(Bucket, Ct);
        }
        catch (AmazonS3Exception ex) when (ex.ErrorCode is "BucketAlreadyOwnedByYou" or "BucketAlreadyExists")
        {
        }

        await client.PutObjectAsync(new PutObjectRequest { BucketName = Bucket, Key = key, InputStream = new MemoryStream(content), UseChunkEncoding = false }, Ct);
    }
}
