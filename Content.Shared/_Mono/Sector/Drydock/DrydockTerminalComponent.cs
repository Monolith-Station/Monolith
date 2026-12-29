using Content.Shared.Containers.ItemSlots;
using Content.Shared.Stacks;
using Robust.Shared.Audio;
using Robust.Shared.Prototypes;
using Robust.Shared.GameStates;

namespace Content.Shared._Mono.Sector.Drydock;

[RegisterComponent, NetworkedComponent]
public sealed partial class DrydockTerminalComponent : Component
{
    public const string TargetIdSlotId = "DrydockConsole-targetId";

    [DataField]
    public ItemSlot TargetIdSlot = new();

    [DataField]
    public int CompanyLockCost;

    [DataField]
    public int SelfDestructCost;

    [DataField]
    public int BreakLockCost;

    [DataField]
    public int ReactorRefitPartsCost;

    [DataField]
    public Dictionary<ProtoId<StackPrototype>, int> BreakLockMaterials = new();

    [DataField("soundError")]
    public SoundSpecifier ErrorSound =
        new SoundPathSpecifier("/Audio/Effects/Cargo/buzz_sigh.ogg");

    [DataField("soundConfirm")]
    public SoundSpecifier ConfirmSound =
        new SoundPathSpecifier("/Audio/Effects/Cargo/ping.ogg");
}
