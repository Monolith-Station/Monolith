using Content.Server.GameTicking.Presets;
using Content.Shared.Shuttles.Components;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Detection;

/// <summary>
/// Changes the IFF flags of this grid when a player spawns on it.
/// </summary>
[RegisterComponent]
public sealed partial class ApplyIFFFlagsOnFirstSpawnComponent : Component
{
    [DataField(required: true)]
    public IFFFlags AddFlags;

    [DataField(required: true)]
    public IFFFlags RemoveFlags;

    /// <summary>
    /// Does this happen even if total war happened beforehand? (Set to false for PDV mothership)
    /// </summary>
    [DataField]
    public bool ApplyOnTotalWar = true;

    /// <summary>
    /// If this list is not empty, total war is only considered to affect this grid during these specific presets.
    /// </summary>
    [DataField]
    public List<ProtoId<GamePresetPrototype>> TotalWarPresets = new();

    public bool Triggered = false;
}