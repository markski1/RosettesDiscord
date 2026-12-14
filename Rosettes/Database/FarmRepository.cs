using Dapper;
using Rosettes.Core;
using Rosettes.Modules.Engine;
using Rosettes.Modules.Minigame.Farming;

namespace Rosettes.Database;

public static class FarmRepository
{
    public static async Task<IEnumerable<Crop>> GetUserCrops(User user)
    {
        using var db = DatabasePool.GetConnection();

        const string sql = "SELECT plot_id, user_id, unix_growth, unix_next_water, crop_type FROM users_crops WHERE user_id=@Id";

        return await db.QueryAsync<Crop>(sql, new { id = user.Id });
    }

    public static async Task<bool> ApplyWateringResults(IReadOnlyCollection<Crop> wateredCrops)
    {
        if (wateredCrops.Count == 0) return true;

        using var db = DatabasePool.GetConnection();

        if (db.State == System.Data.ConnectionState.Closed)
        {
            await db.OpenAsync();
        }

        await using var transaction = await db.BeginTransactionAsync();
        const string sql = """
                           UPDATE users_crops
                           SET unix_growth=@UnixGrowth, unix_next_water=@UnixNextWater
                           WHERE plot_id=@PlotId AND user_id=@UserId
                           """;

        try
        {
            var parameters = wateredCrops.Select(crop => new
            {
                crop.UnixGrowth,
                crop.UnixNextWater,
                crop.PlotId,
                crop.UserId
            });
            int updated = await db.ExecuteAsync(sql, parameters, transaction);

            if (updated != wateredCrops.Count)
            {
                await transaction.RollbackAsync();
                return false;
            }

            await transaction.CommitAsync();
            return true;
        }
        catch (Exception ex)
        {
            try { await transaction.RollbackAsync(); } catch { }
            Global.GenerateErrorMessage("sql-applywatering", $"Transaction failed: {ex.Message}");
            return false;
        }
    }

    public static async Task<bool> ApplyPlantingResults(User user, IReadOnlyCollection<Crop> crops, int toolDamage)
    {
        if (crops.Count == 0 || toolDamage <= 0) return false;

        var parameters = new DynamicParameters();
        List<string> rows = [];
        int mask = 0;
        foreach (var crop in crops)
        {
            if (crop.UserId != user.Id || crop.PlotId is < 1 or > 3) return false;
            int i = rows.Count;
            rows.Add($"(@plot{i}, @id, @growth{i}, @water{i}, @type{i})");
            parameters.Add($"plot{i}", crop.PlotId);
            parameters.Add($"growth{i}", crop.UnixGrowth);
            parameters.Add($"water{i}", crop.UnixNextWater);
            parameters.Add($"type{i}", crop.CropType);
            mask |= 1 << (crop.PlotId - 1);
        }

        parameters.Add("id", user.Id);
        const string update = """
            UPDATE users_inventory
            SET seedbag = seedbag - @seeds, farmtools = farmtools - @toolDamage
            WHERE id = @id AND seedbag >= @seeds AND farmtools > 0
              AND plots >= @lastPlot AND (plots_degraded & @mask) = 0
            """;
        string insert = $"""
            INSERT INTO users_crops (plot_id, user_id, unix_growth, unix_next_water, crop_type)
            VALUES {string.Join(", ", rows)}
            """;

        using var db = DatabasePool.GetConnection();
        await db.OpenAsync();
        await using var transaction = await db.BeginTransactionAsync();
        try
        {
            var costs = new { user.Id, seeds = crops.Count, toolDamage, lastPlot = crops.Max(c => c.PlotId), mask };
            if (await db.ExecuteAsync(update, costs, transaction) != 1) return false;
            if (await db.ExecuteAsync(insert, parameters, transaction) != crops.Count) return false;
            await transaction.CommitAsync();
            return true;
        }
        catch (Exception ex)
        {
            Global.GenerateErrorMessage("sql-applyplanting", $"Transaction failed: {ex.Message}");
            return false;
        }
    }

    public static async Task<bool> ApplyHarvestResults(User user, IReadOnlyCollection<Crop> crops,
        IReadOnlyDictionary<string, int> rewards, int toolDamage, int degradedPlotMask)
    {
        if (crops.Count == 0 || toolDamage <= 0 || crops.Any(crop => crop.UserId != user.Id)) return false;
        if (rewards.Keys.Any(item => item is not ("tomato" or "carrot" or "potato"))) return false;

        const string update = """
            UPDATE users_inventory
            SET tomato = tomato + @tomatoes, carrot = carrot + @carrots, potato = potato + @potatoes,
                farmtools = farmtools - @toolDamage, plots_degraded = plots_degraded | @degradedPlotMask
            WHERE id = @id AND farmtools > 0
            """;
        const string delete = """
            DELETE FROM users_crops WHERE user_id = @id AND plot_id IN @plots AND unix_growth < @now
            """;

        using var db = DatabasePool.GetConnection();
        await db.OpenAsync();
        await using var transaction = await db.BeginTransactionAsync();
        try
        {
            var changes = new
            {
                user.Id, toolDamage, degradedPlotMask,
                tomatoes = rewards.GetValueOrDefault("tomato"),
                carrots = rewards.GetValueOrDefault("carrot"),
                potatoes = rewards.GetValueOrDefault("potato")
            };
            if (await db.ExecuteAsync(update, changes, transaction) != 1) return false;
            var selection = new { user.Id, plots = crops.Select(c => c.PlotId).ToArray(), now = Global.CurrentUnix() };
            if (await db.ExecuteAsync(delete, selection, transaction) != crops.Count) return false;
            await transaction.CommitAsync();
            return true;
        }
        catch (Exception ex)
        {
            Global.GenerateErrorMessage("sql-applyharvest", $"Transaction failed: {ex.Message}");
            return false;
        }
    }

    public static async Task<Inventory> GetInventory(User user)
    {
        const string sql = """
            SELECT dabloons, seedbag, plots, plots_degraded AS DegradedMask, farmtools, fishpole,
                   tomato, carrot, potato, fish, uncommonfish, rarefish, shrimp, garbage
            FROM users_inventory WHERE id = @id
            """;
        using var db = DatabasePool.GetConnection();
        return await db.QuerySingleAsync<Inventory>(sql, new { user.Id });
    }

    private static async Task<bool> UpdateInventory(string sql, object parameters, string source)
    {
        using var db = DatabasePool.GetConnection();
        try
        {
            return await db.ExecuteAsync(sql, parameters) == 1;
        }
        catch (Exception ex)
        {
            Global.GenerateErrorMessage(source, $"Inventory update failed: {ex.Message}");
            return false;
        }
    }

    public static async Task<bool> TryConsumeInventoryItem(User user, string item, int amount)
    {
        if (!FarmEngine.IsValidItem(item) || amount <= 0) return false;

        string sql = $"""
                     UPDATE users_inventory
                     SET `{item}` = `{item}` - @amount
                     WHERE id=@id AND `{item}` >= @amount
                     """;

        return await UpdateInventory(sql, new { amount, user.Id }, "sql-consumeinventory");
    }

    public static async Task<bool> ApplyFishingResults(User user, string caughtItem, int toolDamage)
    {
        if (!FarmEngine.IsValidItem(caughtItem) || caughtItem == "dabloons" || toolDamage <= 0)
            return false;

        string sql = $"""
                     UPDATE users_inventory
                     SET `{caughtItem}` = `{caughtItem}` + 1,
                         fishpole = fishpole - @toolDamage
                     WHERE id=@id AND fishpole > 0
                     """;

        return await UpdateInventory(sql, new { toolDamage, user.Id }, "sql-applyfishing");
    }

    public static async Task<bool> TryPurchaseInventoryItem(
        User user,
        string item,
        int amount,
        int cost,
        bool replaceItem = false,
        int? maximumCurrentValue = null)
    {
        if (!FarmEngine.IsValidItem(item) || item == "dabloons" || amount <= 0 || cost <= 0)
            return false;

        string itemUpdate = replaceItem
            ? $"`{item}` = @amount"
            : $"`{item}` = `{item}` + @amount";
        string maximumCondition = maximumCurrentValue.HasValue
            ? $" AND `{item}` < @maximumCurrentValue"
            : "";
        string sql = $"""
                     UPDATE users_inventory
                     SET dabloons = dabloons - @cost, {itemUpdate}
                     WHERE id = @id AND dabloons >= @cost{maximumCondition}
                     """;

        return await UpdateInventory(sql, new { amount, cost, user.Id, maximumCurrentValue }, "sql-purchaseitem");
    }

    public static async Task<bool> TrySellInventoryItem(User user, string item, int amount, int proceeds)
    {
        if (!FarmEngine.IsValidItem(item) || item == "dabloons" || amount <= 0 || proceeds <= 0)
            return false;

        string sql = $"""
                     UPDATE users_inventory
                     SET `{item}` = `{item}` - @amount, dabloons = dabloons + @proceeds
                     WHERE id = @id AND `{item}` >= @amount
                     """;

        return await UpdateInventory(sql, new { amount, proceeds, user.Id }, "sql-sellitem");
    }

    public static async Task<bool> TryRestorePlots(User user, int cost)
    {
        if (cost <= 0) return false;

        const string sql = """
                           UPDATE users_inventory
                           SET dabloons = dabloons - @cost, plots_degraded = 0
                           WHERE id = @id AND dabloons >= @cost AND plots_degraded != 0
                           """;

        return await UpdateInventory(sql, new { cost, user.Id }, "sql-restoreplots");
    }
}
