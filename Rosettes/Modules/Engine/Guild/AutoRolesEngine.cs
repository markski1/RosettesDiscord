using Dapper;
using Rosettes.Database;

namespace Rosettes.Modules.Engine.Guild;

public static class AutoRolesEngine
{
    private static readonly List<AutoRoleEntry> _autoRolesEntries = [];
    private static readonly List<AutoRoleGroup> _autoRolesGroups = [];
    private static readonly SemaphoreSlim MutationLock = new(1, 1);
    private static readonly Lock ArCacheLock = new();

    public static ulong GetGuildIdFromMessage(ulong messageid)
    {
        lock (ArCacheLock)
        {
            return _autoRolesGroups.FirstOrDefault(x => x.MessageId == messageid)?.GuildId ?? 0;
        }
    }

    public static string GetNameFromCode(uint code)
    {
        lock (ArCacheLock)
        {
            return _autoRolesGroups.FirstOrDefault(x => x.Id == code)?.Name ?? "Autoroles.";
        }
    }

    public static IEnumerable<AutoRoleEntry> GetMessageRolesForEmote(ulong messageid, string emoteName)
    {
        lock (ArCacheLock)
        {
            uint? parentGroup = _autoRolesGroups.FirstOrDefault(x => x.MessageId == messageid)?.Id;
            if (parentGroup is null) return [];

            return _autoRolesEntries
                .Where(role => role.RoleGroupId == parentGroup.Value && role.Emote == emoteName)
                .ToList();
        }
    }

    public static IEnumerable<AutoRoleEntry>? GetRolesByCode(uint code, ulong guildid)
    {
        lock (ArCacheLock)
        {
            uint? parentGroup = _autoRolesGroups.FirstOrDefault(x => x.Id == code && x.GuildId == guildid)?.Id;
            if (parentGroup is null) return null;

            return _autoRolesEntries
                .Where(role => role.RoleGroupId == parentGroup.Value)
                .ToList();
        }
    }

    private static async Task<T> MutateAsync<T>(Func<Task<T>> action)
    {
        await MutationLock.WaitAsync();
        try
        {
            return await action();
        }
        finally
        {
            MutationLock.Release();
        }
    }

    public static Task<bool> SyncWithDatabase() => ReloadGuildFromDatabase(null);

    public static Task<bool> ReloadGuildFromDatabase(ulong? guildId) => MutateAsync(async () =>
    {
        using var db = DatabasePool.GetConnection();
        string filter = guildId.HasValue ? " WHERE guildid = @guildId" : "";
        var entries = await db.QueryAsync<AutoRoleEntry>(
            "SELECT guildid, emote, roleid, rolegroupid FROM autorole_entries" + filter, new { guildId });
        var groups = await db.QueryAsync<AutoRoleGroup>(
            "SELECT id, guildid, messageid, name FROM autorole_groups" + filter, new { guildId });

        lock (ArCacheLock)
        {
            _autoRolesEntries.RemoveAll(x => guildId is null || x.GuildId == guildId);
            _autoRolesEntries.AddRange(entries);
            _autoRolesGroups.RemoveAll(x => guildId is null || x.GuildId == guildId);
            _autoRolesGroups.AddRange(groups);
        }
        return true;
    });

    public static Task<uint?> CreateGroupTransactional(
        ulong guildId, string name, IReadOnlyList<(string emote, ulong roleId)> entries) => MutateAsync<uint?>(async () =>
    {
        using var db = DatabasePool.GetConnection();
        AutoRoleGroup group;
        List<AutoRoleEntry> roles;
        try
        {
            await db.OpenAsync();
            await using var transaction = await db.BeginTransactionAsync();
            const string insertGroup = """
                INSERT INTO autorole_groups (guildid, messageid, name) VALUES (@guildId, 0, @name);
                SELECT LAST_INSERT_ID();
                """;
            uint groupId = await db.ExecuteScalarAsync<uint>(insertGroup, new { guildId, name }, transaction);
            group = new AutoRoleGroup(groupId, guildId, 0, name);
            roles = entries.Select(entry => new AutoRoleEntry(guildId, entry.emote, entry.roleId, groupId)).ToList();

            var parameters = new DynamicParameters(new { guildId, groupId });
            var values = new List<string>(roles.Count);
            for (int i = 0; i < roles.Count; i++)
            {
                values.Add($"(@guildId, @emote{i}, @roleId{i}, @groupId)");
                parameters.Add($"emote{i}", roles[i].Emote);
                parameters.Add($"roleId{i}", roles[i].RoleId);
            }

            const string insertEntries = "INSERT INTO autorole_entries (guildid, emote, roleid, rolegroupid) VALUES ";
            await db.ExecuteAsync(insertEntries + string.Join(", ", values), parameters, transaction);
            await transaction.CommitAsync();
        }
        catch (Exception ex)
        {
            Rosettes.Core.Global.GenerateErrorMessage("autoroles-create", $"Failed to create autorole group: {ex.Message}");
            return null;
        }

        lock (ArCacheLock)
        {
            _autoRolesGroups.Add(group);
            _autoRolesEntries.AddRange(roles);
        }
        return group.Id;
    });

    public static Task<bool> DeleteGroupTransactional(ulong guildId, uint groupId) => MutateAsync(async () =>
    {
        using var db = DatabasePool.GetConnection();
        try
        {
            await db.OpenAsync();
            await using var transaction = await db.BeginTransactionAsync();
            await db.ExecuteAsync(
                "DELETE FROM autorole_entries WHERE guildid = @guildId AND rolegroupid = @groupId",
                new { guildId, groupId }, transaction);
            int affected = await db.ExecuteAsync(
                "DELETE FROM autorole_groups WHERE guildid = @guildId AND id = @groupId",
                new { guildId, groupId }, transaction);
            if (affected != 1) return false;
            await transaction.CommitAsync();
        }
        catch (Exception ex)
        {
            Rosettes.Core.Global.GenerateErrorMessage("autoroles-delete", $"Failed to delete autorole group: {ex.Message}");
            return false;
        }

        lock (ArCacheLock)
        {
            _autoRolesEntries.RemoveAll(x => x.GuildId == guildId && x.RoleGroupId == groupId);
            _autoRolesGroups.RemoveAll(x => x.GuildId == guildId && x.Id == groupId);
        }
        return true;
    });

    public static Task<bool> UpdateGroupMessageId(uint code, ulong messageId) => MutateAsync(async () =>
    {
        using var db = DatabasePool.GetConnection();
        const string sql = "UPDATE autorole_groups SET messageid = @messageId WHERE id = @code";
        if (await db.ExecuteAsync(sql, new { messageId, code }) != 1) return false;

        lock (ArCacheLock)
        {
            var group = _autoRolesGroups.Find(x => x.Id == code);
            if (group is not null) group.MessageId = messageId;
        }
        return true;
    });
}

public class AutoRoleEntry(ulong guildid, string emote, ulong roleid, uint rolegroupid)
{
    public ulong GuildId = guildid;
    public string Emote = emote;
    public ulong RoleId = roleid;
    public uint RoleGroupId = rolegroupid;
}

public class AutoRoleGroup(uint id, ulong guildid, ulong messageid, string name)
{
    public uint Id = id;
    public ulong GuildId = guildid;
    public ulong MessageId = messageid;
    public string Name = name;
}
