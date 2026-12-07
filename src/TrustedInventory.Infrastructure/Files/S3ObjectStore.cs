using System.Net;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using TrustedInventory.Application.Operations;

namespace TrustedInventory.Infrastructure.Files;

/// <summary>Where the S3-compatible object store is and how to sign in to it (DEC-124). The keys come from the secret store.</summary>
public sealed record S3StorageOptions(string ServiceUrl, string Bucket, string AccessKey, string SecretKey, string Region);

/// <summary>
/// Object store on an S3-compatible bucket (DEC-124): staging on Railway, where the API and the worker cannot share a disk. Keys are
/// checked exactly as the file store checks them (a tenant id, then safe segments), so a tenant's objects always sit under its own prefix
/// (TEN-005) and a deletion removes only that prefix (LFC-004). The bucket is private; downloads go through the API's signed links.
/// </summary>
public sealed class S3ObjectStore : IObjectStore, IDisposable
{
    private readonly AmazonS3Client _client;
    private readonly string _bucket;

    public S3ObjectStore(S3StorageOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _bucket = options.Bucket;
        _client = CreateClient(options);
    }

    internal static AmazonS3Client CreateClient(S3StorageOptions options) =>
        new(new BasicAWSCredentials(options.AccessKey, options.SecretKey), new AmazonS3Config
        {
            ServiceURL = options.ServiceUrl,
            AuthenticationRegion = options.Region,
            ForcePathStyle = true,
            // S3-compatible services do not all accept the SDK's default request checksums; send them only when an operation needs one.
            RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
            ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED,
        });

    /// <summary>The S3 settings (<c>Storage:S3</c>), every one required (fail closed); <paramref name="bucket"/> overrides the bucket.</summary>
    internal static S3StorageOptions Options(Microsoft.Extensions.Configuration.IConfiguration configuration, string? bucket = null) => new(
        DependencyInjection.Required(configuration, "Storage:S3:ServiceUrl"), bucket ?? DependencyInjection.Required(configuration, "Storage:S3:Bucket"),
        DependencyInjection.Required(configuration, "Storage:S3:AccessKey"), DependencyInjection.Required(configuration, "Storage:S3:SecretKey"),
        configuration["Storage:S3:Region"] ?? "auto");

    public async Task PutAsync(string key, byte[] content, CancellationToken ct)
    {
        Validate(key);
        using var body = new MemoryStream(content, writable: false);
        await _client.PutObjectAsync(new PutObjectRequest { BucketName = _bucket, Key = key, InputStream = body, AutoCloseStream = false }, ct);
    }

    public async Task<byte[]?> GetAsync(string key, CancellationToken ct)
    {
        Validate(key);
        try
        {
            using var response = await _client.GetObjectAsync(_bucket, key, ct);
            using var buffer = new MemoryStream();
            await response.ResponseStream.CopyToAsync(buffer, ct);
            return buffer.ToArray();
        }
        catch (AmazonS3Exception ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public async Task<int> DeleteTenantAsync(Guid tenantId, CancellationToken ct)
    {
        var prefix = tenantId.ToString("D") + "/";
        var removed = 0;
        string? token = null;
        do
        {
            var page = await _client.ListObjectsV2Async(new ListObjectsV2Request { BucketName = _bucket, Prefix = prefix, ContinuationToken = token }, ct);
            var keys = page.S3Objects ?? [];
            // One object at a time: some S3-compatible services refuse multi-object deletes without a checksum, and deletion is a rare job.
            foreach (var item in keys)
            {
                await _client.DeleteObjectAsync(_bucket, item.Key, ct);
                removed++;
            }
            token = page.IsTruncated == true ? page.NextContinuationToken : null;
        }
        while (token is not null);
        return removed;
    }

    public void Dispose() => _client.Dispose();

    private static void Validate(string key)
    {
        var parts = key.Split('/');
        if (parts.Length < 2 || !Guid.TryParse(parts[0], out _) || parts.Any(p => p is "" or "." or ".." || p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
            throw new ArgumentException("Object keys are '<tenant id>/<name>' with safe path segments.", nameof(key));
    }
}
