using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using TrustedInventory.Application.Jobs;

namespace TrustedInventory.Infrastructure.Jobs;

public static class WorkerRegistration
{
    /// <summary>
    /// Registers background jobs and their adapters. Development uses the clearly simulated sink and retention
    /// store; missing signing or storage settings stop startup (fail closed, section 18).
    /// </summary>
    public static IServiceCollection AddWorkerInfrastructure(this IServiceCollection services, IConfiguration config)
    {
        services.AddSingleton(WorkerOptions.From(config));
        services.AddSingleton(CheckpointSigningOptions.From(config));
        // Checkpoint copies: the simulated folder by default, or their own S3-compatible bucket where the object store is S3 (DEC-124).
        IRetentionStore retention = config["Storage:Provider"] == "s3"
            ? new S3RetentionStore(Files.S3ObjectStore.Options(config, DependencyInjection.Required(config, "Audit:RetentionBucket")))
            : new SimulatedFileRetentionStore(DependencyInjection.Required(config, "Audit:RetentionDirectory"));

        services.AddSingleton<TenantJobRunner>();
        services.AddSingleton<IOutboxSink, SimulatedLoggingOutboxSink>();
        services.AddSingleton(retention);
        services.AddSingleton<OutboxDispatcher>();
        services.AddSingleton<IdempotencyCleanupJob>();
        services.AddSingleton<AuditCheckpointJob>();
        services.AddSingleton<AuditCheckpointVerificationJob>();
        services.AddSingleton<LedgerReconciliationJob>();
        services.AddSingleton<ReservationExpiryJob>();
        services.AddSingleton<ExportGenerationJob>();
        services.AddSingleton<BillingNoticeRelayJob>();
        services.AddSingleton<Billing.PlanChangeJob>();
        services.AddSingleton<Saas.TenantDeletionJob>();
        services.AddSingleton<Organization.PlatformMonitorJob>();
        services.AddSingleton<StaleDeviceJob>();
        return services;
    }
}
