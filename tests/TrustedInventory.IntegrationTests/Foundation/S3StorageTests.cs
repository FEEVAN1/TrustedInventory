using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Microsoft.Extensions.Configuration;
using TrustedInventory.Application.Jobs;
using TrustedInventory.Infrastructure.Files;
using TrustedInventory.Infrastructure.Jobs;

namespace TrustedInventory.IntegrationTests.Foundation;

/// <summary>An S3-compatible server (Adobe S3Mock, synthetic) with the two buckets the hosted stores use (DEC-124).</summary>
public sealed class S3Fixture : IAsyncLifetime
{
    public const string Objects = "ti-objects";
    public const string Retention = "ti-retention";

    private readonly IContainer _container = new ContainerBuilder("adobe/s3mock:4.7.0")
        .WithEnvironment("COM_ADOBE_TESTING_S3MOCK_STORE_INITIAL_BUCKETS", $"{Objects},{Retention}")
        .WithPortBinding(9090, true)
        .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(r => r.ForPort(9090).ForPath("/")))
        .Build();

    public S3StorageOptions Options(string bucket) =>
        new($"http://{_container.Hostname}:{_container.GetMappedPublicPort(9090)}", bucket, "synthetic-access", "synthetic-secret", "us-east-1");

    public Task InitializeAsync() => _container.StartAsync();

    public Task DisposeAsync() => _container.DisposeAsync().AsTask();
}

/// <summary>
/// DEC-124: the S3 object store and checkpoint store keep the file stores' rules: keys under a tenant id only, a tenant deletion removes
/// that tenant's prefix and nothing else, and a checkpoint is never overwritten with different content.
/// </summary>
public sealed class S3StorageTests(S3Fixture s3) : IClassFixture<S3Fixture>
{
    [Fact]
    [Trait("Requirement", "TEN-005")]
    [Trait("Requirement", "LFC-004")]
    public async Task Objects_live_under_their_tenant_and_a_deletion_removes_only_that_tenant()
    {
        using var store = new S3ObjectStore(s3.Options(S3Fixture.Objects));
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        await store.PutAsync($"{a}/attachments/one.pdf", [1, 2, 3], CancellationToken.None);
        await store.PutAsync($"{a}/exports/two.csv", [4, 5], CancellationToken.None);
        await store.PutAsync($"{b}/attachments/three.pdf", [6], CancellationToken.None);

        Assert.Equal([1, 2, 3], await store.GetAsync($"{a}/attachments/one.pdf", CancellationToken.None));
        Assert.Null(await store.GetAsync($"{a}/attachments/missing.pdf", CancellationToken.None));

        foreach (var bad in new[] { "no-tenant.pdf", "not-a-guid/x.pdf", $"{a}/../{b}/three.pdf", $"{a}//x.pdf", $"{a}/./x.pdf" })
        {
            await Assert.ThrowsAsync<ArgumentException>(() => store.PutAsync(bad, [0], CancellationToken.None));
            await Assert.ThrowsAsync<ArgumentException>(() => store.GetAsync(bad, CancellationToken.None));
        }

        Assert.Equal(2, await store.DeleteTenantAsync(a, CancellationToken.None));
        Assert.Null(await store.GetAsync($"{a}/exports/two.csv", CancellationToken.None));
        Assert.Equal([6], await store.GetAsync($"{b}/attachments/three.pdf", CancellationToken.None));
        Assert.Equal(0, await store.DeleteTenantAsync(a, CancellationToken.None));
    }

    [Fact]
    [Trait("Requirement", "AUD-003")]
    [Trait("Requirement", "AT-AUD-01")]
    public async Task A_checkpoint_copy_is_written_once_and_read_back_in_date_order()
    {
        using var store = new S3RetentionStore(s3.Options(S3Fixture.Retention));
        var tenant = Guid.NewGuid();
        var day2 = Record(tenant, new DateOnly(2026, 12, 2), "b");
        var day1 = Record(tenant, new DateOnly(2026, 12, 1), "a");
        Assert.Equal($"s3://{S3Fixture.Retention}/{tenant}/2026-12-02.json", await store.WriteCheckpointAsync(day2, CancellationToken.None));
        await store.WriteCheckpointAsync(day1, CancellationToken.None);
        // The same record again is accepted; a different one for the same day is refused.
        await store.WriteCheckpointAsync(day1, CancellationToken.None);
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.WriteCheckpointAsync(Record(tenant, new DateOnly(2026, 12, 1), "x"), CancellationToken.None));

        var read = await store.ReadCheckpointsAsync(tenant, CancellationToken.None);
        Assert.Equal([day1, day2], read);
        Assert.Empty(await store.ReadCheckpointsAsync(Guid.NewGuid(), CancellationToken.None));
    }

    [Fact]
    [Trait("Requirement", "AUD-003")]
    public void The_checkpoint_bucket_uses_its_own_name_and_keys_and_inherits_only_what_it_leaves_out()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Storage:S3:ServiceUrl"] = "https://s3.example.test", ["Storage:S3:Bucket"] = "objects", ["Storage:S3:AccessKey"] = "objects-access",
            ["Storage:S3:SecretKey"] = "objects-secret", ["Storage:S3:PathStyle"] = "false",
            ["Audit:RetentionS3:Bucket"] = "retention", ["Audit:RetentionS3:AccessKey"] = "retention-access", ["Audit:RetentionS3:SecretKey"] = "retention-secret",
        }).Build();
        Assert.Equal(new S3StorageOptions("https://s3.example.test", "objects", "objects-access", "objects-secret", "auto", false),
            S3ObjectStore.Options(config));
        Assert.Equal(new S3StorageOptions("https://s3.example.test", "retention", "retention-access", "retention-secret", "auto", false),
            S3ObjectStore.Options(config, "Audit:RetentionS3"));
    }

    private static AuditCheckpointRecord Record(Guid tenant, DateOnly date, string hash) =>
        new(tenant, date, date.DayNumber, hash.PadLeft(64, '0'), "signature-" + hash, "synthetic-key");
}
