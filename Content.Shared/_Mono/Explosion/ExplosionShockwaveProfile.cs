using Robust.Shared.Prototypes;

namespace Content.Shared._Mono.Explosion;

[Prototype]
public sealed partial class ExplosionShockwaveProfilePrototype : IPrototype
{
    [IdDataField] public string ID { get; private set; } = default!;

    [DataField] public float Width = 0.85f;
    [DataField] public float Strength = 0.3f;
    [DataField] public float SmallExpansion = 0.12f;
    [DataField] public float LargeExpansion = 0.22f;
    [DataField] public float Falloff = 0.24f;
}
