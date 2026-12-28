using Robust.Shared.GameStates;
using Robust.Shared.Prototypes;

namespace Content.Shared._Mono.Weapons.Ranged.Components;

[RegisterComponent]
public sealed partial class InfantryRoundComponent : Component;

[RegisterComponent]
public sealed partial class InfantryGunVisualsComponent : Component
{
    [DataField]
    public InfantryShotStyle Style = InfantryShotStyle.Standard;

    [DataField]
    public InfantryShotStyle? MuzzleStyle;

    [DataField]
    public bool IntegratedSuppressor;
}

[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class InfantryShotVisualsComponent : Component
{
    [AutoNetworkedField]
    public byte StyleAndSuppression;
}

public enum InfantryShotStyle : byte
{
    None = 0,
    Standard = 1,
    Heavy = 2,
}

[Prototype]
public sealed partial class InfantryShotVisualProfilePrototype : IPrototype
{
    public const byte Suppressed = 0x80;
    public const byte SecondaryPellet = 0x40;
    public const byte StyleMask = 0x3f;

    [IdDataField]
    public string ID { get; private set; } = default!;

    [DataField] public float SmokeDuration;
    [DataField] public float SmokeWidth;
    [DataField] public float SmokeOpacity;
    [DataField] public float TracerLength;
    [DataField] public float TracerWidth;
    [DataField] public float PredictionDuration;
    [DataField] public float PredictionRange;
    [DataField] public float HeatDuration;
    [DataField] public float HeatWidth;
    [DataField] public float HeatStrength;
    [DataField] public float LightDuration;
    [DataField] public float LightRadius;
    [DataField] public float LightEnergy;
    [DataField] public Color LightColor = Color.White;
    [DataField] public float NightVisionBoost;
    [DataField] public float MuzzleDuration;
    [DataField] public float MuzzleLength;
    [DataField] public float MuzzleWidth;
    [DataField] public float MuzzleLight;
    [DataField] public float MuzzleSmokeDuration;
    [DataField] public float MuzzleSmokeOpacity;
    [DataField] public float MuzzleSmokeSize = 1f;
    [DataField] public float SuppressedMuzzleScale;
    [DataField] public float SuppressedMuzzleStrength;
}
