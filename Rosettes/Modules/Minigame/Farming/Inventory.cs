namespace Rosettes.Modules.Minigame.Farming;

public sealed class Inventory
{
    public int Dabloons { get; init; }
    public int Seedbag { get; init; }
    public int Plots { get; init; }
    public int DegradedMask { get; init; }
    public int Farmtools { get; init; }
    public int Fishpole { get; init; }
    public int Tomato { get; init; }
    public int Carrot { get; init; }
    public int Potato { get; init; }
    public int Fish { get; init; }
    public int UncommonFish { get; init; }
    public int RareFish { get; init; }
    public int Shrimp { get; init; }
    public int Garbage { get; init; }

    public int GetAmount(string item)
    {
        return item switch
        {
            "dabloons" => Dabloons,
            "seedbag" => Seedbag,
            "plots" => Plots,
            "plots_degraded" => DegradedMask,
            "farmtools" => Farmtools,
            "fishpole" => Fishpole,
            "tomato" => Tomato,
            "carrot" => Carrot,
            "potato" => Potato,
            "fish" => Fish,
            "uncommonfish" => UncommonFish,
            "rarefish" => RareFish,
            "shrimp" => Shrimp,
            "garbage" => Garbage,
            _ => throw new ArgumentException("Unknown inventory item.", nameof(item))
        };
    }

    public List<int> GetDegradedPlots()
    {
        List<int> plots = [];
        for (int i = 0; i < 3; i++)
        {
            if ((DegradedMask & (1 << i)) != 0) plots.Add(i + 1);
        }
        return plots;
    }
}
