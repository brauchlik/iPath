using System.Globalization;
using System.Net;
using Amazon.Runtime;
using Amazon.S3;
using iPath.Application.LegacyImport;
using Microsoft.Extensions.Configuration;

namespace iPath.Infrastructure.LegacyImport;

// "LegacyImport:Images": the local S3 that holds the legacy originals (the migration store, doc 31 §1). Endpoint, bucket,
// keys and the key template come from user secrets or the environment only. KeyTemplate tokens: {id} (the legacy object
// id), {dir} (id / 1000, the PHP data folder), {filename} and {origname} (from the image's payload). The default is the
// PHP layout under the bucket: "{dir}/{id}.data".
public sealed record LegacyImageSourceSettings(string? ServiceUrl, string? Bucket, string? AccessKey, string? SecretKey, string Region, string KeyTemplate)
{
    public const string SectionName = "LegacyImport:Images";
    public const string DefaultKeyTemplate = "{dir}/{id}.data";

    public bool IsConfigured => ServiceUrl is { Length: > 0 } && Bucket is { Length: > 0 };

    public string KeyOf(LegacyImageKey key) => KeyTemplate
        .Replace("{id}", key.ObjectId.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
        .Replace("{dir}", (key.ObjectId / 1000).ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
        .Replace("{filename}", key.FileName ?? string.Empty, StringComparison.Ordinal)
        .Replace("{origname}", key.OriginalName ?? string.Empty, StringComparison.Ordinal);

    public static LegacyImageSourceSettings FromConfiguration(IConfiguration configuration)
    {
        var section = configuration.GetSection(SectionName);
        return new LegacyImageSourceSettings(
            section["ServiceUrl"],
            section["Bucket"],
            section["AccessKey"],
            section["SecretKey"],
            section["Region"] is { Length: > 0 } region ? region : "us-east-1",
            section["KeyTemplate"] is { Length: > 0 } template ? template : DefaultKeyTemplate);
    }
}

// Read-only S3 access with AWSSDK.S3 (Apache-2.0), path-style addressing as local S3 servers (SeaweedFS, RustFS) expect.
// Only GetObject is called.
public sealed class S3LegacyImageSource(LegacyImageSourceSettings settings) : ILegacyImageSource, IDisposable
{
    private readonly Lazy<AmazonS3Client> _client = new(() => new AmazonS3Client(
        new BasicAWSCredentials(settings.AccessKey ?? string.Empty, settings.SecretKey ?? string.Empty),
        new AmazonS3Config
        {
            ServiceURL = settings.ServiceUrl,
            ForcePathStyle = true,
            AuthenticationRegion = settings.Region,
            ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED,
            RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
        }));

    public bool IsConfigured => settings.IsConfigured;

    public async Task<Stream?> OpenAsync(LegacyImageKey key, CancellationToken ct)
    {
        try
        {
            var response = await _client.Value.GetObjectAsync(settings.Bucket, settings.KeyOf(key), ct);
            return response.ResponseStream;
        }
        catch (AmazonS3Exception ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public void Dispose()
    {
        if (_client.IsValueCreated)
        {
            _client.Value.Dispose();
        }
    }
}
