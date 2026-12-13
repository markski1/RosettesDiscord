using Discord;
using Discord.WebSocket;
using Rosettes.Core;
using Rosettes.Database;

namespace Rosettes.Modules.Engine;


/*
 * TODO:
 *
 * - Rate limit auth requests.
 * - Keep a log of requests made from the moment they are made.
 * - Keep that log updated with the user's action.
 * - Consider thiner grained auths and actions to be specified by API users.
 */

public static class AuthEngine
{
    public static async Task<bool> RequestApplicationAuth(ApplicationAuth application, User user)
    {
        EmbedBuilder embed = await Global.MakeRosettesEmbed(accentColor: Global.GoldAccent);
        embed.Title = "Authorization request";
        embed.Description = "Only authorize this request if you recognize the application and started the request.";

        embed.AddField("Application", application.Name);

        ComponentBuilder comps = new ComponentBuilder();
        
        comps.WithButton("Accept", $"auth_accept:{application.Id}", ButtonStyle.Primary, emote: new Emoji("✔️"));
        comps.WithButton("Deny", $"auth_deny:{application.Id}", ButtonStyle.Secondary, emote: new Emoji("✖️"));

        var userRef = await UserEngine.GetUserReferenceById(user.Id);
        if (userRef is null) return false;

        try
        {
            await userRef.SendMessageAsync(embed: embed.Build(), components: comps.Build());
            return true;
        }
        catch
        {
            // Most likely due to missing perms. User does not allow DMs or is no longer in a server w/ us.
            return false;
        }
    }

    public static async Task<bool> SendApplicationNotification(string applicationName, string message, User user)
    {
        EmbedBuilder embed = await Global.MakeRosettesEmbed();
        embed.Title = $"Message from {applicationName}";
        embed.Description = message;

        var userRef = await UserEngine.GetUserReferenceById(user.Id);
        if (userRef is null) return false;
        
        try
        {
            await userRef.SendMessageAsync(embed: embed.Build());
            return true;
        }
        catch
        {
            // Most likely due to missing perms. User does not allow DMs or is no longer in a server w/ us.
            return false;
        }
    }

    public static async Task HandleAuthInteraction(SocketMessageComponent component)
    {
        User dbUser = await UserEngine.GetDbUser(component.User);
        EmbedBuilder embed = await Global.MakeRosettesEmbed(dbUser);

        string action;
        int appId;

        try
        {
            action = component.Data.CustomId.Split(":")[0];
            appId = int.Parse(component.Data.CustomId.Split(":")[1]);
        }
        catch (Exception e)
        {
            await component.RespondAsync("Sorry, there was an error authorizing this. It has been reported.", ephemeral: true);
            Global.GenerateErrorMessage("auth-interaction", $"Error handling auth interaction: {e.Message}");
            return;
        }

        if (action == "auth_accept")
        {
            bool success = await AuthRepository.AuthUser(appId, dbUser.Id);
            
            if (success)
            {
                embed.Color = Global.GreenAccent;
                embed.Title = "Request authorized";
                embed.Description = "You can return to the application.";
            }
            else
            {
                embed.Color = Global.ErrorColor;
                embed.Description = "Couldn’t authorize the request. Please try again later.";
            }
        }
        else // Anything else means denied.
        {
            embed.Description = "Request denied. No further action is needed.";
        }
        
        await component.RespondAsync(embed: embed.Build());
    }
}

public class ApplicationAuth
{
    public int Id { get; init; }
    public string Name { get; init; } = string.Empty;
    public ulong OwnerId { get; init; }
    public DateTime? CreatedAt { get; init; }
    public DateTime? LastUsedAt { get; init; }
}

public class ApplicationRelation
{
    public int ApplicationId { get; init; }
    public ulong UserId { get; init; }
}
