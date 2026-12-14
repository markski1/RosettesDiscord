using Dapper;
using Rosettes.Core;
using Rosettes.Modules.Minigame.Pets;

namespace Rosettes.Database;

public abstract class PetRepository
{
    private const string SelectPets = "SELECT pet_id, pet_index, owner_id, pet_name, exp, times_pet, found_date, happiness FROM pets";

    public static async Task<IEnumerable<Pet>> GetAllPetsAsync()
    {
        using var db = DatabasePool.GetConnection();
        return await db.QueryAsync<Pet>(SelectPets);
    }

    public static async Task<Pet?> GetOrCreatePet(ulong ownerId, int index)
    {
        using var db = DatabasePool.GetConnection();
        const string sql = """
            INSERT INTO pets (pet_index, owner_id, pet_name, found_date)
            VALUES (@Index, @OwnerId, '[not named]', @FoundDate)
            ON DUPLICATE KEY UPDATE pet_id = pet_id;
            """ + SelectPets + " WHERE owner_id = @OwnerId AND pet_index = @Index";

        try
        {
            return await db.QuerySingleAsync<Pet>(sql, new { Index = index, OwnerId = ownerId, FoundDate = Global.CurrentUnix() });
        }
        catch (Exception ex)
        {
            Global.GenerateErrorMessage("sql-insertpet", $"sqlException code {ex.Message}");
            return null;
        }
    }

    public static async Task<bool> TryRenamePet(Pet pet, string newName, int cost)
    {
        if (cost <= 0) return false;
        using var db = DatabasePool.GetConnection();
        const string sql = """
            UPDATE pets AS p
            JOIN users_inventory AS i ON i.id = p.owner_id
            SET p.pet_name = @newName, i.dabloons = i.dabloons - @cost
            WHERE p.pet_id = @Id AND p.owner_id = @OwnerId AND i.dabloons >= @cost
              AND NOT (BINARY p.pet_name <=> BINARY @newName)
            """;
        try
        {
            return await db.ExecuteAsync(sql, new { pet.Id, pet.OwnerId, newName, cost }) > 0;
        }
        catch (Exception ex)
        {
            Global.GenerateErrorMessage("sql-renamepet", $"Failed to rename pet: {ex.Message}");
            return false;
        }
    }

    public static async Task<bool> UpdatePets(Pet[] pets)
    {
        using var db = DatabasePool.GetConnection();
        var parameters = new DynamicParameters();
        List<string> rows = [];
        for (int i = 0; i < pets.Length; i++)
        {
            var pet = pets[i];
            rows.Add($"SELECT @id{i} id, @times{i} times_pet, @found{i} found_date, @happiness{i} happiness, @exp{i} exp");
            parameters.Add($"id{i}", pet.Id);
            parameters.Add($"times{i}", pet.GetTimesPet());
            parameters.Add($"found{i}", pet.GetFoundDate());
            parameters.Add($"happiness{i}", pet.GetHappiness());
            parameters.Add($"exp{i}", pet.GetExp());
        }

        string sql = $"""
            UPDATE pets p JOIN ({string.Join(" UNION ALL ", rows)}) v ON p.pet_id = v.id
            SET p.times_pet = v.times_pet, p.found_date = v.found_date, p.happiness = v.happiness, p.exp = v.exp
            """;
        return await db.ExecuteAsync(sql, parameters) == pets.Length;
    }
}
