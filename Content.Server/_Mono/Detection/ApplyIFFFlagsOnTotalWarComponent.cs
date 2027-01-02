using Content.Server.GameTicking.Presets;
using Content.Shared.Shuttles.Components;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Detection;

/// <summary>
/// Changes the IFF flags of this grid when total war is declared.
/// This is reversed if total war is rescinded.
/// </summary>
[RegisterComponent]
public sealed partial class ApplyIFFFlagsOnTotalWarComponent : Component
{
    [DataField(required: true)]
    public IFFFlags AddFlags;

    [DataField(required: true)]
    public IFFFlags RemoveFlags;

    /// <summary>
    /// Specifies the flags to add on reversal, since all of RemoveFlags may not be desirable.
    /// </summary>
    [DataField(required: true)]
    public IFFFlags ReverseAddFlags;

    /// <summary>
    /// If this list contains at least one preset, this will only take place if the current preset is one of these.
    /// </summary>
    [DataField]
    public List<ProtoId<GamePresetPrototype>> RequiredPresets = new();

}