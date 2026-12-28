using Content.Shared._Mono.Crocus;
using Robust.Shared.Audio;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Crocus;

[RegisterComponent]
public sealed partial class CrocusCivilianComponent : Component
{
    [DataField] public ProtoId<CrocusCivilianSitePrototype> Site = "Jianghui";

    public EntityUid? Map;
    public EntityUid ShelterSiren;
    public bool Restored;
    public TimeSpan? PoweredSince;
    public int SirensSounded;
    public bool ShelterSounded;
    public HashSet<EntityUid> Viewers = new();
    public HashSet<EntityUid> Patients = new();
}

[RegisterComponent]
public sealed partial class CrocusEvacSirenComponent : Component
{
    [DataField(required: true)] public SoundSpecifier Sound = default!;

    public EntityUid Rule;
    public bool Sounded;
}

[RegisterComponent]
public sealed partial class CrocusTriageComponent : Component
{
    public EntityUid Rule;
    public EntityUid? Rescuer;
}
