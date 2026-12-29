using Content.Shared.Maps;
using Content.Shared.Weather;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Crocus;

[RegisterComponent, UnsavedComponent]
public sealed partial class CrocusFireComponent : Component
{
    [DataField(required: true)]
    public HashSet<ProtoId<ContentTileDefinition>> Grass = [];

    [DataField(required: true)]
    public TimeSpan MinBurnTime;

    [DataField(required: true)]
    public TimeSpan MaxBurnTime;

    /// <summary>Lifetime of incendiary patches on firebreaks.</summary>
    [DataField(required: true)]
    public TimeSpan PatchTime;

    [DataField(required: true)]
    public TimeSpan ScorchTime;

    /// <summary>Fire stacks and puddle units washed away per second at full intensity.</summary>
    [DataField(required: true)]
    public Dictionary<ProtoId<WeatherPrototype>, float> RainStrength = new();

    public float Rain;
    public HashSet<(EntityUid Grid, Vector2i Tile)> Scorched = [];
    public Queue<(EntityUid Grid, Vector2i Tile, TimeSpan Until)> Recovery = new();
}
