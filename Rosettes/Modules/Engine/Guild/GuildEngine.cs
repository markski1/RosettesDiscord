using Discord;
using Discord.Rest;
using Discord.WebSocket;
using Rosettes.Core;
using Rosettes.Database;
using Rosettes.Managers;

namespace Rosettes.Modules.Engine.Guild;

public static class GuildEngine
{
    private static List<Guild> _guildCache = [];
    private static readonly Lock CacheLock = new();

    public static async Task SyncWithDatabase()
    {
        List<Guild> snapshot;
        lock (CacheLock)
        {
            snapshot = [.._guildCache];
        }

        try
        {
            foreach (Guild guild in snapshot)
            {
                await UpdateGuild(guild);
            }
        }
        catch (Exception e)
        {
            Global.GenerateErrorMessage("gengine", $"Failed to sync guilds. Error: {e.Message}");
        }
    }

    public static async Task<bool> UpdateGuild(Guild guild)
    {
        var client = ServiceManager.GetService<DiscordSocketClient>();

        // Guild may have been abandoned.
        if (client.Guilds.All(x => x.Id != guild.Id))
        {
            return false;
        }

        // Guild may not be in DB if insert failed on join.
        guild.SelfTest();
        if (await GuildRepository.UpdateGuild(guild))
        {
            await guild.ReloadSettings();
        }
        else
        {
            // handle deletion or memory resets
            SocketGuild? foundGuild = client.Guilds.FirstOrDefault(x => x.Id == guild.Id);
            if (foundGuild is null)
            {
                return false;
            }

            return await GuildRepository.InsertGuild(guild);
        }
        return true;
    }

    public static void RemoveGuildFromCache(ulong guildid)
    {
        lock (CacheLock)
        {
            var guildObj = _guildCache.Find(item => item.Id == guildid);
            if (guildObj is not null) _guildCache.Remove(guildObj);
        }
    }

    private static async Task<Guild> LoadGuildFromDatabase(SocketGuild guild)
    {
        Guild getGuild;
        if (await GuildRepository.CheckGuildExists(guild.Id))
        {
            getGuild = await GuildRepository.GetGuildData(guild);
        }
        else
        {
            getGuild = new Guild(guild);
            if (!await GuildRepository.InsertGuild(getGuild))
            {
                throw new InvalidOperationException($"Failed to persist guild {guild.Id}.");
            }

            await getGuild.UpdateRoles();
        }
        if (getGuild.IsValid())
        {
            lock (CacheLock)
            {
                var existing = _guildCache.Find(item => item.Id == guild.Id);
                if (existing is not null) return existing;
                _guildCache.Add(getGuild);
            }
        }
        return getGuild;
    }

    public static async Task LoadAllGuildsFromDatabase()
    {
        IEnumerable<Guild> guildCacheTemp = await GuildRepository.GetAllGuildsAsync();
        var loaded = guildCacheTemp.ToList();
        foreach (Guild guild in loaded)
        {
            await guild.UpdateRoles();
        }
        lock (CacheLock)
        {
            var cachedIds = _guildCache.Select(guild => guild.Id).ToHashSet();
            _guildCache.AddRange(loaded.Where(guild => !cachedIds.Contains(guild.Id)));
        }
    }

    public static async Task<Guild> GetDbGuild(SocketGuild guild)
    {
        Guild? found;
        lock (CacheLock)
        {
            found = _guildCache.FirstOrDefault(item => item.Id == guild.Id);
        }

        if (found is not null) return found;
        return await LoadGuildFromDatabase(guild);
    }

    public static Guild GetDbGuildById(ulong guild)
    {
        lock (CacheLock)
        {
            return _guildCache.FirstOrDefault(item => item.Id == guild) ?? new Guild(null);
        }
    }

    private static async Task<Guild?> FindGuild(ulong guildId)
    {
        lock (CacheLock)
        {
            var cached = _guildCache.Find(item => item.Id == guildId);
            if (cached is not null) return cached;
        }

        var socketGuild = ServiceManager.GetService<DiscordSocketClient>().GetGuild(guildId);
        if (socketGuild is null) return null;
        var guild = await GetDbGuild(socketGuild);
        return guild.IsValid() ? guild : null;
    }

    public static async Task<bool> ReloadRuntimeFields(ulong guildId)
    {
        var guild = await FindGuild(guildId);
        return guild is not null && await guild.ReloadSettings();
    }

    public static async Task<bool> UpdateSettingsFromPanel(
        ulong guildId, bool messageParsing, bool randomCommands, bool dumbCommands, bool farm,
        bool voiceAnnounce, ulong defaultRole, ulong logChannel, ulong farmChannel)
    {
        var guild = await FindGuild(guildId);
        if (guild is null) return false;

        return await guild.UpdateSettings(current =>
        {
            var flags = current.Settings.ToCharArray();
            flags[0] = messageParsing ? '1' : '0';
            flags[2] = randomCommands ? '1' : '0';
            flags[3] = dumbCommands ? '1' : '0';
            flags[4] = farm ? '1' : '0';
            flags[5] = voiceAnnounce ? '1' : '0';
            return new GuildSettings(new string(flags), defaultRole, logChannel, farmChannel);
        });
    }
}

public sealed record GuildSettings(string Settings, ulong DefaultRole, ulong LogChannel, ulong FarmChannel);

public class Guild
{
    public ulong Id;
    public ulong Members;
    public ulong OwnerId;
    private readonly SemaphoreSlim _settingsLock = new(1, 1);
    private volatile GuildSettings _settings;
    public ulong DefaultRole => _settings.DefaultRole;
    public ulong LogChannel => _settings.LogChannel;
    public ulong FarmChannel => _settings.FarmChannel;
    public string NameCache;
    private SocketGuild? _cachedReference;

    // settings contains 10 characters, each representative of the toggle state of a setting.
    //
    // this is a short-sighted and limited approach by design, because rosettes is MEANT TO BE SIMPLE.
    // If we ever need more than 10 settings, we're doing something very wrong.
    //
    // - Char 0: Message Analysis level
    // - Char 1: Deprecated, unused.
    // - Char 2: Random Command toggle
    // - Char 3: Dumb Command toggle
    // - Char 4: Farm Command toggle
    // - Char 5: Monitor voicechat toggle
    //
    public string Settings => _settings.Settings;

    // normal constructor
    public Guild(SocketGuild? guild)
    {
        if (guild is null)
        {
            Id = 0;
            NameCache = "invalid";
            OwnerId = 0;
        }
        else
        {
            Id = guild.Id;
            NameCache = guild.Name;
            OwnerId = guild.OwnerId;
        }
        _cachedReference = guild;
        Members = 0;
        _settings = new GuildSettings("1111111111", 0, 0, 0);
    }

    // database constructor, used on loading all guilds
    public Guild(ulong id, string namecache, ulong members, string settings, ulong ownerid, ulong defaultrole, ulong logchan, ulong rpgchan)
    {
        Id = id;
        Members = members;
        _settings = new GuildSettings(settings, defaultrole, logchan, rpgchan);
        NameCache = namecache;
        OwnerId = ownerid;
        _cachedReference = null;
    }

    public bool IsValid()
    {
        // if guild was created with an id of 0 it indicates a database failure and this object is invalid.
        return Id != 0;
    }

    public async Task<RestGuild> GetDiscordRestReference()
    {
        DiscordSocketClient client = ServiceManager.GetService<DiscordSocketClient>();
        var foundGuild = await client.Rest.GetGuildAsync(Id);
        return foundGuild;
    }

    public SocketGuild? GetDiscordSocketReference()
    {
        if (_cachedReference is not null) return _cachedReference;
        var client = ServiceManager.GetService<DiscordSocketClient>();
        var foundGuild = client.GetGuild(Id);
        _cachedReference = foundGuild;
        return _cachedReference;
    }

    public void SelfTest()
    {
        SocketGuild? reference = GetDiscordSocketReference();
        if (reference is null)
        {
            return;
        }
        OwnerId = reference.OwnerId;
        NameCache = reference.Name;
        Members = (ulong)reference.MemberCount;
    }

    public bool MessageAnalysis()
    {
        char value = Settings[0];
        return value == '1';
    }

    public bool AllowsRandom()
    {
        char value = Settings[2];
        return value == '1';
    }

    public bool AllowsDumb()
    {
        char value = Settings[3];
        return value == '1';
    }

    public bool AllowsFarm()
    {
        char value = Settings[4];
        return value == '1';
    }

    public bool MonitorsVc()
    {
        char value = Settings[5];
        return value == '1';
    }

    public Task<bool> ToggleSetting(int id) => UpdateSettings(current =>
    {
        var flags = current.Settings.ToCharArray();
        flags[id] = flags[id] == '0' ? '1' : '0';
        return current with { Settings = new string(flags) };
    });

    public async Task<bool> UpdateSettings(Func<GuildSettings, GuildSettings> change)
    {
        await _settingsLock.WaitAsync();
        try
        {
            var next = change(_settings);
            if (!await GuildRepository.SetGuildSettings(Id, next)) return false;
            _settings = next;
            return true;
        }
        finally
        {
            _settingsLock.Release();
        }
    }

    internal async Task<bool> ReloadSettings()
    {
        await _settingsLock.WaitAsync();
        try
        {
            var settings = await GuildRepository.GetGuildRuntimeFields(Id);
            if (settings is null) return false;
            _settings = settings;
            return true;
        }
        finally
        {
            _settingsLock.Release();
        }
    }

    private async Task<IGuildUser?> GetGuildUser(ulong userid)
    {
        var dref = GetDiscordSocketReference();
        var user = dref?.GetUser(userid);
        if (user != null) return user;

        // user not cached
        var restSelf = await GetDiscordRestReference();
        var restUser = await restSelf.GetUserAsync(userid);
        return restUser;
    }

    public async Task<bool> SetUserRole(ulong userid, IEnumerable<AutoRoleEntry> roles)
    {
        var user = await GetGuildUser(userid);
        if (user is null) return false;
        
        try
        {
            foreach (var role in roles)
            {
                await user.AddRoleAsync(role.RoleId);
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    public async Task<bool> RemoveUserRole(ulong userid, IEnumerable<AutoRoleEntry> roles)
    {
        var user = await GetGuildUser(userid);
        if (user is null) return false;
        
        try
        {
            foreach (var role in roles)
            {
                await user.RemoveRoleAsync(role.RoleId);
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    public Task<bool> UpdateRoles()
    {
        return GuildRepository.UpdateGuildRoles(this);
    }

    public async Task SendLogMessage(EmbedBuilder embed)
    {
        var guildref = GetDiscordSocketReference();

        SocketTextChannel? chan = guildref?.GetTextChannel(LogChannel);

        if (chan != null)
        {
            await chan.SendMessageAsync(embed: embed.Build());
        }
    }

    public IUserMessage? CacheSettingsMsg;
}
