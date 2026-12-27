using Content.Shared.Chemistry.Reagent;
using Content.Shared.FixedPoint;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Clothing;

[RegisterComponent]
public sealed partial class ClothingStainSourceComponent : Component
{
    /// <summary>
    /// Torso slots from outer to inner (in order) for staining
    /// </summary>
    [DataField(required: true)]
    public string[] Slots = default!;

    /// <summary>
    /// Exposed gear outside the layered torso slots.
    /// </summary>
    [DataField]
    public string[] GearSlots = [];

    /// <summary>
    /// Time for fresh pigment to fade from a garment.
    /// </summary>
    [DataField(required: true)]
    public TimeSpan StainLifetime;

    /// <summary>
    /// Amount of wearer's blood needed to fully stain a layer
    /// </summary>
    [DataField(required: true)]
    public FixedPoint2 FullBloodVolume;

    /// <summary>
    /// Amount of stain left between spills
    /// </summary>
    public int BloodStainRemainder;

    /// <summary>
    /// The slot thats in contact with the floor and gets stained in puddles and stuff
    /// </summary>
    [DataField(required: true)]
    public string FootwearSlot = default!;

    /// <summary>
    /// Stuff thats in contact with the floor when prone/knocked down
    /// </summary>
    [DataField]
    public string[] ProneSlots = [];

    /// <summary>
    /// Amount added to the footwear clothing per puddle
    /// </summary>
    [DataField(required: true)]
    public byte StepAmount;

    /// <summary>
    /// Amount added to the footwear clothing per puddle when knocked down
    /// </summary>
    [DataField(required: true)]
    public byte ProneAmount;

    /// <summary>
    /// Amount added by splashes
    /// </summary>
    [DataField(required: true)]
    public byte SplashAmount;

    /// <summary>
    /// Volume in units at which an undiluted liquid applies the full contact amount.
    /// </summary>
    [DataField(required: true)]
    public float FullExposureVolume;

    /// <summary>
    /// Specific pigment strenghts per reagent, defaults for 1 so just use this if you want certain stuff to stain stronger or not at all
    /// </summary>
    [DataField]
    public Dictionary<ProtoId<ReagentPrototype>, float> ReagentStrengths = new();
}
