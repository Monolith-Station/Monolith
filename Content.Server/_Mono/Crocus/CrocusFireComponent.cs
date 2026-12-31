using Content.Shared.Maps;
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

    public HashSet<(EntityUid Grid, Vector2i Tile)> Scorched = [];
    public Queue<(EntityUid Grid, Vector2i Tile, TimeSpan Until)> Recovery = new();
}
