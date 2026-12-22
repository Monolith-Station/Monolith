using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;
using Content.Shared._Mono.Sector.Drydock;

namespace Content.Server._Mono.Sector.Drydock;

internal record struct LoadKey([property: JsonRequired] string Kind, [property: JsonRequired] int X,
    [property: JsonRequired] int Y, [property: JsonRequired] string Host, [property: JsonRequired] string Path);
internal sealed record ArmState(LoadKey Key, bool Present, LoadItem? Item);
internal sealed record HullLoading(List<ArmState> Arms, List<MachineState> Engineering)
{
    [JsonIgnore] public Guid Revision { get; } = Guid.NewGuid();
}

internal sealed record LoadingRack(List<LoadItem> Guns, List<LoadItem> Ammo,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] List<StoredSupply>? Supplies = null)
{
    [JsonIgnore] public int SupplyCount => Ammo.Count + (Supplies?.Count ?? 0);

    public LoadingRack Draft() => new(new(Guns), new(Ammo), Supplies == null ? new() : new(Supplies));
}

internal sealed record FuelStack(string Proto, int Count);
internal sealed record FuelTank(string Proto, float Temperature, Dictionary<string, int> Reagents);
internal sealed record StoredSupply(JarState? Jar = null, PartState? Part = null, CanisterState? Canister = null,
    FuelStack? Stack = null, FuelTank? Solution = null)
{
    [JsonIgnore] public string Proto => Jar?.Proto ?? Part?.Proto ?? Canister?.Proto ?? Stack?.Proto ?? Solution?.Proto ?? string.Empty;
}

internal sealed record SupplyEntry(LoadItem? Ammo, StoredSupply? Supply)
{
    public string Proto => Ammo?.Proto ?? Supply!.Proto;
}

internal sealed record LoadingStock(LoadingRack? Company, Dictionary<string, LoadingRack> Personal);
internal sealed record LoadPlan(HullLoading Hull, LoadingRack Rack, List<LoadCost> Costs);
internal sealed record ResolvedLoad(LoadTarget Target, LoadRequest Request, string Product, int UnitsPerPack, LoadItem? StockItem,
    StoredSupply? Supply = null);

internal sealed record LoadItem
{
    public required string Proto { get; init; }
    public required int Count { get; init; }
    [JsonRequired] public bool Spent { get; init; }
    [JsonRequired] public string? VirtualProto { get; init; }
    [JsonRequired] public int VirtualCount { get; init; }
    [JsonRequired] public bool Infinite { get; init; }
    [JsonRequired] public bool? BoltClosed { get; init; }
    [JsonRequired] public LoadItem? Magazine { get; init; }
    [JsonRequired] public LoadItem? Chamber { get; init; }
    public required List<LoadItem> Rounds { get; init; }
}

internal sealed record MachineState
{
    public required LoadKey Key { get; init; }
    public required bool Present { get; init; }
    [JsonRequired] public int Width { get; set; }
    [JsonRequired] public int Height { get; set; }
    [JsonRequired] public float Temperature { get; set; }
    [JsonRequired] public float Insertion { get; set; }
    [JsonRequired] public bool Melted { get; set; }
    [JsonRequired] public GasState? Gas { get; set; }
    [JsonRequired] public List<CellState> Cells { get; set; } = [];
    [JsonRequired] public PartState? Staged { get; set; }
    [JsonRequired] public JarState? Jar { get; set; }
    [JsonRequired] public Dictionary<string, int> Materials { get; set; } = [];
    [JsonRequired] public Dictionary<string, int> Reagents { get; set; } = [];
    [JsonRequired] public float FractionalMaterial { get; set; }
    [JsonRequired] public Dictionary<string, float> FractionalReagents { get; set; } = [];
    [JsonRequired] public CanisterState? Canister { get; set; }

    public MachineState CopyForPlanning() => this with
    {
        Cells = new(Cells),
        Materials = new(Materials),
        Reagents = new(Reagents),
    };
}

internal sealed record CellState(int X, int Y, PartState? Part);
internal sealed record JarState(string Proto, int Amount);
internal sealed record GasState(float Volume, float Temperature, Dictionary<string, float> Moles);
internal sealed record TankState(string Proto, GasState Gas);
internal sealed record CanisterState(string Proto, GasState Gas, float Pressure, bool Open, TankState? Tank,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? Locked = null);
internal sealed record PartState(string Proto, string Material, float Temperature, float MeltHealth, bool Melted,
    float Insertion, float NeutronCrossSection, Dictionary<string, float> Properties, GasState? Gas);

public sealed partial class DrydockSystem
{
    private ConditionalWeakTable<StoredHullRecord, HullLoading> _loads = new();
    private ConditionalWeakTable<Dictionary<string, int>, LoadingRack> _racks = new();

    internal HullLoading? GetLoading(StoredHullRecord hull) => _loads.TryGetValue(hull, out var load) ? load : null;

    internal void SetLoading(StoredHullRecord hull, HullLoading load) => _loads.AddOrUpdate(hull, load);

    internal LoadingRack? GetRack(Dictionary<string, int> counts)
    {
        if (_racks.TryGetValue(counts, out var rack))
            return rack;
        return counts.Count == 0 ? _racks.GetValue(counts, _ => new LoadingRack([], [])) : null;
    }

    internal void SetRack(Dictionary<string, int> counts, LoadingRack rack)
        => _racks.AddOrUpdate(counts, rack.Supplies is { Count: 0 } ? rack with { Supplies = null } : rack);
}
