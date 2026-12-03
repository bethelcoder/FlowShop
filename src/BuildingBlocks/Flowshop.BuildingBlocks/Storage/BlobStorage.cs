using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Flowshop.BuildingBlocks.Storage;

public sealed class StorageOptions
{
    /// <summary>S3 API endpoint. Empty = AWS itself (with <see cref="Region"/>).</summary>
    public string? ServiceUrl { get; set; }
    public string Region { get; set; } = "af-south-1"; // AWS Cape Town
    public string Bucket { get; set; } = "flowshop-media";
    public string? AccessKey { get; set; }
    public string? SecretKey { get; set; }
    /// <summary>Where shoppers' browsers load files from: a CDN in production, the bucket itself in development.</summary>
    public string PublicBaseUrl { get; set; } = "http://localhost:8333/flowshop-media";
}

/// <summary>Public files (product images, logos). Keys look like "stores/{storeId}/images/{id}.webp".</summary>
public interface IBlobStorage
{
    /// <summary>Stores the file and returns its public URL.</summary>
    Task<string> PutPublicAsync(string key, Stream content, string contentType, CancellationToken ct = default);
    string PublicUrl(string key);
    bool IsOwnPublicUrl(string url);
}

/// <summary>Works with any S3-compatible service: AWS S3, Cloudflare R2, SeaweedFS (local dev) and others.</summary>
public sealed class S3BlobStorage : IBlobStorage, IDisposable
{
    private readonly AmazonS3Client _client;
    private readonly StorageOptions _options;

    public S3BlobStorage(IOptions<StorageOptions> options)
    {
        _options = options.Value;
        var config = new AmazonS3Config
        {
            ForcePathStyle = true, // bucket in the path: works for every S3-compatible service
            // Only sign/checksum when the service asks: some S3-compatible services reject the newer defaults.
            RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
            ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED,
        };
        if (string.IsNullOrWhiteSpace(_options.ServiceUrl))
            config.RegionEndpoint = Amazon.RegionEndpoint.GetBySystemName(_options.Region);
        else
        {
            config.ServiceURL = _options.ServiceUrl;
            config.AuthenticationRegion = _options.Region;
        }

        _client = string.IsNullOrEmpty(_options.AccessKey)
            ? new AmazonS3Client(config) // instance role / environment credentials in production
            : new AmazonS3Client(new BasicAWSCredentials(_options.AccessKey, _options.SecretKey), config);
    }

    public async Task<string> PutPublicAsync(string key, Stream content, string contentType, CancellationToken ct = default)
    {
        await _client.PutObjectAsync(new PutObjectRequest
        {
            BucketName = _options.Bucket,
            Key = key,
            InputStream = content,
            ContentType = contentType,
            // Keys are unique per upload, so files never change: cache them for a year.
            Headers = { CacheControl = "public, max-age=31536000, immutable" },
            AutoCloseStream = false,
        }, ct);
        return PublicUrl(key);
    }

    public string PublicUrl(string key) => $"{_options.PublicBaseUrl.TrimEnd('/')}/{key}";

    public bool IsOwnPublicUrl(string url) =>
        url.StartsWith(_options.PublicBaseUrl.TrimEnd('/') + "/", StringComparison.Ordinal);

    /// <summary>DEVELOPMENT: creates the bucket if it doesn't exist yet.</summary>
    public async Task EnsureBucketAsync(ILogger logger, CancellationToken ct = default)
    {
        try
        {
            await _client.PutBucketAsync(new PutBucketRequest { BucketName = _options.Bucket }, ct);
        }
        catch (AmazonS3Exception ex) when (ex.ErrorCode is "BucketAlreadyOwnedByYou" or "BucketAlreadyExists")
        {
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not create storage bucket {Bucket}; image uploads will fail until storage is running", _options.Bucket);
        }
    }

    public void Dispose() => _client.Dispose();
}

/// <summary>Accepts only real JPEG, PNG and WebP files (checked by their first bytes, not by name or header).</summary>
public static class ImageFiles
{
    public const long MaxBytes = 5 * 1024 * 1024;

    public static (string ContentType, string Extension)? Detect(ReadOnlySpan<byte> head)
    {
        if (head.Length >= 3 && head[0] == 0xFF && head[1] == 0xD8 && head[2] == 0xFF) return ("image/jpeg", "jpg");
        if (head.Length >= 8 && head[..8].SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A })) return ("image/png", "png");
        if (head.Length >= 12 && head[..4].SequenceEqual("RIFF"u8) && head[8..12].SequenceEqual("WEBP"u8)) return ("image/webp", "webp");
        return null;
    }
}
