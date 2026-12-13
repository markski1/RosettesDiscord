using Discord;
using Discord.Interactions;
using Discord.WebSocket;
using Rosettes.Core;
using Rosettes.Database;
using Rosettes.Modules.Engine;
using Rosettes.Modules.Engine.Guild;
using Rosettes.Modules.Minigame.Pets;

namespace Rosettes.Modules.Minigame.Farming;

public static class FarmEngine
{
    internal const int RestoreCost = 100;
    private static readonly HashSet<ulong> ActiveUsers = [];
    private static TaskCompletionSource? _drained;

    internal static Task DrainActionsAsync()
    {
        lock (ActiveUsers)
        {
            _drained ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            if (ActiveUsers.Count == 0) _drained.TrySetResult();
            return _drained.Task;
        }
    }

    public static async Task SendResponseAsync(
        IDiscordInteraction interaction,
        string? text = null,
        bool ephemeral = false,
        MessageComponent? components = null,
        MessageFlags flags = MessageFlags.None)
    {
        if (interaction.HasResponded)
            await interaction.FollowupAsync(text, ephemeral: ephemeral, components: components, flags: flags);
        else
            await interaction.RespondAsync(text, ephemeral: ephemeral, components: components, flags: flags);
    }

    public static async Task RunUserActionAsync(IDiscordInteraction interaction, Func<Task> action)
    {
        ulong userId = interaction.User.Id;
        bool acquired;
        lock (ActiveUsers)
        {
            if (_drained is not null) return;
            acquired = ActiveUsers.Add(userId);
        }
        if (!acquired)
        {
            await SendResponseAsync(interaction, "You already have a minigame action in progress.", ephemeral: true);
            return;
        }

        try
        {
            await action();
        }
        finally
        {
            lock (ActiveUsers)
            {
                ActiveUsers.Remove(userId);
                if (ActiveUsers.Count == 0) _drained?.TrySetResult();
            }
        }
    }

    internal static Task SendError(SocketInteraction interaction, string message, bool showShop = false)
    {
        var container = Global.MakeRosettesContainer(Global.ErrorColor);
        container.WithTextDisplay(message);
        if (showShop) container.WithActionRow(new ActionRowBuilder().WithButton("Shop", "shop", ButtonStyle.Secondary, emote: new Emoji("🛒")));
        var components = new ComponentBuilderV2().WithContainer(container).Build();
        return SendResponseAsync(interaction, components: components, flags: MessageFlags.Ephemeral | MessageFlags.ComponentsV2);
    }

    public static readonly Dictionary<string, (string fullName, bool can_give, bool can_pet_eat)> InventoryItems = new()
    {
        // db_name / (name / can_give / can_pet_eat)
        { "fish",           ( "🐡 Common fish",   true,    true   ) },
        { "uncommonfish",   ( "🐟 Uncommon fish", true,    true   ) },
        { "rarefish",       ( "🐠 Rare fish",     true,    true   ) },
        { "shrimp",         ( "🦐 Shrimp",        true,    true   ) },
        { "dabloons",       ( "dabloons",         true,    false  ) },
        { "garbage",        ( "🗑 Garbage",       true,    false  ) },
        { "tomato",         ( "🍅 Tomato",        true,    false  ) },
        { "carrot",         ( "🥕 Carrot",        true,    true   ) },
        { "potato",         ( "🥔 Potato",        true,    false  ) },
        { "seedbag",        ( "Seed bag",         true,    false  ) },
        { "fishpole",       ( "Fishing rod",      false,   false  ) },
        { "farmtools",      ( "Farm tools",       false,   false  ) },
        { "plots",          ( "Plot of land",     false,   false  ) },
        { "plots_degraded", ( "Withered plots",   false,   false  ) },
    };

    private static readonly Dictionary<string, (int amount, int cost)> ItemSaleChart = new()
    {
        // name / (amount / cost)
        { "fish",         (5,     3) },
        { "uncommonfish", (5,     6) },
        { "rarefish",     (1,     5) },
        { "shrimp",       (5,     5) },
        { "tomato",       (10,    6) },
        { "carrot",       (10,    5) },
        { "potato",       (10,    4) },
        { "garbage",      (5,     3) }
    };

    private static readonly Dictionary<string, int> ItemBuyChart = new()
    {
        // name / price
        { "seedbag",      5 },
        { "fishpole",     10 },
        { "farmtools",    15 },
        { "plots",        200 }
    };

    public static string GetItemName(string choice)
    {
        if (!InventoryItems.TryGetValue(choice, out var item))
            return "invalid item";

        return item.fullName;
    }

    public static bool IsValidGiveChoice(string choice)
    {
        if (!InventoryItems.TryGetValue(choice, out var item))
            return false;

        return item.can_give;
    }

    public static bool IsValidItem(string choice)
    {
        return InventoryItems.ContainsKey(choice);
    }

    public static Task<int> GetItem(User dbUser, string name) =>
        FarmRepository.FetchInventoryItem(dbUser, name);

    public static async Task<string?> GetFarmCommandError(SocketInteractionContext context)
    {
        if (context.Guild is null)
        {
            return "Farming and fishing are only available in servers.";
        }
        var dbGuild = await GuildEngine.GetDbGuild(context.Guild);
        if (!Global.CanSendMessage(context))
        {
            return "I don't have access to this channel. Please let an admin know, or try using me in other channel.";
        }
        if (!dbGuild.AllowsFarm())
        {
            return "Farming and fishing are disabled on this server.";
        }
        if (dbGuild.FarmChannel != 0 && dbGuild.FarmChannel != context.Channel.Id)
        {
            return "Try this in the server’s farm channel.";
        }
        return null;
    }

    public static async Task<string?> GetFarmComponentError(SocketMessageComponent component)
    {
        if (component.User is not SocketGuildUser guildUser || component.Channel is not IGuildChannel guildChannel)
            return "Farming and fishing are only available in servers.";

        var dbGuild = await GuildEngine.GetDbGuild(guildUser.Guild);
        if (!guildUser.Guild.CurrentUser.GetPermissions(guildChannel).SendMessages)
            return "I don't have access to this channel. Please let an admin know, or try using me in other channel.";
        if (!dbGuild.AllowsFarm())
            return "Farming and fishing are disabled on this server.";
        if (dbGuild.FarmChannel != 0 && dbGuild.FarmChannel != component.Channel.Id)
            return "Try this in the server’s farm channel.";

        return null;
    }

    public static async Task ShopAction(SocketMessageComponent component)
    {
        var dbUser = await UserEngine.GetDbUser(component.User);

        var raw = component.Data.Values.LastOrDefault();
        var parts = string.IsNullOrWhiteSpace(raw)
            ? []
            : raw.Split(':', StringSplitOptions.TrimEntries);

        string text = "Couldn’t read that shop request. Please try again.";

        switch (component.Data.CustomId)
        {
            // A purchase is composed by the name of the item purchased, and its amount (i.e., seedbag:5, fishpole:1)
            case "buy" when parts.Length == 2:
            {
                string item = parts[0];

                if (!int.TryParse(parts[1], out var amount) || amount <= 0)
                {
                    text = "There was an error parsing your shop request.";
                    break;
                }

                if (!ItemBuyChart.TryGetValue(item, out var price))
                {
                    text = "There was an error parsing your shop request.";
                    break;
                }

                int totalCost;
                try
                {
                    totalCost = checked(price * amount);
                }
                catch (OverflowException)
                {
                    text = "There was an error parsing your shop request.";
                    break;
                }

                if (await GetItem(dbUser, "dabloons") < totalCost)
                {
                    text = $"You don't have {totalCost} {GetItemName("dabloons")}";
                    break;
                }

                switch (item)
                {
                    case "fishpole":
                        if (amount != 1)
                        {
                            text = "There was an error parsing your shop request.";
                            break;
                        }
                        if (await GetItem(dbUser, "fishpole") >= 30)
                        {
                            text = "Your fishing rod is still in good shape.";
                            break;
                        }
                        text = await ItemBuy(dbUser, item, 1, totalCost, replaceItem: true, maximumCurrentValue: 30, inventoryAmount: 100);
                        break;
                    case "farmtools":
                        if (amount != 1)
                        {
                            text = "There was an error parsing your shop request.";
                            break;
                        }
                        if (await GetItem(dbUser, "farmtools") >= 30)
                        {
                            text = "Your farm tools are still in good shape.";
                            break;
                        }
                        text = await ItemBuy(dbUser, item, 1, totalCost, replaceItem: true, maximumCurrentValue: 30, inventoryAmount: 100);
                        break;
                    case "plots":
                        if (amount != 1)
                        {
                            text = "There was an error parsing your shop request.";
                            break;
                        }
                        if (await GetItem(dbUser, "plots") >= 3)
                        {
                            text = "For the time being, you may not own more than 3 plots of land.";
                            break;
                        }
                        text = await ItemBuy(dbUser, item, amount, totalCost, maximumCurrentValue: 3);
                        break;
                    default:
                        text = await ItemBuy(dbUser, item, amount, totalCost);
                        break;
                }
                break;
            }

            // A sale is a preset 'operation' with an ID (i.e., sell1, sell2).
            case "sell_e" when parts.Length == 1:
            case "sell" when parts.Length == 1:
            {
                string item = parts[0];

                bool sellEverything = component.Data.CustomId.Contains("_e");

                if (ItemSaleChart.TryGetValue(item, out var values))
                {
                    text = await ItemSell(dbUser, selling: item, amount: values.amount, cost: values.cost, everything: sellEverything);
                }

                break;
            }
        }

        await SendResponseAsync(component, text, ephemeral: true);

        // reset the shop component options
        try
        {
            int dabloons = await GetItem(dbUser, "dabloons");

            await component.ModifyOriginalResponseAsync(message => message.Components = BuildShop(dabloons));
        }
        catch
        {
            // nothing we can do at this point, just don't crash.
        }
    }

    private static async Task<string> ItemBuy(
        User dbUser,
        string boughtItem,
        int amount,
        int cost,
        bool replaceItem = false,
        int? maximumCurrentValue = null,
        int? inventoryAmount = null)
    {
        bool purchased = await FarmRepository.TryPurchaseInventoryItem(
            dbUser,
            boughtItem,
            inventoryAmount ?? amount,
            cost,
            replaceItem,
            maximumCurrentValue);

        if (!purchased)
            return "The purchase could not be completed because your inventory changed. Please try again.";

        return $"Bought {GetItemName(boughtItem)} × {amount} for {cost} dabloons.";
    }

    private static async Task<string> ItemSell(User dbUser, string selling, int amount, int cost, bool everything)
    {
        int availableAmount = await GetItem(dbUser, selling);
        if (availableAmount < amount) return $"You don't have enough {GetItemName(selling)} to sell.";

        if (everything)
        {
            int timesToSell = availableAmount / amount;

            int totalSold = amount * timesToSell;
            int totalEarned = cost * timesToSell;

            // shouldn't happen, but...
            while (totalSold > availableAmount)
            {
                totalSold -= amount;
            }

            bool sold = await FarmRepository.TrySellInventoryItem(dbUser, selling, totalSold, totalEarned);
            if (!sold)
                return "The sale could not be completed because your inventory changed. Please try again.";

            return $"Sold {GetItemName(selling)} × {totalSold} for {totalEarned} dabloons.";
        }

        bool completed = await FarmRepository.TrySellInventoryItem(dbUser, selling, amount, cost);
        if (!completed)
            return "The sale could not be completed because your inventory changed. Please try again.";

        return $"Sold {GetItemName(selling)} × {amount} for {cost} dabloons.";

    }

    private static async Task<string> ListItems(User user, List<string> items)
    {
        string list = "";

        foreach (var item in items)
        {
            int amount = await GetItem(user, item);

            if (item is "fishpole" or "farmtools")
            {
                string status = amount <= 0 ? "broken" : $"{amount}%";
                list += $"{GetItemName(item)} - {status}\n";
            }
            else if (amount != 0)
            {
                list += $"{GetItemName(item)} × {amount}\n";
            }
        }

        return list;
    }

    public static async Task CatchFishFunc(SocketInteraction interaction, IUser user)
    {
        var dbUser = await UserEngine.GetDbUser(user);

        var poleStatus = await GetItem(dbUser, "fishpole");

        if (poleStatus <= 0)
        {
            await SendError(interaction, "Your fishing rod broke. Buy a replacement at the shop.", showShop: true);
            return;
        }

        if (!dbUser.CanFish())
        {
            await SendError(interaction, $"You can fish again <t:{dbUser.GetFishTime()}:R>.");
            return;
        }

        int caught = Global.Randomize(100);
        string fishingCatch;

        int expIncrease;

        switch (caught)
        {
            case <= 40:
                fishingCatch = "fish";
                expIncrease = 10;
                break;
            case <= 60:
                fishingCatch = "uncommonfish";
                expIncrease = 15;
                break;
            case <= 70:
                fishingCatch = "rarefish";
                expIncrease = 18;
                break;
            case < 90:
                fishingCatch = "shrimp";
                expIncrease = 12;
                break;
            default:
                fishingCatch = "garbage";
                expIncrease = 8;
                break;
        }

        int damage = 3 + Global.Randomize(4);
        poleStatus -= damage;

        if (!await FarmRepository.ApplyFishingResults(dbUser, fishingCatch, damage))
        {
            await SendError(interaction, "Couldn’t save your catch. Please try again.");
            return;
        }

        dbUser.StartFishingCooldown();

        int foundPet = await PetEngine.RollForPet(dbUser);

        if (foundPet > 0)
            expIncrease = (expIncrease * 5) / 2;

        var container = Global.MakeRosettesContainer(Global.BlueAccent);
        container.WithTextDisplay($"You caught **{GetItemName(fishingCatch)}**!");
        if (foundPet > 0) container.WithTextDisplay($"New pet - {PetEngine.PetNames(foundPet)}");
        if (poleStatus <= 0) container.WithTextDisplay("Your rod broke. Pick up a new one at the shop.");

        string xp = dbUser.AddExp(expIncrease);
        Global.AddAuthorFooter(container, dbUser, poleStatus > 0 ? $"Rod durability {poleStatus}% - {xp}" : xp);

        ActionRowBuilder actions = new();
        if (poleStatus <= 0) actions.WithButton("Shop", "shop", ButtonStyle.Primary, emote: new Emoji("🛒"));
        actions.WithButton("Inventory", "inventory", ButtonStyle.Secondary, emote: new Emoji("🎒"));
        if (foundPet > 0) actions.WithButton("Pets", "pets", ButtonStyle.Secondary, emote: new Emoji("🐾"));
        else actions.WithButton("Farm", "farm", ButtonStyle.Secondary, emote: new Emoji("🏡"));
        container.WithActionRow(actions);

        ComponentBuilderV2 comps = new();
        comps.WithContainer(container);

        await SendResponseAsync(interaction, components: comps.Build(), flags: MessageFlags.ComponentsV2);
    }

    public static async Task ShowInventoryFunc(SocketInteraction interaction, IUser user)
    {
        if (!interaction.HasResponded)
            await interaction.DeferAsync();

        User dbUser = await UserEngine.GetDbUser(user);

        int dabloons = await GetItem(dbUser, "dabloons");
        int seeds = await GetItem(dbUser, "seedbag");

        ContainerBuilder container = Global.MakeRosettesContainer();
        container.WithTextDisplay("### Inventory");
        container.WithTextDisplay($"{dabloons} dabloons - {seeds} {(seeds == 1 ? "seed" : "seeds")} - {dbUser.Exp} XP");
        string tools = await ListItems(dbUser, ["fishpole", "farmtools"]);
        container.WithTextDisplay(tools.TrimEnd());
        string items = await ListItems(dbUser, ["tomato", "carrot", "potato", "fish", "uncommonfish", "rarefish", "shrimp", "garbage"]);
        if (items.Length > 0) container.WithTextDisplay(items.TrimEnd());

        container.WithActionRow(new ActionRowBuilder()
            .WithButton("Shop", "shop", ButtonStyle.Secondary, emote: new Emoji("🛒"))
            .WithButton("Farm", "farm", ButtonStyle.Secondary, emote: new Emoji("🏡"))
            .WithButton("Pets", "pets", ButtonStyle.Secondary, emote: new Emoji("🐾")));
        Global.AddAuthorFooter(container, dbUser);

        ComponentBuilderV2 comps = new();
        comps.WithContainer(container);

        await interaction.FollowupAsync(components: comps.Build(), flags: MessageFlags.ComponentsV2);
    }

    public static async Task ShowShopFunc(SocketInteraction interaction, SocketUser user)
    {
        var dbUser = await UserEngine.GetDbUser(user);
        if (!dbUser.IsValid()) return;

        int dabloons = await GetItem(dbUser, "dabloons");

        await SendResponseAsync(interaction, components: BuildShop(dabloons), flags: MessageFlags.Ephemeral | MessageFlags.ComponentsV2);
    }

    private static MessageComponent BuildShop(int dabloons)
    {
        var container = Global.MakeRosettesContainer(Global.GoldAccent);
        container.WithTextDisplay($"### Shop - {dabloons} dabloons");

        SelectMenuBuilder buyMenu = new()
        {
            Placeholder = "Buy an item",
            CustomId = "buy",
            MinValues = 1,
            MaxValues = 1
        };
        foreach (int count in new[] { 1, 5, 10 })
            buyMenu.AddOption($"Seed bag × {count}", $"seedbag:{count}", $"{ItemBuyChart["seedbag"] * count} dabloons");
        foreach (string item in new[] { "fishpole", "farmtools", "plots" })
            buyMenu.AddOption(GetItemName(item), $"{item}:1", $"{ItemBuyChart[item]} dabloons");

        SelectMenuBuilder sellMenu = new() { Placeholder = "Sell a batch", CustomId = "sell" };
        SelectMenuBuilder sellAllMenu = new() { Placeholder = "Sell all of one item", CustomId = "sell_e" };
        foreach (var (item, price) in ItemSaleChart)
        {
            sellMenu.AddOption($"{GetItemName(item)} × {price.amount}", item, $"{price.cost} dabloons");
            sellAllMenu.AddOption(GetItemName(item), item, $"{price.cost} dabloons per {price.amount}");
        }

        container.WithActionRow(new ActionRowBuilder().WithSelectMenu(buyMenu));
        container.WithActionRow(new ActionRowBuilder().WithSelectMenu(sellMenu));
        container.WithActionRow(new ActionRowBuilder().WithSelectMenu(sellAllMenu));
        container.WithActionRow(new ActionRowBuilder()
            .WithButton("Inventory", "inventory", ButtonStyle.Secondary, emote: new Emoji("🎒"))
            .WithButton("Farm", "farm", ButtonStyle.Secondary, emote: new Emoji("🏡")));
        return new ComponentBuilderV2().WithContainer(container).Build();
    }

    public static async Task<List<int>> GetDegradedPlots(User dbUser)
    {
        int mask = await GetItem(dbUser, "plots_degraded");
        if (mask <= 0) return [];

        List<int> plots = [];
        for (int i = 0; i < 3; i++)
        {
            if ((mask & (1 << i)) != 0)
                plots.Add(i + 1);
        }
        return plots;
    }

    public static async Task<bool> IsPlotDegraded(User dbUser, int plotId)
    {
        int mask = await GetItem(dbUser, "plots_degraded");
        return (mask & (1 << (plotId - 1))) != 0;
    }

    public static async Task DegradePlot(User dbUser, int plotId)
    {
        int mask = await GetItem(dbUser, "plots_degraded");
        int newMask = mask | (1 << (plotId - 1));
        if (newMask == mask) return;
        await FarmRepository.SetInventoryItem(dbUser, "plots_degraded", newMask);
    }

    public static Task<bool> RestoreAllPlots(User dbUser) =>
        FarmRepository.TryRestorePlots(dbUser, RestoreCost);

}
