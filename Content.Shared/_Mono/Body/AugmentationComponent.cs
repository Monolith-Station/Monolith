using Content.Shared.Body.Part;
using Content.Shared.Damage;
using Robust.Shared.GameStates;

namespace Content.Shared._Mono.Body;

[RegisterComponent, NetworkedComponent]
public sealed partial class AugmentationComponent : Component
{
    /// <summary>The body part that can accept this supplementary organ.</summary>
    [DataField(required: true)]
    public BodyPartType Part;

    /// <summary>Restricts a paired implant to the matching limb.</summary>
    [DataField] public BodyPartSymmetry? Symmetry;

    public bool Fits(BodyPartComponent part) => Part == part.PartType && (Symmetry == null || Symmetry == part.Symmetry);
}

[RegisterComponent, NetworkedComponent]
public sealed partial class LeftForearmAugmentComponent : Component;

[RegisterComponent, NetworkedComponent]
public sealed partial class RightForearmAugmentComponent : Component;

[RegisterComponent, NetworkedComponent]
public sealed partial class SubdermalAugmentComponent : Component;

[RegisterComponent]
public sealed partial class DermalArmorComponent : Component
{
    /// <summary>Protection and vulnerabilities supplied by the implanted plates.</summary>
    [DataField(required: true)] public DamageModifierSet Modifiers = default!;
}

[RegisterComponent, NetworkedComponent]
public sealed partial class MusculoskeletalAugmentComponent : Component;

[RegisterComponent, NetworkedComponent]
public sealed partial class ThoracicAugmentComponent : Component;

[RegisterComponent, NetworkedComponent]
public sealed partial class NeuralAugmentComponent : Component;
