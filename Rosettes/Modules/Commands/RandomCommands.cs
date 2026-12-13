using Discord;
using Discord.Interactions;
using Discord.WebSocket;
using Rosettes.Core;
using Rosettes.Modules.Engine;

namespace Rosettes.Modules.Commands;

[CommandContextType(
    InteractionContextType.BotDm, 
    InteractionContextType.PrivateChannel, 
    InteractionContextType.Guild
)]
[IntegrationType(ApplicationIntegrationType.GuildInstall, ApplicationIntegrationType.UserInstall)]
public class RandomCommands : InteractionModuleBase<SocketInteractionContext>
{
    [SlashCommand("roll", "Roll dice. Use a number, or standard dice notation (i.e. 1d6)")]
    public async Task RollDice(string options)
    {
        var dbUser = await UserEngine.GetDbUser(Context.User);

        int diceCount;
        int diceFaces;

        try
        {
            string[] parts = options.Split('d');

            if (parts.Length > 1)
            {
                diceFaces = int.Parse(parts[1]);
                diceCount = int.Parse(parts[0]);
            }
            else
            {
                diceFaces = int.Parse(parts[0]);
                diceCount = 1;
            }
        }
        catch
        {
            await RespondAsync("Please enter a valid value.", ephemeral: true);
            return;
        }
        

        if (diceFaces < 2 || diceCount < 1)
        {
            await RespondAsync("Dice must have at least 1 face, and you must roll at least one die.", ephemeral: true);
            return;
        }

        if (diceFaces > 10000000 || diceCount > 50)
        {
            await RespondAsync("Dice may not have more than 10 million faces, and you may roll no more than 50 dice at once.", ephemeral: true);
            return;
        }

        EmbedBuilder embed = await Global.MakeRosettesEmbed(dbUser, Global.GoldAccent);

        if (diceCount == 1)
        {
            embed.WithDescription($"1d{diceFaces} - **{Global.Randomize(diceFaces) + 1}**");
        }
        else
        {
            List<int> results = [];

            for (int i = 0; i < diceCount; i++) results.Add(Global.Randomize(diceFaces) + 1);

            int total = results.Sum();
            embed.Title = $"{diceCount}d{diceFaces} - {total} total";
            embed.Description = string.Join(", ", results);
            embed.WithFooter($"Average {total / diceCount}");
        }

        await RespondAsync(embed: embed.Build());
    }

    [SlashCommand("coin", "Throw a coin! You may provide two custom faces.")]
    public async Task CoinCommand([Summary("face-1", "By default, Tails")] string face1 = "Tails", [Summary("face-2", "By default, Heads")] string face2 = "Face")
    {
        string[] coinSides = [face1, face2];

        var dbUser = await UserEngine.GetDbUser(Context.User);
        EmbedBuilder embed = await Global.MakeRosettesEmbed(dbUser, Global.GoldAccent);
        embed.Description = $"Coin toss - **{coinSides[Global.Randomize(0, 2)]}**";
        string sides = $"{face1} or {face2}";
        if (sides.Length <= EmbedFooterBuilder.MaxFooterTextLength) embed.WithFooter(sides);

        await RespondAsync(embed: embed.Build());
    }
}