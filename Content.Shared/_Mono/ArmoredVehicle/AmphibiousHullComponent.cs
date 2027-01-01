using Content.Shared.Maps;
using Robust.Shared.GameStates;
using Robust.Shared.Prototypes;

namespace Content.Shared._Mono.ArmoredVehicle;

[RegisterComponent, NetworkedComponent]
public sealed partial class AmphibiousHullComponent : Component
{
    /// <summary>Submerged terrain where the hull drives under water power.</summary>
    [DataField(required: true)]
    public ProtoId<ContentTileDefinition> ShallowTile;

    /// <summary>Fraction of forward and reverse speed available afloat.</summary>
    [DataField(required: true)]
    public float WaterSpeed;
}
