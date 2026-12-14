using System.Text;
using Dapper;
using Discord.WebSocket;
using Rosettes.Core;
using Rosettes.Modules.Engine.Guild;

namespace Rosettes.Database;

public class GuildRepository
{
    private static readonly StripedLocks RoleSyncLocks = new();
    public static async Task<IEnumerable<Guild>> GetAllGuildsAsync()
    {
        using var db = DatabasePool.GetConnection();

        const string sql = "SELECT id, namecache, members, settings, ownerid, defaultrole, logchan, rpgchan FROM guilds";

        return await db.QueryAsync<Guild>(sql);
    }

    public static async Task<bool> CheckGuildExists(ulong guildId)
    {
        using var db = DatabasePool.GetConnection();

        const string sql = "SELECT count(1) FROM guilds WHERE id=@guildId";

        try
        {
            return await db.ExecuteScalarAsync<bool>(sql, new { guildId });
        }
        catch (Exception ex)
        {
            Global.GenerateErrorMessage("sql-checkguildexists", $"sqlException code {ex.Message}");
            throw;
        }
    }

    public static async Task<Guild> GetGuildData(SocketGuild guild)
    {
        using var db = DatabasePool.GetConnection();

        const string sql = "SELECT id, namecache, members, settings, ownerid, defaultrole, logchan, rpgchan FROM guilds WHERE id=@id";

        try
        {
            return await db.QueryFirstOrDefaultAsync<Guild>(sql, new { id = guild.Id }) ?? new Guild(null);
        }
        catch (Exception ex)
        {
            Global.GenerateErrorMessage("sql-getguilddata", $"sqlException code {ex.Message}");
            return new Guild(null);
        }
    }

    public static async Task<bool> SetGuildSettings(ulong id, GuildSettings fields)
    {
        using var db = DatabasePool.GetConnection();
        const string sql = """
            UPDATE guilds
            SET settings = @Settings, defaultrole = @DefaultRole, logchan = @LogChannel, rpgchan = @FarmChannel
            WHERE id = @id
            """;
        try
        {
            return await db.ExecuteAsync(sql, new { id, fields.Settings, fields.DefaultRole, fields.LogChannel, fields.FarmChannel }) == 1;
        }
        catch (Exception ex)
        {
            Global.GenerateErrorMessage("sql-updateguild", $"sqlException code {ex.Message}");
            return false;
        }
    }

    public static async Task<GuildSettings?> GetGuildRuntimeFields(ulong guildId)
    {
        using var db = DatabasePool.GetConnection();
        const string sql = "SELECT settings, defaultrole, logchan AS LogChannel, rpgchan AS FarmChannel FROM guilds WHERE id=@guildId";
        try
        {
            return await db.QuerySingleOrDefaultAsync<GuildSettings>(sql, new { guildId });
        }
        catch (Exception ex)
        {
            Global.GenerateErrorMessage("sql-getguildruntimefields", $"sqlException code {ex.Message}");
            return null;
        }
    }

    public static async Task<bool> InsertGuild(Guild guild)
    {
        using var db = DatabasePool.GetConnection();

        const string sql = """
                           INSERT INTO guilds (id, namecache, members, settings, ownerid)
                           VALUES(@Id, @NameCache, @Members, @Settings, @OwnerId)
                           """;

        try
        {
            return await db.ExecuteAsync(sql, new { guild.Id, guild.NameCache, guild.Members, guild.Settings, guild.OwnerId }) > 0;
        }
        catch (Exception ex)
        {
            Global.GenerateErrorMessage("sql-insertguild", $"sqlException code {ex.Message}");
            return false;
        }
    }

    public static async Task SyncGuilds(Guild[] guilds)
    {
        using var db = DatabasePool.GetConnection();
        var parameters = new DynamicParameters();
        List<string> rows = [];
        var previous = guilds.ToDictionary(guild => guild.Id, guild => guild.CurrentSettings);
        for (int i = 0; i < guilds.Length; i++)
        {
            var guild = guilds[i];
            rows.Add($"(@id{i}, @name{i}, @members{i}, @settings{i}, @owner{i})");
            parameters.Add($"id{i}", guild.Id);
            parameters.Add($"name{i}", guild.NameCache);
            parameters.Add($"members{i}", guild.Members);
            parameters.Add($"settings{i}", guild.Settings);
            parameters.Add($"owner{i}", guild.OwnerId);
        }

        string sql = $"""
            INSERT INTO guilds (id, namecache, members, settings, ownerid)
            VALUES {string.Join(", ", rows)}
            ON DUPLICATE KEY UPDATE namecache = VALUES(namecache), members = VALUES(members), ownerid = VALUES(ownerid);

            SELECT id, namecache, members, settings, ownerid, defaultrole, logchan, rpgchan FROM guilds WHERE id IN @ids
            """;
        parameters.Add("ids", previous.Keys.ToArray());
        var refreshed = (await db.QueryAsync<Guild>(sql, parameters)).ToDictionary(guild => guild.Id);
        foreach (var guild in guilds)
        {
            if (refreshed.TryGetValue(guild.Id, out var row))
                guild.RefreshSettings(previous[guild.Id], row.CurrentSettings);
        }
    }

    public static async Task<bool> UpdateGuildRoles(Guild guild)
    {
        var discordGuild = guild.GetDiscordSocketReference();
        if (discordGuild is null) return false;

        var roleSyncLock = RoleSyncLocks[guild.Id];
        await roleSyncLock.WaitAsync();
        try
        {
            using var db = DatabasePool.GetConnection();
            var roles = discordGuild.Roles.Where(r => !r.IsEveryone && !r.IsManaged).ToList();

            if (db.State == System.Data.ConnectionState.Closed)
            {
                db.Open();
            }

            await using var transaction = await db.BeginTransactionAsync();
            try
            {
                await db.ExecuteAsync("DELETE FROM roles WHERE guildid = @Id", new { guild.Id }, transaction);

                if (roles.Count > 0)
                {
                    var sql = new StringBuilder("INSERT INTO roles (id, rolename, guildid, color) VALUES ");
                    var parameters = new DynamicParameters();
                    parameters.Add("GuildId", guild.Id);

                    for (int i = 0; i < roles.Count; i++)
                    {
                        if (i > 0) sql.Append(", ");
                        sql.Append($"(@Id{i}, @Name{i}, @GuildId, @Color{i})");
                        parameters.Add($"Id{i}", roles[i].Id);
                        parameters.Add($"Name{i}", roles[i].Name);
                        parameters.Add($"Color{i}", roles[i].Colors.PrimaryColor.ToString());
                    }

                    await db.ExecuteAsync(sql.ToString(), parameters, transaction);
                }

                await transaction.CommitAsync();
                return true;
            }
            catch (Exception ex)
            {
                await transaction.RollbackAsync();
                Global.GenerateErrorMessage("sql-updateguildroles", $"Transaction failed: {ex.Message}");
                return false;
            }
        }
        finally
        {
            roleSyncLock.Release();
        }
    }

    public static async Task UpsertGuildRole(SocketRole role)
    {
        if (role.IsEveryone || role.IsManaged)
        {
            await DeleteGuildRole(role);
            return;
        }

        var roleSyncLock = RoleSyncLocks[role.Guild.Id];
        await roleSyncLock.WaitAsync();
        try
        {
            using var db = DatabasePool.GetConnection();
            const string sql = """
                INSERT INTO roles (id, rolename, guildid, color)
                VALUES (@Id, @Name, @GuildId, @Color)
                ON DUPLICATE KEY UPDATE rolename = @Name, guildid = @GuildId, color = @Color
                """;
            await db.ExecuteAsync(sql, new
            {
                role.Id,
                role.Name,
                GuildId = role.Guild.Id,
                Color = role.Colors.PrimaryColor.ToString()
            });
        }
        catch (Exception ex)
        {
            Global.GenerateErrorMessage("sql-upsertguildrole", $"Failed to update role {role.Id}: {ex.Message}");
        }
        finally
        {
            roleSyncLock.Release();
        }
    }

    public static async Task DeleteGuildRole(SocketRole role)
    {
        var roleSyncLock = RoleSyncLocks[role.Guild.Id];
        await roleSyncLock.WaitAsync();
        try
        {
            using var db = DatabasePool.GetConnection();
            await db.ExecuteAsync("DELETE FROM roles WHERE id = @Id AND guildid = @GuildId",
                new { role.Id, GuildId = role.Guild.Id });
        }
        catch (Exception ex)
        {
            Global.GenerateErrorMessage("sql-deleteguildrole", $"Failed to delete role {role.Id}: {ex.Message}");
        }
        finally
        {
            roleSyncLock.Release();
        }
    }
}
