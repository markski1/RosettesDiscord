using Discord;
using Discord.Interactions;
using Rosettes.Core;
using Rosettes.Modules.Engine;
using Rosettes.Modules.Minigame.Farming;

namespace Rosettes.Modules.Commands.Minigame;

[Group("farm", "Farming system commands")]
public class FarmCommands : InteractionModuleBase<SocketInteractionContext>
{
    private async Task<bool> CanRunFarmCommand()
    {
        string? error = await FarmEngine.GetFarmCommandError(Context);
        if (error is null) return true;

        await RespondAsync(error, ephemeral: true);
        return false;
    }

    [SlashCommand("view", "View your farm")]
    public async Task ViewFarm()
    {
        if (!await CanRunFarmCommand()) return;

        await Farm.ShowFarm(Context.Interaction, Context.User);
    }

    [SlashCommand("fish", "Try to catch a fish")]
    public async Task CatchFish()
    {
        if (!await CanRunFarmCommand()) return;

        await FarmEngine.RunUserActionAsync(
            Context.Interaction,
            () => FarmEngine.CatchFishFunc(Context.Interaction, Context.User));
    }

    [SlashCommand("inventory", "Check your inventory")]
    public async Task FarmInventory()
    {
        if (!await CanRunFarmCommand()) return;

        await FarmEngine.ShowInventoryFunc(Context.Interaction, Context.User);
    }

    [SlashCommand("shop", "See items available in the shop, or provide an option to buy.")]
    public async Task FarmShop()
    {
        if (!await CanRunFarmCommand()) return;

        await FarmEngine.ShowShopFunc(Context.Interaction, Context.User);
    }

    [SlashCommand("top", "Leaderboard by experience.")]
    public async Task FoodLeaderboard()
    {
        if (!await CanRunFarmCommand()) return;

        var users = await UserEngine.GetAllUsersFromGuild(Context.Guild);

        if (users.Count == 0)
        {
            await RespondAsync("There was an error listing the top users in this guild, sorry.");
            return;
        }

        var topUsers = users.OrderByDescending(x => x.Exp).Take(10);

        List<string> rows = [];
        foreach (var user in topUsers)
        {
            if (user.Exp <= 0) continue;
            rows.Add($"{rows.Count + 1}. {Format.Sanitize(await user.GetName())} - Level {user.GetLevel()} - {user.Exp} XP");
        }

        var embed = await Global.MakeRosettesEmbed(accentColor: Global.GreenAccent);
        embed.Title = "Farm leaderboard";
        embed.Description = rows.Count > 0 ? string.Join("\n", rows) : "No one has earned XP yet.";
        await RespondAsync(embed: embed.Build());
    }
}
