using Dapper;
using MySqlConnector;

namespace Rosettes.Database;

internal static class DatabaseMigrations
{
    private static readonly (int Version, Func<MySqlConnection, Task> Apply)[] Steps =
    [
        (1, AddDegradedPlots),
        (2, RequireUniquePets)
    ];

    public static async Task ApplyAsync()
    {
        await using var db = DatabasePool.GetConnection();
        await db.OpenAsync();
        const string lockName = "rosettes_schema_migrations";
        if (await db.ExecuteScalarAsync<int>("SELECT GET_LOCK(@lockName, 30)", new { lockName }) != 1)
            throw new InvalidOperationException("Could not acquire the Rosettes migration lock.");

        try
        {
            await db.ExecuteAsync("""
                CREATE TABLE IF NOT EXISTS schema_migrations (
                    version INT PRIMARY KEY,
                    applied_at TIMESTAMP NOT NULL DEFAULT CURRENT_TIMESTAMP
                ) ENGINE=InnoDB
                """);
            var applied = (await db.QueryAsync<int>("SELECT version FROM schema_migrations")).ToHashSet();
            foreach (var (version, apply) in Steps)
            {
                if (applied.Contains(version)) continue;
                await apply(db);
                await db.ExecuteAsync("INSERT INTO schema_migrations (version) VALUES (@version)", new { version });
            }
        }
        finally
        {
            await db.ExecuteAsync("SELECT RELEASE_LOCK(@lockName)", new { lockName });
        }
    }

    private static async Task AddDegradedPlots(MySqlConnection db)
    {
        const string exists = """
            SELECT 1 FROM information_schema.columns
            WHERE table_schema = DATABASE() AND table_name = 'users_inventory' AND column_name = 'plots_degraded'
            """;
        if (!await db.ExecuteScalarAsync<bool>(exists))
            await db.ExecuteAsync("ALTER TABLE users_inventory ADD COLUMN plots_degraded INT NOT NULL DEFAULT 0");
    }

    private static async Task RequireUniquePets(MySqlConnection db)
    {
        const string exists = """
            SELECT 1 FROM information_schema.statistics
            WHERE table_schema = DATABASE() AND table_name = 'pets' AND non_unique = 0
            GROUP BY index_name
            HAVING COUNT(*) = 2 AND SUM(column_name = 'owner_id') = 1 AND SUM(column_name = 'pet_index') = 1
            """;
        if (await db.ExecuteScalarAsync<bool>(exists)) return;

        const string duplicates = """
            SELECT 1 FROM pets WHERE owner_id IS NOT NULL AND pet_index IS NOT NULL
            GROUP BY owner_id, pet_index HAVING COUNT(*) > 1 LIMIT 1
            """;
        if (await db.ExecuteScalarAsync<bool>(duplicates))
            throw new InvalidOperationException("Duplicate pets found. Reconcile duplicate (owner_id, pet_index) rows before restarting Rosettes.");

        await db.ExecuteAsync("ALTER TABLE pets ADD UNIQUE KEY uq_pets_owner_species (owner_id, pet_index)");
    }
}
