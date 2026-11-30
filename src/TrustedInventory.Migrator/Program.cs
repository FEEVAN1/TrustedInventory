using TrustedInventory.Migrator;

// Usage:
//   migrate     applies db/migrations          needs TI_MIGRATOR_CONNECTION
//   bootstrap   development/test cluster setup needs TI_SUPERUSER_CONNECTION, TI_MIGRATOR_PASSWORD,
//                                                    TI_APP_PASSWORD, TI_PLATFORM_PASSWORD, TI_CONTROL_PASSWORD,
//                                                    TI_IDENTITY_PASSWORD (DEC-114)
//   seed        SYNTHETIC development data        needs TI_CONTROL_CONNECTION (never production)
//   export-deletion-register [file]   writes the deletion register    needs TI_CONTROL_CONNECTION
//   replay-deletions [file]           replays it after a restore      needs TI_CONTROL_CONNECTION (restored environment)
var command = args.FirstOrDefault();
try
{
    switch (command)
    {
        case "migrate":
            await new MigrationRunner(Required("TI_MIGRATOR_CONNECTION"), Console.Out).ApplyAsync();
            Console.WriteLine($"schema at {MigrationRunner.LatestMigrationId}");
            return 0;
        case "bootstrap":
            await ClusterBootstrap.ApplyAsync(Required("TI_SUPERUSER_CONNECTION"), new Dictionary<string, string>
            {
                ["ti_migrator"] = Required("TI_MIGRATOR_PASSWORD"),
                ["ti_app"] = Required("TI_APP_PASSWORD"),
                ["ti_platform"] = Required("TI_PLATFORM_PASSWORD"),
                ["ti_control"] = Required("TI_CONTROL_PASSWORD"),
                ["ti_identity"] = Required("TI_IDENTITY_PASSWORD"),
            }, Console.Out);
            return 0;
        case "seed":
            await DevSeed.ApplyAsync(Required("TI_CONTROL_CONNECTION"), Console.Out);
            return 0;
        case "seed-catalog":
            // SYNTHETIC fixture plans for development stacks (D09); path defaults to docs/entitlement-catalog.json.
            await CatalogSeed.ApplyAsync(Required("TI_CONTROL_CONNECTION"),
                args.ElementAtOrDefault(1) ?? Path.Combine("docs", "entitlement-catalog.json"), Console.Out);
            return 0;
        case "export-deletion-register":
            // The live control plane's completed deletions, kept with the backups (LFC-004, docs/tenant-offboarding.md).
            await DeletionRegister.ExportAsync(Required("TI_CONTROL_CONNECTION"), args.ElementAtOrDefault(1) ?? "deletion-register.json", Console.Out);
            return 0;
        case "replay-deletions":
            // Run against a RESTORED environment with API and workers stopped, before any tenant access is opened.
            return await DeletionRegister.ReplayAsync(Required("TI_CONTROL_CONNECTION"),
                DeletionRegister.Load(args.ElementAtOrDefault(1) ?? "deletion-register.json"), Console.Out) ? 0 : 1;
        default:
            await Console.Error.WriteLineAsync("usage: TrustedInventory.Migrator migrate|bootstrap|seed|seed-catalog [catalog.json]|export-deletion-register [file]|replay-deletions [file]");
            return 2;
    }
}
catch (Exception ex) when (ex is InvalidOperationException or Npgsql.NpgsqlException)
{
    await Console.Error.WriteLineAsync(ex.Message);
    return 1;
}

static string Required(string name) =>
    Environment.GetEnvironmentVariable(name) is { Length: > 0 } value
        ? value
        : throw new InvalidOperationException($"Environment variable {name} is required.");
