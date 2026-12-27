using System.Numerics;
using Content.Shared.Maps;
using Content.Shared.Weather;
using Robust.Shared.GameStates;
using Robust.Shared.Prototypes;
using Robust.Shared.Utility;

namespace Content.Shared._Mono.Crocus;

[RegisterComponent, NetworkedComponent]
public sealed partial class CrocusWinterComponent : Component;

[Prototype]
public sealed partial class CrocusWinterPrototype : IPrototype
{
    public static ProtoId<CrocusWinterPrototype> Settings = "Crocus";

    [IdDataField] public string ID { get; private set; } = default!;

    [DataField(required: true)] public float NormalTemperature;
    [DataField(required: true)] public float WinterTemperature;
    [DataField(required: true)] public EntProtoId DockworkerCoat;
    [DataField(required: true)] public Dictionary<ProtoId<ContentTileDefinition>, ProtoId<ContentTileDefinition>> SnowTiles = new();
    [DataField(required: true)] public HashSet<EntProtoId> Pines = new();
    [DataField(required: true)] public SpriteSpecifier.Rsi[] SnowyPines = [];
    [DataField(required: true)] public Vector2 PineOffset;
    [DataField(required: true)] public SpriteSpecifier.Rsi Footprint = default!;
    [DataField(required: true)] public Color FootprintColor;
    [DataField(required: true)] public float StepDistance;
    [DataField(required: true)] public float FootOffset;
    [DataField(required: true)] public float FootprintLifetime;
    [DataField(required: true)] public int MaxFootprints;
    [DataField(required: true)] public Dictionary<ProtoId<WeatherPrototype>, float> SnowfallRates = new();
}
