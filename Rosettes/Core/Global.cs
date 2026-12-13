using Discord;
using Discord.Interactions;
using Discord.WebSocket;
using JikanDotNet;
using PokeApiNet;
using Rosettes.Managers;
using Rosettes.Modules.Engine;

namespace Rosettes.Core;

public static class Global
{
    public static readonly RosettesMain RosettesMain = new();
    public static readonly HttpClient HttpClient = new();
    public static readonly PokeApiClient PokeClient = new();
    public static readonly Jikan Jikan = new();
    private static readonly Random Randomizer = new();

    public static int Randomize(int num)
    {
        return Randomizer.Next(num);
    }

    public static int Randomize(int minNum, int maxNum)
    {
        return Randomizer.Next(minNum, maxNum);
    }

    // percentage chances of returning true, otherwise false.
    public static bool Chance(int percentage)
    {
        return percentage > Randomizer.Next(100);
    }

    public static void FireAndForget(Task task)
    {
        _ = task.ContinueWith(
            t =>
            {
                GenerateErrorMessage("FireAndForget", t.Exception?.ToString() ?? "FireAndForget failed but no exception could be captured.");
            },
            TaskContinuationOptions.OnlyOnFaulted);
    }

    public static readonly Color Accent = new(147, 123, 222); // Violet
    public static readonly Color GreenAccent = new(78, 172, 116); // Leaf green
    public static readonly Color BlueAccent = new(77, 159, 218); // Ocean blue
    public static readonly Color RoseAccent = new(219, 126, 166); // Rose pink
    public static readonly Color GoldAccent = new(222, 167, 65); // Warm gold
    public static readonly Color ErrorColor = new(211, 83, 83); // Coral red

    public static async Task<EmbedBuilder> MakeRosettesEmbed(User? dbUser = null, Color? accentColor = null)
    {
        EmbedBuilder embed = new() { Color = accentColor ?? Accent };
        if (dbUser is not null)
        {
            var author = await dbUser.GetDiscordReference();
            embed.WithAuthor(author?.GlobalName ?? author?.Username ?? dbUser.NameCache, author?.GetDisplayAvatarUrl());
        }
        return embed;
    }

    public static ContainerBuilder MakeRosettesContainer(Color? accentColor = null)
    {
        ContainerBuilder container = new();
        container.WithAccentColor(accentColor ?? Accent);
        return container;
    }

    public static void AddFooter(ContainerBuilder container, string text)
    {
        container.WithTextDisplay($"-# {text}");
    }

    public static void AddAuthorFooter(ContainerBuilder container, User user, string? details = null)
    {
        details ??= $"Level {user.GetLevel()}";
        AddFooter(container, $"{Format.Sanitize(user.NameCache)} - {details}");
    }

    public static void GenerateErrorMessage(string source, string error)
    {
        // generate the error string
        string errorText = $"There was an error at \"{source}\".\n```{error}```\n";

        if (errorText.Length > 1999)
        {
            errorText = $"{errorText[..1900]} ```(truncated)";
        }

        GenerateNotification(errorText);
    }

    public static void GenerateNotification(string message)
    {
        var client = ServiceManager.GetService<DiscordSocketClient>();
        if (client.GetChannel(984608927775854594) is not ITextChannel impawtantChannel) return;
        
        Console.WriteLine(message);
        impawtantChannel.SendMessageAsync(message);
    }

    public static int CurrentUnix()
    {
        return (int)DateTime.UtcNow.Subtract(new DateTime(1970, 1, 1)).TotalSeconds;
    }

    public static string? GrabUriFromText(string text)
    {
        // try to grab the first URL from the received text.
        // Start by finding the first instance of http and end as soon as we find a space or a control character.
        var begin = text.IndexOf("https:/", StringComparison.Ordinal);
        if (begin == -1)
        {
            begin = text.IndexOf("http:/", StringComparison.Ordinal);
            if (begin == -1) return null;
        }

        var end = text
            .Skip(begin)
            .TakeWhile(x => !(char.IsWhiteSpace(x) || char.IsControl(x)))
            .Count() + begin;

        string url = text[begin..end];
        //remove anti-embed artifact
        url = url.Replace(">", string.Empty);
        return url;
    }
    
    public static bool CheckIsEmoteOrEmoji(string anEmoji)
    {
        try
        {
            Emote.Parse(anEmoji);
            return true;
        }
        catch
        {
            try
            {
                Emoji.Parse(anEmoji);
                return true;
            }
            catch
            {
                return false;
            }
        }
    }

    public static ulong GetSelfId()
    {
    #if DEBUG
        return 815231883944263681;
    #else
        return 970176524110147605;
    #endif
    }

    private static SocketGuildUser GetSelfGuildUser(SocketGuild guild)
    {
        return guild.GetUser(GetSelfId());
    }

    public static bool CanSendMessage(SocketInteractionContext context)
    {
        if (context.Channel is null) return false;
        
        var selfUser = GetSelfGuildUser(context.Guild);
        var access = selfUser.GetPermissions(context.Channel as IGuildChannel);

        return access.SendMessages;
    }
}

public class MessageDeleter
{
    private readonly System.Timers.Timer _timer = new();
    private readonly IMessage _message;

    public MessageDeleter(IMessage message, int seconds)
    {
        _timer.Elapsed += DeleteMessage;
        _timer.Interval = seconds * 1000;
        _message = message;
        _timer.Enabled = true;
    }

    private void DeleteMessage(object? source, System.Timers.ElapsedEventArgs e)
    {
        try
        {
            _message.DeleteAsync();
        }
        catch
        {
            // nothing to do if lacking perms at this point, just don't crash.
        }
        _timer.Stop();
        _timer.Dispose();
    }
}
