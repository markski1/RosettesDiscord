using Discord;
using Discord.WebSocket;
using Rosettes.Core;
using Rosettes.Database;
using Rosettes.Modules.Engine;
using Rosettes.Modules.Minigame.Farming;

namespace Rosettes.Modules.Minigame.Pets;

public static class PetEngine
{
    private const int RenameCost = 25;
    private static List<Pet> _petCache = [];
    private static readonly Lock PetCacheLock = new();
    private static readonly SemaphoreSlim PetCreationLock = new(1, 1);

    private static readonly Dictionary<int, (string fullName, string emoji)> PetChart = new()
    {
        //  db_id   name          emoji
        {   1,    ( "Dog",        "🐕" ) },
        {   2,    ( "Fox",        "🦊" ) },
        {   3,    ( "Cat",        "🐈" ) },
        {   4,    ( "Goat",       "🐐" ) },
        {   5,    ( "Rabbit",     "🐇" ) },
        {   6,    ( "Bat",        "🦇" ) },
        {   7,    ( "Bird",       "🐦" ) },
        {   8,    ( "Lizard",     "🦎" ) },
        {   9,    ( "Hamster",    "🐹" ) },
        {   10,   ( "Frog",       "🐸" ) },
        {   11,   ( "Raccoon",    "🦝" ) },
        {   12,   ( "Panda",      "🐼" ) },
        {   13,   ( "Mouse",      "🐁" ) },
        {   14,   ( "Crocodile",  "🐊" ) },
        {   15,   ( "Turtle",     "🐢" ) },
        {   16,   ( "Otter",      "🦦" ) },
        {   17,   ( "Parrot",     "🦜" ) },
        {   18,   ( "Skunk",      "🦨" ) },
        {   19,   ( "Chipmunk",   "🐿" ) },
        {   20,   ( "Bee",        "🐝" ) },
        {   21,   ( "Owl",        "🦉" ) },
        {   22,   ( "Wolf",       "🐺" ) },
        {   23,   ( "Shark",      "🦈" ) },
        {   24,   ( "Sheep",      "🐑" ) },
        {   25,   ( "Deer",       "🦌" ) },
        {   26,   ( "Butterfly",  "🦋" ) },
        {   27,   ( "Penguin",    "🐧" ) },
        {   28,   ( "Snake",      "🐍" ) },
        {   29,   ( "Duck",       "🦆" ) },
        {   30,   ( "Pig",        "🐖" ) }
    };

    public static string PetNames(int id)
    {
        if (!PetChart.TryGetValue(id, out var value))
            return "? Invalid Pet";

        return $"{value.emoji} {value.fullName}";
    }

    public static string PetEmojis(int id)
    {
        if (!PetChart.TryGetValue(id, out var value))
            return "?";

        return value.emoji;
    }

    public static async Task LoadAllPetsFromDatabase()
    {
        IEnumerable<Pet> petCacheTemp = await PetRepository.GetAllPetsAsync();
        var loaded = petCacheTemp.ToList();
        lock (PetCacheLock)
        {
            _petCache = loaded;
        }
    }

    private static async Task<Pet?> EnsurePetExists(ulong ownerId, int index)
    {
        await PetCreationLock.WaitAsync();
        try
        {
            Pet? pet;
            lock (PetCacheLock)
            {
                pet = _petCache.Find(x => x.OwnerId == ownerId && x.Index == index);
            }

            if (pet is not null) return pet;

            pet = await PetRepository.GetOrCreatePet(ownerId, index);
            if (pet is null) return null;

            lock (PetCacheLock)
            {
                _petCache.Add(pet);
            }
            return pet;
        }
        finally
        {
            PetCreationLock.Release();
        }
    }

    public static async Task<Pet?> GetUserPet(User user)
    {
        int index = user.MainPet;
        return index > 0 ? await EnsurePetExists(user.Id, index) : null;
    }

    private static List<Pet> GetAllUserPets(User user)
    {
        lock (PetCacheLock)
        {
            return _petCache.FindAll(x => x.OwnerId == user.Id);
        }
    }

    public static async Task ShowPets(SocketInteraction interaction, IUser user)
    {
        User dbUser = await UserEngine.GetDbUser(user);

        await interaction.DeferAsync();

        var pets = BuildPetList(dbUser, GetAllUserPets(dbUser));
        await interaction.FollowupAsync(components: pets, allowedMentions: AllowedMentions.None, flags: MessageFlags.ComponentsV2);
    }

    private static MessageComponent BuildPetList(User dbUser, List<Pet> ownedPets)
    {
        var container = Global.MakeRosettesContainer(Global.RoseAccent);
        container.WithTextDisplay("### Your pets");

        if (ownedPets.Count == 0)
        {
            container.WithTextDisplay("Try fishing or tending your crops to find your first pet.");
        }
        else
        {
            var names = ownedPets.Select(pet =>
            {
                string name = Format.Sanitize(pet.GetName());
                return pet.Index == dbUser.MainPet ? $"**{name}** (equipped)" : name;
            });
            container.WithTextDisplay(string.Join(" - ", names));

            int page = 0;
            foreach (var group in ownedPets.Chunk(24))
            {
                var menu = new SelectMenuBuilder()
                    .WithCustomId($"defaultPet_{dbUser.Id}_{page}")
                    .WithPlaceholder(page == 0 ? "Choose a pet" : "More pets");
                if (page == 0) menu.AddOption("Unequip pet", "0");
                foreach (var pet in group) menu.AddOption(pet.GetName(), pet.Index.ToString());
                container.WithActionRow(new ActionRowBuilder().WithSelectMenu(menu));
                page++;
            }
        }

        ActionRowBuilder actions = new();
        var equipped = ownedPets.Find(pet => pet.Index == dbUser.MainPet);
        if (equipped is not null)
        {
            actions.WithButton("Pet", $"doPet_id_{equipped.Id}", ButtonStyle.Primary, emote: new Emoji("🤚"));
            actions.WithButton("View my pet", "pet_view", ButtonStyle.Secondary, emote: new Emoji("🔎"));
        }
        actions.WithButton("Inventory", "inventory", ButtonStyle.Secondary, emote: new Emoji("🎒"));
        container.WithActionRow(actions);
        Global.AddAuthorFooter(container, dbUser);

        return new ComponentBuilderV2().WithContainer(container).Build();
    }

    private static Pet? GetPetById(int id)
    {
        lock (PetCacheLock)
        {
            return _petCache.Find(pet => pet.Id == id);
        }
    }

    private static string PetReward(int happiness)
    {
        if (happiness == 0) return "Happiness full - +1 XP";
        return $"+{happiness} happiness - +1 XP";
    }

    public static async Task PetAPet(SocketMessageComponent component)
    {
        User dbUser = await UserEngine.GetDbUser(component.User);

        string action = component.Data.CustomId;
        // Older buttons only identify the owner.
        Pet? receivingPet = action.StartsWith("doPet_id_")
            ? GetPetById(int.Parse(action[9..]))
            : await GetUserPet(UserEngine.GetCachedDbUserById(ulong.Parse(action[6..])));

        if (receivingPet is null)
        {
            await component.RespondAsync("Sorry, there was an error finding that pet.", ephemeral: true);
            return;
        }

        // To get guild display names...
        if (component.User is not SocketGuildUser userGuildRef)
        {
            await component.RespondAsync("Sorry, there was an error finding that pet's owner in the guild.", ephemeral: true);
            return;
        }

        var receiverGuildUser = userGuildRef.Guild.GetUser(receivingPet.OwnerId);
        if (receiverGuildUser is null)
        {
            await component.RespondAsync("Sorry, that pet's owner is no longer available in this guild.", ephemeral: true);
            return;
        }

        int? happinessGained = receivingPet.DoPet();

        if (happinessGained is null)
        {
            await component.RespondAsync("Pets need 30 seconds between pets.", ephemeral: true);
            return;
        }

        var container = Global.MakeRosettesContainer(Global.RoseAccent);
        string owner = dbUser.Id == receivingPet.OwnerId ? "" : $"{receiverGuildUser.Mention}’s ";
        container.WithTextDisplay($"{userGuildRef.Mention} petted {owner}**{Format.Sanitize(receivingPet.GetName())}**.");
        Global.AddFooter(container, PetReward(happinessGained.Value));

        ActionRowBuilder actions = new();
        if (dbUser.MainPet > 0) actions.WithButton("View my pet", "pet_view", ButtonStyle.Secondary, emote: new Emoji("🔎"));
        else actions.WithButton("My pets", "pets", ButtonStyle.Secondary, emote: new Emoji("🐾"));
        container.WithActionRow(actions);

        ComponentBuilderV2 comps = new();
        comps.WithContainer(container);

        await component.RespondAsync(components: comps.Build(), allowedMentions: AllowedMentions.None, flags: MessageFlags.ComponentsV2);
    }

    public static async Task<int> RollForPet(User dbUser)
    {
        if (!Global.Chance(3)) return 0;
        
        int pet;
        int attempts = 0;
        
        while (true)
        {
            pet = Global.Randomize(PetChart.Count) + 1;
            if (!HasPet(dbUser, pet)) break;

            // if after 4 attempts there are only repeated pets, don't get a pet.
            attempts++;
            if (attempts == 4) return 0;
        }
        
        return await EnsurePetExists(dbUser.Id, pet) is null ? 0 : pet;
    }

    public static async Task SetDefaultPet(SocketMessageComponent component)
    {
        var dbUser = await UserEngine.GetDbUser(component.User);

        string action = component.Data.CustomId;
        if (!action.StartsWith($"defaultPet_{dbUser.Id}_"))
        {
            await component.RespondAsync("Use /pet list to choose your pet.", ephemeral: true);
            return;
        }

        int petRequested = int.Parse(component.Data.Values.Last());
        var pets = GetAllUserPets(dbUser);
        if (petRequested != 0 && !pets.Any(pet => pet.Index == petRequested))
        {
            await component.RespondAsync("You don’t own that pet.", ephemeral: true);
            return;
        }

        dbUser.SetPet(petRequested);
        await component.UpdateAsync(message =>
        {
            message.Components = BuildPetList(dbUser, pets);
            message.AllowedMentions = AllowedMentions.None;
        });
    }

    public static async Task FeedAPet(SocketMessageComponent component)
    {
        await component.DeferAsync();
        var dbUser = await UserEngine.GetDbUser(component.User);

        string foodItem = component.Data.Values.Last();
        int petId = int.Parse(component.Data.CustomId[8..]);
        Pet? pet = GetPetById(petId);

        if (pet is null)
        {
            await component.FollowupAsync("Sorry, there was an error finding that pet.", ephemeral: true);
            return;
        }

        var feedResult = await pet.TryFeed(dbUser, foodItem);
        switch (feedResult.Status)
        {
            case Pet.FeedStatus.InvalidFood:
                await component.FollowupAsync("Pets eat fish, shrimp or carrots.", ephemeral: true);
                return;
            case Pet.FeedStatus.Cooldown:
                await component.FollowupAsync("Pets can eat once every 5 minutes.", ephemeral: true);
                return;
            case Pet.FeedStatus.InventoryError:
                await component.FollowupAsync(
                    $"You don't have any {FarmEngine.GetItemName(foodItem)}, or your inventory could not be updated.",
                    ephemeral: true);
                return;
        }

        ContainerBuilder container = Global.MakeRosettesContainer(Global.RoseAccent);
        container.WithTextDisplay($"**{Format.Sanitize(pet.GetName())}** ate {FarmEngine.GetItemName(foodItem)}.");
        Global.AddFooter(container, PetReward(feedResult.HappinessGained));

        ActionRowBuilder actions = new();
        actions.WithButton("Pet", $"doPet_id_{pet.Id}", ButtonStyle.Secondary, emote: new Emoji("🤚"));
        actions.WithButton("My pets", "pets", ButtonStyle.Secondary, emote: new Emoji("🐾"));
        container.WithActionRow(actions);

        ComponentBuilderV2 comps = new();
        comps.WithContainer(container);

        await component.FollowupAsync(components: comps.Build(), allowedMentions: AllowedMentions.None, flags: MessageFlags.ComponentsV2);
    }

    private static bool HasPet(User dbUser, int id)
    {
        lock (PetCacheLock)
        {
            return _petCache.Any(x => x.OwnerId == dbUser.Id && x.Index == id);
        }
    }

    public static async Task ViewPet(SocketInteraction interaction, IUser user)
    {
        var dbUser = await UserEngine.GetDbUser(user);
        Pet? pet = await GetUserPet(dbUser);
        if (pet is null)
        {
            await interaction.RespondAsync("You don't have a pet equipped.", ephemeral: true);
            return;
        }

        ContainerBuilder container = Global.MakeRosettesContainer(Global.RoseAccent);
        string species = pet.GetBareName() != "[not named]" && PetChart.TryGetValue(pet.Index, out var type)
            ? $" - {type.fullName}" : "";
        container.WithTextDisplay($"### {Format.Sanitize(pet.GetName())}{species}");
        container.WithTextDisplay($"Happiness {pet.GetHappiness()}% - {pet.GetExp()} XP - Times petted {pet.GetTimesPet()}");
        Global.AddFooter(container, $"Found <t:{pet.GetFoundDate()}:R> - {Format.Sanitize(dbUser.NameCache)}");

        SelectMenuBuilder feedMenu = new()
        {
            Placeholder = "Choose food",
            CustomId = $"petFeed_{pet.Id}",
            MinValues = 1,
            MaxValues = 1
        };

        foreach (var (item, data) in FarmEngine.InventoryItems)
        {
            if (data.can_pet_eat) feedMenu.AddOption(data.fullName, item);
        }

        ActionRowBuilder menuRow = new();
        menuRow.WithSelectMenu(feedMenu);
        container.WithActionRow(menuRow);

        ActionRowBuilder petRow = new();
        petRow.WithButton(label: "Pet", customId: $"doPet_id_{pet.Id}", style: ButtonStyle.Primary, emote: new Emoji("🤚"));
        petRow.WithButton(label: "Rename", customId: $"pet_namechange_{pet.Id}", style: ButtonStyle.Secondary, emote: new Emoji("✏️"));
        petRow.WithButton(label: "All pets", customId: "pets", style: ButtonStyle.Secondary, emote: new Emoji("🐾"));
        container.WithActionRow(petRow);

        ComponentBuilderV2 comps = new();
        comps.WithContainer(container);

        await interaction.RespondAsync(components: comps.Build(), allowedMentions: AllowedMentions.None, flags: MessageFlags.ComponentsV2);
    }

    public static async Task BeginNameChange(SocketMessageComponent component)
    {
        var dbUser = await UserEngine.GetDbUser(component.User);
        Pet? pet = await GetUserPet(dbUser);
        if (pet is null || component.Data.CustomId != $"pet_namechange_{pet.Id}")
        {
            await component.RespondAsync("Open your equipped pet to rename it.", ephemeral: true);
            return;
        }

        string currentName = pet.GetBareName();

        TextInputBuilder nameInput = new();
        nameInput.WithCustomId("newName");
        nameInput.WithStyle(TextInputStyle.Short);
        nameInput.WithPlaceholder(currentName == "[not named]" ? "Give your pet a name" : currentName);
        nameInput.WithMinLength(3);
        nameInput.WithMaxLength(20);
        nameInput.WithRequired(true);

        LabelBuilder nameLabel = new();
        nameLabel.WithLabel("Rename your pet");
        nameLabel.WithDescription($"Costs {RenameCost} {FarmEngine.GetItemName("dabloons")}. 3-20 characters.");
        nameLabel.WithComponent(nameInput);

        ModalBuilder modal = new();
        modal.WithTitle($"Rename {pet.GetName()}");
        modal.WithCustomId($"petNamechange_{pet.Id}");
        modal.AddLabel(nameLabel);

        await component.RespondWithModalAsync(modal.Build());
    }

    public static async Task SetPetName(SocketModal modal, string newName)
    {
        var dbUser = await UserEngine.GetDbUser(modal.User);
        Pet? pet = await GetUserPet(dbUser);
        if (pet is null || modal.Data.CustomId != $"petNamechange_{pet.Id}")
        {
            await modal.RespondAsync("Open your equipped pet to rename it.", ephemeral: true);
            return;
        }

        if (newName == pet.GetBareName())
        {
            await modal.RespondAsync("Your pet already has that name.", ephemeral: true);
            return;
        }

        if (!await pet.TryRename(newName, RenameCost))
        {
            await modal.RespondAsync($"Could not rename your pet. Make sure you have {RenameCost} {FarmEngine.GetItemName("dabloons")} and try again.", ephemeral: true);
            return;
        }

        ContainerBuilder container = Global.MakeRosettesContainer(Global.RoseAccent);
        container.WithTextDisplay($"Your pet is now **{Format.Sanitize(pet.GetName())}**.");
        Global.AddFooter(container, $"Spent {RenameCost} dabloons");
        container.WithActionRow(new ActionRowBuilder().WithButton("View pet", "pet_view", ButtonStyle.Secondary, emote: new Emoji("🔎")));

        ComponentBuilderV2 comps = new();
        comps.WithContainer(container);

        await modal.RespondAsync(components: comps.Build(), allowedMentions: AllowedMentions.None, flags: MessageFlags.ComponentsV2);
    }

    public static async Task SyncWithDatabase()
    {
        List<Pet> snapshot;
        lock (PetCacheLock)
        {
            snapshot = [.._petCache];
        }

        try
        {
            foreach (var pet in snapshot)
            {
                await pet.UpdateSelf();
            }
        }
        catch (Exception ex)
        {
            Global.GenerateErrorMessage("petengine-save", $"Error syncing pets to db. {ex.Message}");
        }
    }

    public static bool AcceptablePetMeal(string foodItem)
    {
        return FarmEngine.InventoryItems.TryGetValue(foodItem, out var item) && item.can_pet_eat;
    }

    public static void TimedThings()
    {
        List<Pet> snapshot;
        lock (PetCacheLock)
        {
            snapshot = [.._petCache];
        }

        foreach (Pet pet in snapshot)
        {
            var happiness = pet.GetHappiness();

            switch (happiness)
            {
                // Depending on how the happiness ranges, the pet may lose happiness.
                case > 80:
                {
                    if (Global.Chance(80)) pet.ModifyHappiness(-1);
                    break;
                }
                case > 60:
                {
                    if (Global.Chance(40)) pet.ModifyHappiness(-1);
                    break;
                }
                default:
                {
                    if (Global.Chance(15)) pet.ModifyHappiness(-1);
                    break;
                }
            }
        }
    }
}
