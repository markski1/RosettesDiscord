using Rosettes.Core;
using Rosettes.Database;
using Rosettes.Modules.Engine;

// ReSharper disable InconsistentNaming

namespace Rosettes.Modules.Minigame.Pets;

public class Pet
{
    public enum FeedStatus
    {
        Allowed,
        InvalidFood,
        Cooldown,
        InventoryError
    }

    private readonly object _interactionLock = new();
    private readonly SemaphoreSlim _feeding = new(1, 1);
    public int Id;
    public int Index;
    private int _timesPet;
    private int _exp;
    private readonly int _foundDate;
    private int _happiness;
    public ulong OwnerId;
    private string _name;

    public int LastInteracted = 0;
    public int LastPet = 0;
    public int LastFed = 0;
    private readonly PendingChanges _changes = new();

    public Pet(int pet_id, int pet_index, ulong owner_id, string pet_name, int exp, int times_pet, int found_date, int happiness)
    {
        Id = pet_id;
        Index = pet_index;
        OwnerId = owner_id;
        _name = pet_name;
        _timesPet = times_pet;
        _exp = exp;
        _foundDate = found_date;
        _happiness = happiness;
        // if pet was never initialized, last interaction will be set as now.
        if (_foundDate == 0)
        {
            _foundDate = Global.CurrentUnix();
            _changes.Mark();
        }
    }

    public int? DoPet()
    {
        lock (_interactionLock)
        {
            if (Global.CurrentUnix() <= LastPet) return null;

            LastPet = Global.CurrentUnix() + 30;
            int happiness = ModifyHappiness(Global.Randomize(10) + 8);
            AddExp(1);
            _timesPet++;
            _changes.Mark();
            return happiness;
        }
    }

    public async Task<(FeedStatus Status, int HappinessGained)> TryFeed(User user, string foodItem)
    {
        if (!PetEngine.AcceptablePetMeal(foodItem)) return (FeedStatus.InvalidFood, 0);

        await _feeding.WaitAsync();

        try
        {
            if (Global.CurrentUnix() <= LastFed) return (FeedStatus.Cooldown, 0);
            if (!await FarmRepository.TryConsumeInventoryItem(user, foodItem, 1))
                return (FeedStatus.InventoryError, 0);

            lock (_interactionLock)
            {
                LastFed = Global.CurrentUnix() + 300;
                int happiness = ModifyHappiness(Global.Randomize(10) + 5);
                AddExp(1);
                _changes.Mark();
                return (FeedStatus.Allowed, happiness);
            }
        }
        finally
        {
            _feeding.Release();
        }
    }

    public int ModifyHappiness(int modify)
    {
        lock (_interactionLock)
        {
            int value = Math.Clamp(_happiness + modify, 0, 100);
            int change = value - _happiness;
            if (change == 0) return 0;
            _happiness = value;
            _changes.Mark();
            return change;
        }
    }

    // Returns the pet's custom name, or the generic animal name if the pet has not been named.
    public string GetName()
    {
        if (_name != "[not named]")
        {
            return $"{PetEngine.PetEmojis(Index)} {_name}";
        }

        return PetEngine.PetNames(Index);
    }

    private void AddExp(int exp)
    {
        _exp += exp;
    }

    public int GetExp()
    {
        return _exp;
    }

    public int GetTimesPet()
    {
        return _timesPet;
    }

    public string GetBareName()
    {
        return _name;
    }

    public async Task<bool> TryRename(string newName, int cost)
    {
        if (!await PetRepository.TryRenamePet(this, newName, cost)) return false;
        _name = newName;
        return true;
    }

    public int GetFoundDate()
    {
        return _foundDate;
    }

    internal int GetHappiness()
    {
        return _happiness;
    }

    public Task UpdateSelf() => _changes.SaveAsync(this, PetRepository.UpdatePet);
}
