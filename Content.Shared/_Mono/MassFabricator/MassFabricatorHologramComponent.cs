using Robust.Shared.GameStates;
using Robust.Shared.Prototypes;

namespace Content.Shared._Mono.MassFabricator;

[RegisterComponent, NetworkedComponent, AutoGenerateComponentPause, AutoGenerateComponentState(raiseAfterAutoHandleState: true)]
public sealed partial class MassFabricatorHologramComponent : Component
{
    public const float FadeSeconds = 1.2f;

    [DataField, AutoNetworkedField]
    public ProtoId<MassFabricatorBlueprintPrototype> Blueprint = default!;

    [AutoNetworkedField]
    public EntityUid Fabricator;

    [DataField, AutoNetworkedField]
    public MassFabricatorBlueprintKind Kind;

    [DataField, AutoNetworkedField]
    public string Target = string.Empty;

    [AutoNetworkedField]
    public MassFabricatorPrintState PrintState;

    [AutoNetworkedField, AutoPausedField]
    public TimeSpan PrintStarted;

    [AutoNetworkedField]
    public TimeSpan PrintDuration;

    public TimeSpan PrintEnds => PrintStarted + PrintDuration;
    public TimeSpan FadeEnds => PrintEnds + TimeSpan.FromSeconds(FadeSeconds);

    [AutoNetworkedField]
    public Dictionary<string, int> ReservedMaterials = new();

    [AutoNetworkedField]
    public EntityUid? Printer;

    [AutoNetworkedField]
    public int SupportStrength = -1;

    [AutoNetworkedField]
    public bool SupportPending;

    [AutoNetworkedField]
    public bool LoadReleased;

    [AutoNetworkedField]
    public EntityUid? BuildGrid;

    [AutoNetworkedField]
    public Vector2i Cell;

    [AutoNetworkedField]
    public Vector2i? SupportCell;

    [AutoNetworkedField]
    public bool Unsupported;

    [AutoNetworkedField]
    public bool PrintBlocked;

    [AutoNetworkedField]
    public bool NoWaveStart;

    public int? PreFlashDrawDepth;
}
