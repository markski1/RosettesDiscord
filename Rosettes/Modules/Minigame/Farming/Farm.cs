using Discord;
using Discord.WebSocket;
using Rosettes.Core;
using Rosettes.Database;
using Rosettes.Modules.Engine;
using Rosettes.Modules.Minigame.Pets;

// ReSharper disable InconsistentNaming

namespace Rosettes.Modules.Minigame.Farming;

public static class Farm
{
    private const int SecondsBuffer = 3;

    private const int WaterBaseSeconds = 1800;              // 30 minutes
    private const int WaterRandomChunkSeconds = 300;        // 5 minutes
    private const int WaterRandomChunks = 4;

    private const int GrowthHoursBase = 3;
    private const int GrowthHoursRandomMaxExclusive = 4;
    private const int GrowthWateringReductionSeconds = 3600;

    private static string Pluralize(int count, string singular, string plural) =>
        count == 1 ? singular : plural;

    private static int Now() => Global.CurrentUnix();

    // Quality tiers (affect yield)
    private enum CropQuality
    {
        Bad,
        Good,
        Great
    }

    private static CropQuality RollCropQuality()
    {
        // Target odds:
        // Great: 15%
        // Bad:   20%
        // Good:  65%
        int roll = Global.Randomize(100); // 0..99

        if (roll < 15) return CropQuality.Great;
        if (roll < 35) return CropQuality.Bad;

        return CropQuality.Good;
    }

    private static int ApplyQualityMultiplier(int baseAmount, CropQuality quality)
    {
        // Good = 1x, Bad = 0.75x, Great = 1.25x
        return quality switch
        {
            CropQuality.Bad => (baseAmount * 3) / 4,
            CropQuality.Great => (baseAmount * 5) / 4,
            _ => baseAmount
        };
    }

    private static string QualityLabel(CropQuality quality) =>
        quality switch
        {
            CropQuality.Great => "Great",
            CropQuality.Bad => "Bad",
            _ => "Good"
        };

    private static Crop BuildCropForPlot(User dbUser, int cropType, int plotId)
    {
        // 3-second buffers on each to print a rounded-up time.
        var now = Now();
        int growTime = now + (3600 * GrowthHoursBase) + (3600 * Global.Randomize(GrowthHoursRandomMaxExclusive)) + SecondsBuffer;
        int waterTime = now + WaterBaseSeconds + SecondsBuffer;

        return new Crop(plotId, dbUser.Id, growTime, waterTime, cropType);
    }

    private static string GetHarvest(int id) =>
        id switch
        {
            1 => "tomato",
            2 => "carrot",
            3 => "potato",
            _ => "invalid crop"
        };

    public static async Task ShowFarm(SocketInteraction interaction, IUser user)
    {
        User dbUser = await UserEngine.GetDbUser(user);
        var crops = await FarmRepository.GetUserCrops(dbUser);
        int plots = await FarmRepository.FetchInventoryItem(dbUser, "plots");
        var degradedPlots = await FarmEngine.GetDegradedPlots(dbUser);
        int seeds = await FarmEngine.GetItem(dbUser, "seedbag");
        int dabloons = await FarmEngine.GetItem(dbUser, "dabloons");

        var farm = BuildFarm(dbUser, crops, plots, degradedPlots, seeds, dabloons);
        await FarmEngine.SendResponseAsync(interaction, components: farm, flags: MessageFlags.ComponentsV2);
    }

    private static MessageComponent BuildFarm(User dbUser, IEnumerable<Crop> crops, int plots,
        List<int> degradedPlots, int seeds, int dabloons)
    {
        var container = Global.MakeRosettesContainer(Global.GreenAccent);
        container.WithTextDisplay("### Your farm");
        var cropsByPlot = crops.ToDictionary(c => c.PlotId);
        bool anyCanBePlanted = false;
        bool anyCanBeWatered = false;
        bool anyCanBeHarvested = false;

        int now = Now();

        List<string> plotLines = [];
        for (int i = 1; i <= plots; i++)
        {
            if (degradedPlots.Contains(i))
            {
                plotLines.Add($"Plot {i} - Withered");
                continue;
            }

            if (!cropsByPlot.TryGetValue(i, out var crop))
            {
                plotLines.Add($"Plot {i} - Empty");
                anyCanBePlanted = true;
                continue;
            }

            plotLines.Add(DescribeCrop(crop, now));
            if (crop.UnixGrowth < now) anyCanBeHarvested = true;
            else if (crop.UnixNextWater < now) anyCanBeWatered = true;
        }

        container.WithTextDisplay(string.Join("\n", plotLines));
        bool canFish = dbUser.CanFish();
        string fishing = canFish ? "Fishing available" : $"Fish again <t:{dbUser.GetFishTime()}:R>";
        container.WithTextDisplay($"{seeds} {Pluralize(seeds, "seed", "seeds")} - {dabloons} dabloons - {fishing}");

        ActionRowBuilder actions = new();
        if (anyCanBeHarvested) actions.WithButton("Harvest", "crops_harvest", ButtonStyle.Success, emote: new Emoji("🌾"));
        if (anyCanBeWatered) actions.WithButton("Water", "crops_water", ButtonStyle.Secondary, emote: new Emoji("💧"));
        if (anyCanBePlanted)
        {
            if (seeds > 0) actions.WithButton("Plant", "crops_plant", ButtonStyle.Secondary, emote: new Emoji("🌱"));
            else actions.WithButton("Shop", "shop", ButtonStyle.Secondary, emote: new Emoji("🛒"));
        }
        if (degradedPlots.Count > 0)
        {
            Global.AddFooter(container, $"Restore all withered plots for {FarmEngine.RestoreCost} dabloons.");
            actions.WithButton("Restore", "plots_repair", ButtonStyle.Secondary, emote: new Emoji("🔧"));
        }
        if (canFish) actions.WithButton("Fish", "fish", ButtonStyle.Secondary, emote: new Emoji("🎣"));
        actions.WithButton("Inventory", "inventory", ButtonStyle.Secondary, emote: new Emoji("🎒"));
        container.WithActionRow(actions);
        Global.AddAuthorFooter(container, dbUser);

        return new ComponentBuilderV2().WithContainer(container).Build();
    }

    private static string DescribeCrop(Crop crop, int now)
    {
        string plot = $"Plot {crop.PlotId} - {FarmEngine.GetItemName(GetHarvest(crop.CropType))}";
        if (crop.UnixGrowth < now) return $"{plot} - **Ready to harvest**";

        string water = "";
        if (crop.UnixNextWater < now) water = " - Needs water";
        else if (crop.UnixNextWater < crop.UnixGrowth) water = $" - Water <t:{crop.UnixNextWater}:R>";
        return $"{plot}{water} - Harvest <t:{crop.UnixGrowth}:R>";
    }

    public static async Task PlantSeed(SocketInteraction interaction, IUser user)
    {
        User dbUser = await UserEngine.GetDbUser(user);

        var toolStatus = await FarmEngine.GetItem(dbUser, "farmtools");

        if (toolStatus <= 0)
        {
            await FarmEngine.SendError(interaction, "Your farm tools broke. Pick up a new set at the shop.", showShop: true);
            return;
        }

        List<Crop> fieldsToList = (await FarmRepository.GetUserCrops(dbUser)).ToList();

        int plots = await FarmRepository.FetchInventoryItem(dbUser, "plots");

        int seeds = await FarmRepository.FetchInventoryItem(dbUser, "seedbag");

        if (seeds <= 0)
        {
            await FarmEngine.SendError(interaction, "You’re out of seeds. Pick some up at the shop.", showShop: true);
            return;
        }

        List<int> occupiedPlots = [];
        occupiedPlots.AddRange(fieldsToList.Select(field => field.PlotId));

        var degradedPlots = await FarmEngine.GetDegradedPlots(dbUser);
        occupiedPlots.AddRange(degradedPlots);

        if (occupiedPlots.Count >= plots)
        {
            await FarmEngine.SendError(interaction, "No plots are available for planting.");
            return;
        }

        int freePlots = plots - occupiedPlots.Count;

        List<Crop> plantedCrops = [];

        bool ranOutSeeds = false;
        bool toolsBroken = false;
        int totalToolDamage = 0;

        for (int i = 0; i < freePlots; i++)
        {
            if (seeds == 0)
            {
                ranOutSeeds = true;
                break;
            }

            int plotId = 1;
            while (occupiedPlots.Contains(plotId)) plotId++;

            occupiedPlots.Add(plotId);

            if (plotId > plots) break;

            int roll = Global.Randomize(55);

            int type = roll switch
            {
                < 10 => 1,
                < 30 => 2,
                _ => 3
            };

            var plantedCrop = BuildCropForPlot(dbUser, type, plotId);
            plantedCrops.Add(plantedCrop);

            seeds--;

            int damage = 3 + Global.Randomize(3);
            toolStatus -= damage;
            totalToolDamage += damage;

            if (toolStatus > 0) continue;

            toolsBroken = true;
            break;
        }

        if (plantedCrops.Count > 0)
        {
            bool success = await FarmRepository.ApplyPlantingResults(dbUser, plantedCrops, plantedCrops.Count, totalToolDamage);
            if (!success)
            {
                await FarmEngine.SendError(interaction, "Couldn’t save your planting. Please try again.");
                return;
            }
        }

        var container = Global.MakeRosettesContainer(Global.GreenAccent);
        int now = Now();
        container.WithTextDisplay(string.Join("\n", plantedCrops.Select(crop => DescribeCrop(crop, now))));
        if (toolsBroken) container.WithTextDisplay("Your farm tools broke.");
        if (ranOutSeeds) container.WithTextDisplay("You ran out of seeds before planting every plot.");

        int count = plantedCrops.Count;
        Global.AddAuthorFooter(container, dbUser, $"{count} {Pluralize(count, "seed", "seeds")} planted - {dbUser.AddExp(count * 5)}");
        ActionRowBuilder actions = new();
        if (toolsBroken || ranOutSeeds) actions.WithButton("Shop", "shop", ButtonStyle.Primary, emote: new Emoji("🛒"));
        actions.WithButton("Farm", "farm", ButtonStyle.Secondary, emote: new Emoji("🏡"));
        container.WithActionRow(actions);

        ComponentBuilderV2 comps = new();
        comps.WithContainer(container);

        await FarmEngine.SendResponseAsync(interaction, components: comps.Build(), flags: MessageFlags.ComponentsV2);
    }

    public static async Task WaterCrops(SocketInteraction interaction, IUser user)
    {
        User dbUser = await UserEngine.GetDbUser(user);

        int count = 0;

        int now = Now();

        List<Crop> cropsToList = (await FarmRepository.GetUserCrops(dbUser)).ToList();

        List<string> plotTexts = [];
        List<Crop> wateredCrops = [];

        foreach (var crop in cropsToList.Where(crop => crop.UnixGrowth >= now && crop.UnixNextWater < now))
        {
            crop.UnixNextWater = now + WaterBaseSeconds + (WaterRandomChunkSeconds * Global.Randomize(WaterRandomChunks));
            crop.UnixGrowth -= GrowthWateringReductionSeconds;

            wateredCrops.Add(crop);

            plotTexts.Add(DescribeCrop(crop, now));
            count++;
        }

        if (count == 0)
        {
            await FarmEngine.SendError(interaction, "None of your crops need water yet.");
            return;
        }

        if (!await FarmRepository.ApplyWateringResults(wateredCrops))
        {
            await FarmEngine.SendError(interaction, "Couldn’t save the watering. Please try again.");
            return;
        }

        int expIncrease = 5 * count;

        int foundPet = await PetEngine.RollForPet(dbUser);
        if (foundPet > 0)
            expIncrease = (expIncrease * 5) / 2;

        var container = Global.MakeRosettesContainer(Global.GreenAccent);
        container.WithTextDisplay(string.Join("\n", plotTexts));
        if (foundPet > 0) container.WithTextDisplay($"New pet - {PetEngine.PetNames(foundPet)}");
        Global.AddAuthorFooter(container, dbUser, $"{count} {Pluralize(count, "plot", "plots")} watered - {dbUser.AddExp(expIncrease)}");

        ActionRowBuilder actions = new();
        if (cropsToList.Any(crop => crop.UnixGrowth < now)) actions.WithButton("Harvest", "crops_harvest", ButtonStyle.Success, emote: new Emoji("🌾"));
        if (foundPet > 0) actions.WithButton("Pets", "pets", ButtonStyle.Secondary, emote: new Emoji("🐾"));
        actions.WithButton("Farm", "farm", ButtonStyle.Secondary, emote: new Emoji("🏡"));
        container.WithActionRow(actions);

        ComponentBuilderV2 comps = new();
        comps.WithContainer(container);

        await FarmEngine.SendResponseAsync(interaction, components: comps.Build(), flags: MessageFlags.ComponentsV2);
    }

    public static async Task HarvestCrops(SocketInteraction interaction, IUser user)
    {
        User dbUser = await UserEngine.GetDbUser(user);

        var toolStatus = await FarmEngine.GetItem(dbUser, "farmtools");
        if (toolStatus <= 0)
        {
            await FarmEngine.SendError(interaction, "Your farm tools broke. Pick up a new set at the shop.", showShop: true);
            return;
        }

        int now = Now();

        int count = 0;
        int expIncrease = 0;
        int degradedPlotMask = 0;
        bool canReplant = false;

        List<string> harvestTexts = [];
        Dictionary<string, int> rewards = [];

        int totalPlots = await FarmRepository.FetchInventoryItem(dbUser, "plots");
        List<Crop> cropsToHarvest = (await FarmRepository.GetUserCrops(dbUser))
            .Where(crop => crop.UnixGrowth < now)
            .ToList();

        foreach (var crop in cropsToHarvest)
        {
            string harvest = GetHarvest(crop.CropType);

            int baseEarnings = 9 + Global.Randomize(4) * 3 + Global.Randomize(4) * 3;

            var quality = RollCropQuality();
            int earnings = ApplyQualityMultiplier(baseEarnings, quality);

            rewards[harvest] = rewards.GetValueOrDefault(harvest) + earnings;
            expIncrease += earnings;

            string qualityText = QualityLabel(quality);
            if (earnings != baseEarnings) qualityText += $" ({baseEarnings} → {earnings})";
            harvestTexts.Add($"Plot {crop.PlotId} - {FarmEngine.GetItemName(harvest)} × **{earnings}** - {qualityText}");
            count++;

            if (totalPlots > 1 && Global.Chance(15))
            {
                degradedPlotMask |= 1 << (crop.PlotId - 1);
                harvestTexts.Add($"Plot {crop.PlotId} withered. Restore it from your farm.");
            }
            else canReplant = true;
        }

        if (count == 0)
        {
            await FarmEngine.SendError(interaction, "None of your crops are ready to harvest yet.");
            return;
        }

        int damage = 3 + Global.Randomize(2);
        toolStatus -= damage;

        bool harvestApplied = await FarmRepository.ApplyHarvestResults(dbUser, cropsToHarvest, rewards, damage, degradedPlotMask);
        if (!harvestApplied)
        {
            await FarmEngine.SendError(interaction, "Couldn’t save your harvest. Please try again.");
            return;
        }

        int foundPet = await PetEngine.RollForPet(dbUser);
        if (foundPet > 0)
            expIncrease = (expIncrease * 5) / 2;

        var container = Global.MakeRosettesContainer(Global.GreenAccent);
        container.WithTextDisplay(string.Join("\n", harvestTexts));
        if (foundPet > 0) container.WithTextDisplay($"New pet - {PetEngine.PetNames(foundPet)}");
        if (toolStatus <= 0) container.WithTextDisplay("Your farm tools broke.");
        Global.AddAuthorFooter(container, dbUser, $"{count} {Pluralize(count, "plot", "plots")} harvested - {dbUser.AddExp(expIncrease)}");

        ActionRowBuilder actions = new();
        if (toolStatus <= 0) actions.WithButton("Shop", "shop", ButtonStyle.Primary, emote: new Emoji("🛒"));
        else if (canReplant) actions.WithButton("Plant", "crops_plant", ButtonStyle.Success, emote: new Emoji("🌱"));
        if (foundPet > 0) actions.WithButton("Pets", "pets", ButtonStyle.Secondary, emote: new Emoji("🐾"));
        actions.WithButton("Farm", "farm", ButtonStyle.Secondary, emote: new Emoji("🏡"));
        container.WithActionRow(actions);

        ComponentBuilderV2 comps = new();
        comps.WithContainer(container);

        await FarmEngine.SendResponseAsync(interaction, components: comps.Build(), flags: MessageFlags.ComponentsV2);
    }

    public static async Task RestorePlots(SocketInteraction interaction, IUser user)
    {
        User dbUser = await UserEngine.GetDbUser(user);

        var degradedPlots = await FarmEngine.GetDegradedPlots(dbUser);
        if (degradedPlots.Count == 0)
        {
            await FarmEngine.SendResponseAsync(interaction, "None of your plots need repair.", ephemeral: true);
            return;
        }

        bool success = await FarmEngine.RestoreAllPlots(dbUser);
        if (!success)
        {
            await FarmEngine.SendResponseAsync(interaction, $"You don't have {FarmEngine.RestoreCost} dabloons to repair your plots.", ephemeral: true);
            return;
        }

        var container = Global.MakeRosettesContainer(Global.GreenAccent);
        container.WithTextDisplay($"Restored {degradedPlots.Count} {Pluralize(degradedPlots.Count, "plot", "plots")} for {FarmEngine.RestoreCost} dabloons.");
        Global.AddAuthorFooter(container, dbUser);
        container.WithActionRow(new ActionRowBuilder()
            .WithButton("Plant", "crops_plant", ButtonStyle.Success, emote: new Emoji("🌱"))
            .WithButton("Farm", "farm", ButtonStyle.Secondary, emote: new Emoji("🏡")));

        ComponentBuilderV2 comps = new();
        comps.WithContainer(container);

        await FarmEngine.SendResponseAsync(interaction, components: comps.Build(), flags: MessageFlags.ComponentsV2);
    }
}

// Database constructor for crops.
public class Crop(int plot_id, ulong user_id, int unix_growth, int unix_next_water, int crop_type)
{
    public int PlotId { get; init; } = plot_id;
    public ulong UserId { get; init; } = user_id;
    public int UnixGrowth { get; set; } = unix_growth;
    public int UnixNextWater { get; set; } = unix_next_water;
    public int CropType { get; init; } = crop_type;
}
