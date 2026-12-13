using Discord;
using Discord.Interactions;
using Rosettes.Core;
using System.Net.NetworkInformation;

namespace Rosettes.Modules.Commands.Utility;

[Group("status", "Status checking commands")]
public class StatusCommands : InteractionModuleBase<SocketInteractionContext>
{
    [SlashCommand("website", "Check if a given website is online and responding to http requests.")]
    public async Task CheckUri(string url)
    {
        if (!url.Contains("http"))
        {
            url = $"https://{url}";
        }
        var request = new HttpRequestMessage
        {
            Method = HttpMethod.Head,
            RequestUri = new Uri(url)
        };

        EmbedBuilder embed = await Global.MakeRosettesEmbed(accentColor: Global.GreenAccent);
        embed.Description = $"Checking `{url}`";
        await RespondAsync(embed: embed.Build());

        // try to get a response off the url
        try
        {
            using var response = await Global.HttpClient.SendAsync(request);
            if ((int)response.StatusCode >= 400) embed.Color = Global.ErrorColor;
            embed.Description = $"{url} - HTTP {(int)response.StatusCode} ({response.StatusCode})";
        }
        catch
        {
            embed.Color = Global.ErrorColor;
            embed.Description = $"Couldn’t reach {url}.";
        }

        // report the error by updating the original response. if we don't have access to modify, send it as a follow-up.
        try
        {
            await ModifyOriginalResponseAsync(x => x.Embed = embed.Build());
        }
        catch
        {
            await FollowupAsync("Sending as follow-up, because I don't have message access in this channel.", embed: embed.Build());
        }
    }

    [SlashCommand("ping", "Check if a given hostname or IP address is online.")]
    public async Task CheckPing([Summary("address", "Hostname or IP address to ping.")] string address)
    {
        Ping ping = new();

        EmbedBuilder embed = await Global.MakeRosettesEmbed(accentColor: Global.GreenAccent);

        try
        {
            var reply = ping.Send(address, 2500);
            if (reply.Status != IPStatus.Success) embed.Color = Global.ErrorColor;
            embed.Description = reply.Status == IPStatus.Success
                ? $"{address} - {reply.RoundtripTime} ms round trip"
                : $"{address} - {reply.Status}";
        }
        catch
        {
            embed.Color = Global.ErrorColor;
            embed.Description = $"No ping response from {address}.";
        }

        await RespondAsync(embed: embed.Build());
    }
}