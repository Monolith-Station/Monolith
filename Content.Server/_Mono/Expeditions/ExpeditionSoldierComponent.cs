using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Expeditions;

[RegisterComponent]
public sealed partial class ExpeditionSoldierComponent : Component
{
    [DataField(required: true)]
    public EntProtoId Magazine;

    [DataField(required: true)]
    public TimeSpan ReloadTime;

    [DataField(required: true)]
    public TimeSpan CalloutInterval;

    public EntityUid ReloadGun;
    public EntityUid ReloadMagazine;
    public TimeSpan ReloadEnd;
    public ExpeditionSquad? Squad;
}

public sealed class ExpeditionSquad
{
    public TimeSpan NextCallout;
}
