using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Amazon.S3;
using Amazon.S3.Model;
using TrustedInventory.Application.Jobs;
using TrustedInventory.Infrastructure.Files;

namespace TrustedInventory.Infrastructure.Jobs;

/// <summary>
/// External audit checkpoint copies in their own S3-compatible bucket (DEC-124), one object per tenant and day, never overwritten with
/// different content: the same write-once rule as the simulated file store. It keeps checkpoints outside the database for independent
/// verification (AT-AUD-01) on hosts without a shared disk. It is not retention-locked storage: AUD-003 production storage is still D06.
/// </summary>
public sealed class S3RetentionStore(S3StorageOptions options) : IRetentionStore, IDisposable
{
    private readonly AmazonS3Client _client = S3ObjectStore.CreateClient(options);

    public async Task<string> WriteCheckpointAsync(AuditCheckpointRecord record, CancellationToken ct)
    {
        var date = record.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var key = $"{record.TenantId:D}/{date}.json";
        var content = JsonSerializer.Serialize(record);
        var existing = await ReadAsync(key, ct);
        if (existing is not null)
        {
            if (existing != content)
                throw new InvalidOperationException($"A different checkpoint already exists for {record.TenantId} on {date}.");
        }
        else
        {
            await _client.PutObjectAsync(new PutObjectRequest
            {
                BucketName = options.Bucket, Key = key, ContentBody = content, ContentType = "application/json",
            }, ct);
        }
        return $"s3://{options.Bucket}/{key}";
    }

    public async Task<IReadOnlyList<AuditCheckpointRecord>> ReadCheckpointsAsync(Guid tenantId, CancellationToken ct)
    {
        var keys = new List<string>();
        string? token = null;
        do
        {
            var page = await _client.ListObjectsV2Async(new ListObjectsV2Request { BucketName = options.Bucket, Prefix = $"{tenantId:D}/", ContinuationToken = token }, ct);
            keys.AddRange((page.S3Objects ?? []).Select(o => o.Key).Where(k => k.EndsWith(".json", StringComparison.Ordinal)));
            token = page.IsTruncated == true ? page.NextContinuationToken : null;
        }
        while (token is not null);

        var records = new List<AuditCheckpointRecord>();
        foreach (var key in keys.Order(StringComparer.Ordinal))
            records.Add(JsonSerializer.Deserialize<AuditCheckpointRecord>(await ReadAsync(key, ct) ?? throw new InvalidOperationException($"Checkpoint {key} vanished."))
                ?? throw new InvalidOperationException($"Unreadable checkpoint {key}."));
        return records;
    }

    public void Dispose() => _client.Dispose();

    private async Task<string?> ReadAsync(string key, CancellationToken ct)
    {
        try
        {
            using var response = await _client.GetObjectAsync(options.Bucket, key, ct);
            using var reader = new StreamReader(response.ResponseStream, Encoding.UTF8);
            return await reader.ReadToEndAsync(ct);
        }
        catch (AmazonS3Exception ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }
}
