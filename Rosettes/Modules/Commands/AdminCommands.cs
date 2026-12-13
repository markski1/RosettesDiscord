using Discord;
using Discord.Interactions;
using Discord.WebSocket;
using Rosettes.Core;
using Rosettes.Modules.Engine;
using Rosettes.Modules.Engine.Guild;
using Poll = Rosettes.Modules.Engine.Poll;

namespace Rosettes.Modules.Commands;

public class AdminCommands : InteractionModuleBase<SocketInteractionContext>
{
    [SlashCommand("makepoll", "Provides an UI to create your own custom poll.")]
    public async Task MakePoll()
    {
        if (Context.Guild is null)
        {
            await RespondAsync("You may only create polls within a guild.");
            return;
        }

        ModalBuilder modal = new()
        {
            Title = "Poll maker",
            CustomId = "pollMaker"
        };

        modal.AddTextInput("Question", "question", TextInputStyle.Paragraph, placeholder: "Ask a question...", minLength: 5, maxLength: 250);

        modal.AddTextInput("Option 1", "option1", required: true, minLength: 1, maxLength: 100);
        modal.AddTextInput("Option 2", "option2", required: true, minLength: 1, maxLength: 100);
        modal.AddTextInput("Option 3", "option3", required: false, minLength: 1, maxLength: 100);
        modal.AddTextInput("Option 4", "option4", required: false, minLength: 1, maxLength: 100);

        await RespondWithModalAsync(modal.Build());
    }

    public static async Task FollowUpPoll(string question, string option1, string option2, string option3, string option4, IModalInteraction component)
    {
        // prevent option 4 with no option 3
        if (option3 == string.Empty && option4 != string.Empty)
        {
            option3 = option4;
            option4 = string.Empty;
        }

        EmbedBuilder embed = await Global.MakeRosettesEmbed();
        embed.Title = question;
        embed.Footer = new EmbedFooterBuilder { Text = "Choose one option, it cannot be changed.\nVoting is anonymous." };

        if (string.IsNullOrEmpty(option3)) option3 = "NOT_PROVIDED";
        if (string.IsNullOrEmpty(option4)) option4 = "NOT_PROVIDED";
        var poll = new Poll(question, option1, option2, option3, option4, 0, 0, 0, 0);
        var buttons = poll.BuildButtons();

        await component.RespondAsync(embed: embed.Build());
        var message = await component.GetOriginalResponseAsync();
        if (!await PollEngine.AddPoll(message.Id, poll))
        {
            await component.DeleteOriginalResponseAsync();
            await component.FollowupAsync("Sorry, there was an error creating this poll.", ephemeral: true);
            return;
        }

        try
        {
            await component.ModifyOriginalResponseAsync(msg => msg.Components = buttons);
        }
        catch (Exception ex)
        {
            Global.GenerateErrorMessage("poll-publish", $"Could not enable poll {message.Id}: {ex.Message}");
            // A timed-out edit may already have reached Discord.
            if ((await component.GetOriginalResponseAsync()).Components.Count > 0) return;
            await component.DeleteOriginalResponseAsync();
            await PollEngine.RemoveUnpublishedPoll(message.Id);
            await component.FollowupAsync("Sorry, there was an error publishing this poll.", ephemeral: true);
        }
    }

    [SlashCommand("setautorole", "Sets the desired autoroles where used. Must first be created in the web panel.")]
    public async Task SetAutoRoles(uint code)
    {
        if (Context.Guild is null)
        {
            await RespondAsync("This command must run in a guild.");
            return;
        }

        if (Context.User != Context.Guild.Owner)
        {
            await RespondAsync("This command may only be used by the server owner.", ephemeral: true);
            return;
        }

        await AutoRolesEngine.SyncWithDatabase();

        var roles = AutoRolesEngine.GetRolesByCode(code, Context.Guild.Id);

        if (roles is null || !roles.Any())
        {
            await RespondAsync("Error. Please make sure you're using the right code in the right guild.", ephemeral: true);
            return;
        }

        List<Emoji> emojis = [];

        string text = "";

        var dbGuild = await GuildEngine.GetDbGuild(Context.Guild);
        var restGuild = await dbGuild.GetDiscordRestReference();
        var socketGuild = dbGuild.GetDiscordSocketReference();

        EmbedBuilder embed = new()
        {
            Color = Color.DarkPurple,
            Title = AutoRolesEngine.GetNameFromCode(code),
            Description = " "
        };

        foreach (var role in roles)
        {
            emojis.Add(new Emoji(role.Emote));
            string roleName = "";
            if (socketGuild?.GetRole(role.RoleId) != null)
            {
                roleName = socketGuild.GetRole(role.RoleId).Mention;
            }
            else if (restGuild?.GetRole(role.RoleId) != null)
            {
                roleName = restGuild.GetRole(role.RoleId).Mention;
            }
            text += $"{role.Emote} - {roleName}\n\n";
        }

        embed.AddField("Available roles: ", text);

        var mid = await ReplyAsync(embed: embed.Build());

        await mid.AddReactionsAsync(emojis);

        await GuildEngine.UpdateGuild(dbGuild);

        if (!await AutoRolesEngine.UpdateGroupMessageId(code, mid.Id))
        {
            await mid.DeleteAsync();
            await RespondAsync("That autorole group no longer exists.", ephemeral: true);
            return;
        }

        await RespondAsync("Autoroles message created. If you get permissions errors, remember the following:\n\n1. Make sure you did not remove the 'Manage roles' permission when you invited Rosettes into your server.\n2. Make sure the role \"Rosettes\" is higher in the list of roles than the ones which can be chosen.", ephemeral: true);
    }

    [SlashCommand("setlogchan", "Sets the channel where user join/left is sent. Use 'disable: true' to disable.")]
    public async Task SetLogChan(bool disable = false)
    {
        if (Context.Guild.OwnerId != Context.User.Id)
        {
            await RespondAsync("This command may only be used by the server owner or a Rosettes developer.", ephemeral: true);
            return;
        }

        var dbGuild = await GuildEngine.GetDbGuild(Context.Guild);
        bool enable = !disable;
        ulong logChannel = enable ? Context.Channel.Id : 0;

        if (!await dbGuild.UpdateSettings(current => current with { LogChannel = logChannel }))
        {
            await RespondAsync("Sorry, that setting could not be saved.", ephemeral: true);
            return;
        }

        string response = enable
            ? "Got it, Rosettes will now report joins and leaves in this channel."
            : "Got it, Rosettes will no longer report joins and leaves.";
        await RespondAsync(response);
    }

    [SlashCommand("setfarmchan", "Sets or unset the channel where Farm/Fishing commands may be used. Use 'disable' to disable.")]
    public async Task SetFarmChan()
    {
        if (Context.Guild.OwnerId != Context.User.Id)
        {
            await RespondAsync("This command may only be used by the server owner or a Rosettes developer.", ephemeral: true);
            return;
        }

        var dbGuild = await GuildEngine.GetDbGuild(Context.Guild);
        bool restrictToCurrentChannel = dbGuild.FarmChannel != Context.Channel.Id;
        ulong farmChannel = restrictToCurrentChannel ? Context.Channel.Id : 0;

        if (!await dbGuild.UpdateSettings(current => current with { FarmChannel = farmChannel }))
        {
            await RespondAsync("Sorry, that setting could not be saved.", ephemeral: true);
            return;
        }

        string response = restrictToCurrentChannel
            ? "Got it, Rosettes will now only allow Farm/Fishing commands in this channel."
            : "Got it, Rosettes will now allow Farm/Fishing commands anywhere in the guild (unless globally disabled).";
        await RespondAsync(response);
    }

    [SlashCommand("settings", "Change guild settings")]
    public async Task ShowSettings()
    {
        if (Context.Guild.OwnerId != Context.User.Id)
        {
            await RespondAsync("This command may only be used by the server owner or a Rosettes developer.", ephemeral: true);
            return;
        }

        if (!Global.CanSendMessage(Context))
        {
            await RespondAsync("I don't have access to this channel. Please let an admin know, or try using me in other channel..", ephemeral: true);
            return;
        }

        var dbGuild = await GuildEngine.GetDbGuild(Context.Guild);

        var component = AdminHelper.GetGuildSettingsButtons(dbGuild);

        EmbedBuilder embed = await Global.MakeRosettesEmbed();

        embed.Title = $"{dbGuild.NameCache} | Settings";

        embed.Footer = new EmbedFooterBuilder { Text = "You may also use the web panel for more comprehensive settings,\nsuch as setting up AutoRoles.\nhttps://rosettes.markski.ar/" };

        await RespondAsync(embed: embed.Build(), components: component);

        dbGuild.CacheSettingsMsg = await GetOriginalResponseAsync();
    }
}

public static class AdminHelper
{
    public static MessageComponent GetGuildSettingsButtons(Guild dbGuild)
    {
        ActionRowBuilder firstRow = new();
        string enabledText = dbGuild.MessageAnalysis() ? "Enabled" : "Disabled";
        firstRow.WithButton($"Message parsing: {enabledText}", "toggle_msg");

        ActionRowBuilder secondRow = new();
        enabledText = dbGuild.AllowsFarm() ? "Enabled" : "Disabled";
        secondRow.WithButton($"Farm minigame: {enabledText}", "toggle_farm");

        enabledText = dbGuild.MonitorsVc() ? "Enabled" : "Disabled";
        secondRow.WithButton($"Announce VC joins/quit: {enabledText}", "toggle_monitorvc");

        ActionRowBuilder fourthRow = new();
        fourthRow.WithButton("/setfarmchan - Sets channel for farm minigame", "null_1", style: ButtonStyle.Secondary, disabled: true);
        fourthRow.WithButton("/setlogchan - Sets channel to report users joining and leaving the guild", "null_2", style: ButtonStyle.Secondary, disabled: true);

        ComponentBuilder comps = new();

        comps
            .AddRow(firstRow)
            .AddRow(secondRow)
            // .AddRow(thirdRow)
            .AddRow(fourthRow);


        return comps.Build();
    }

    public static async Task ChangeSettings(SocketMessageComponent component)
    {
        if (component.GuildId is { } guildId)
        {
            var dbGuild = GuildEngine.GetDbGuildById(guildId);
            if (dbGuild.OwnerId != component.User.Id)
            {
                await component.RespondAsync("This command may only be used by the server owner or a Rosettes developer.", ephemeral: true);
                return;
            }

            string action = component.Data.CustomId;
            bool saved;

            switch (action)
            {
                case "toggle_msg":
                    saved = await dbGuild.ToggleSetting(0);
                    break;
                case "toggle_farm":
                    saved = await dbGuild.ToggleSetting(4);
                    break;
                case "toggle_monitorvc":
                    saved = await dbGuild.ToggleSetting(5);
                    break;
                default:
                    return;
            }

            if (!saved)
            {
                await component.RespondAsync("Sorry, that setting could not be saved.", ephemeral: true);
                return;
            }

            var buttonComponent = GetGuildSettingsButtons(dbGuild);

            try
            {
                if (dbGuild.CacheSettingsMsg is not null)
                {
                    await component.DeferAsync(ephemeral: true);
                    await dbGuild.CacheSettingsMsg.ModifyAsync(x => x.Components = buttonComponent);
                }
                else
                {
                    await component.RespondAsync(components: buttonComponent);
                    dbGuild.CacheSettingsMsg = await component.GetOriginalResponseAsync();
                }
            }
            catch
            {
                await component.RespondAsync("There was an error, I might not have access to the channel.", ephemeral: true);
            }
        }
    }
}
