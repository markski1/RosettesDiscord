using System.Security.Cryptography;
using System.Text;
using Dapper;
using Discord;
using Rosettes.Core;
using Rosettes.Modules.Engine;

namespace Rosettes.Database;

public class UserRepository
{
    public static async Task<IEnumerable<User>> GetAllUsersAsync()
    {
        using var db = DatabasePool.GetConnection();

        const string sql = "SELECT id, username, namecache, exp, mainpet FROM users";

        return await db.QueryAsync<User>(sql);
    }

    public static async Task<bool> CheckUserExists(IUser user)
    {
        using var db = DatabasePool.GetConnection();

        const string sql = "SELECT count(1) FROM users WHERE id=@Id";

        try
        {
            return await db.ExecuteScalarAsync<bool>(sql, new { user.Id });
        }
        catch (Exception ex)
        {
            Global.GenerateErrorMessage("sql-checkuserexists", $"sqlException code {ex.Message}");
            throw;
        }
    }

    public static async Task<User> GetUserData(IUser user)
    {
        using var db = DatabasePool.GetConnection();

        const string sql = "SELECT id, username, namecache, exp, mainpet FROM users WHERE id=@id";

        try
        {
            return await db.QueryFirstOrDefaultAsync<User>(sql, new { id = user.Id }) ?? new User(null);
        }
        catch (Exception ex)
        {
            Global.GenerateErrorMessage("sql-getuserdata", $"sqlException code {ex.Message}");
            return new User(null);
        }
    }

    public static async Task<bool> InsertUser(User user)
    {
        using var db = DatabasePool.GetConnection();

        const string sql = """
                           INSERT INTO users (id, username, namecache, mainpet)
                           VALUES(@Id, @Username, @NameCache, @MainPet)
                           """;

        const string sql2 = "INSERT INTO users_inventory (id) VALUES(@Id)";

        if (db.State == System.Data.ConnectionState.Closed)
        {
            await db.OpenAsync();
        }

        await using var transaction = await db.BeginTransactionAsync();

        try
        {
            int userInserted = await db.ExecuteAsync(
                sql,
                new { user.Id, user.Username, user.NameCache, user.MainPet },
                transaction);
            int inventoryInserted = await db.ExecuteAsync(sql2, new { user.Id }, transaction);

            if (userInserted != 1 || inventoryInserted != 1)
            {
                await transaction.RollbackAsync();
                return false;
            }

            await transaction.CommitAsync();
            return true;
        }
        catch (Exception ex)
        {
            try { await transaction.RollbackAsync(); } catch { }
            Global.GenerateErrorMessage("sql-insertuser", $"sqlException code {ex.Message}");
            return false;
        }
    }

    public static async Task<bool> UpdateUsers(User[] users)
    {
        using var db = DatabasePool.GetConnection();
        var parameters = new DynamicParameters();
        List<string> rows = [];
        for (int i = 0; i < users.Length; i++)
        {
            var user = users[i];
            rows.Add($"SELECT @id{i} id, @username{i} username, @name{i} namecache, @pet{i} mainpet, @exp{i} exp");
            parameters.Add($"id{i}", user.Id);
            parameters.Add($"username{i}", user.Username);
            parameters.Add($"name{i}", user.NameCache);
            parameters.Add($"pet{i}", user.MainPet);
            parameters.Add($"exp{i}", user.Exp);
        }

        string sql = $"""
            UPDATE users u JOIN ({string.Join(" UNION ALL ", rows)}) v ON u.id = v.id
            SET u.username = v.username, u.namecache = v.namecache, u.mainpet = v.mainpet, u.exp = v.exp
            """;
        return await db.ExecuteAsync(sql, parameters) == users.Length;
    }

    public static string HashRosettesKey(string rosettesKey)
    {
        byte[] bytes = SHA256.HashData(Encoding.UTF8.GetBytes(rosettesKey));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    public static async Task<ulong?> GetUserByRosettesKey(string rosettesKey)
    {
        using var db = DatabasePool.GetConnection();

        const string sql = """
                           SELECT id
                           FROM login_keys
                           WHERE login_key_hash = @KeyHash OR login_key = @PlainKey
                           LIMIT 1
                           """;

        try
        {
            ulong? userId = await db.QueryFirstOrDefaultAsync<ulong?>(sql, new
            {
                KeyHash = HashRosettesKey(rosettesKey),
                PlainKey = rosettesKey
            });

            if (userId is not null && userId != 0)
            {
                await db.ExecuteAsync("UPDATE login_keys SET last_used_at=UTC_TIMESTAMP() WHERE id=@Id", new { Id = userId.Value });
            }

            return userId;
        }
        catch (Exception ex)
        {
            Global.GenerateErrorMessage("sql-getuserbyrosetteskey", $"sqlException code {ex.Message}");
            throw;
        }
    }
}
