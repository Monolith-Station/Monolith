using Content.Shared.ActionBlocker;
using Content.Shared.Interaction;
using Content.Shared.Verbs;
using Robust.Shared.Network;
using Robust.Shared.Player;
using Robust.Shared.Serialization;

namespace Content.Shared._Mono.Engineering;

[Serializable, NetSerializable]
public enum MieyoMode : byte
{
    Single,
    Line,
    Perimeter,
    Fill,
    Horizontal,
    Vertical,
    Seal,
    Add,
    Undo,
    Start,
    Cancel,
    Direct,
    Spread,
    Coat,
    Blood,
    Oxygen,
    Chemicals,
    Disconnect,
}

[Serializable, NetSerializable]
public sealed class OpenMieyoModesEvent(NetEntity source, MieyoMode[] options, MieyoMode? active) : EntityEventArgs
{
    public NetEntity Source = source;
    public MieyoMode[] Options = options;
    public MieyoMode? Active = active;
}

[Serializable, NetSerializable]
public sealed class SelectMieyoModeEvent(NetEntity source, MieyoMode mode) : EntityEventArgs
{
    public NetEntity Source = source;
    public MieyoMode Mode = mode;
}

[ByRefEvent]
public record struct MieyoModesEvent(EntityUid User, List<MieyoMode> Options, MieyoMode? Active = null);

[ByRefEvent]
public record struct MieyoSelectedEvent(EntityUid User, MieyoMode Mode);

public sealed partial class MieyoModeSystem : EntitySystem
{
    [Dependency] private INetManager _net = default!;
    [Dependency] private SharedInteractionSystem _interaction = default!;
    [Dependency] private ActionBlockerSystem _blocker = default!;

    public override void Initialize()
    {
        if (_net.IsClient)
            return;
        SubscribeLocalEvent<WorkPlannerComponent, GetVerbsEvent<AlternativeVerb>>(OnVerb);
        SubscribeLocalEvent<NaniteTreatmentComponent, GetVerbsEvent<AlternativeVerb>>(OnVerb);
        SubscribeNetworkEvent<SelectMieyoModeEvent>(OnSelected);
    }

    private void OnVerb<T>(Entity<T> ent, ref GetVerbsEvent<AlternativeVerb> args) where T : Component
    {
        var user = args.User;
        if (!args.CanAccess || !args.CanInteract || !_interaction.TryGetUsedEntity(user, out var used) || used != ent.Owner)
            return;
        args.Verbs.Add(new AlternativeVerb
        {
            Text = Loc.GetString("mmc-mode-select"),
            Priority = 10,
            Act = () => Open(user, ent.Owner),
        });
    }

    public void Open(EntityUid user, EntityUid source)
    {
        if (!TryComp<ActorComponent>(user, out var actor))
            return;
        var menu = new MieyoModesEvent(user, new());
        RaiseLocalEvent(source, ref menu);
        if (menu.Options.Count != 0)
            RaiseNetworkEvent(new OpenMieyoModesEvent(GetNetEntity(source), [.. menu.Options], menu.Active), actor.PlayerSession);
    }

    private void OnSelected(SelectMieyoModeEvent msg, EntitySessionEventArgs args)
    {
        if (args.SenderSession.AttachedEntity is not { } user || !TryGetEntity(msg.Source, out var source) ||
            !_blocker.CanInteract(user, source.Value) || source != user &&
            (!_interaction.TryGetUsedEntity(user, out var held) || held != source))
            return;
        var menu = new MieyoModesEvent(user, new());
        RaiseLocalEvent(source.Value, ref menu);
        if (menu.Active == msg.Mode || !menu.Options.Contains(msg.Mode))
            return;
        var choice = new MieyoSelectedEvent(user, msg.Mode);
        RaiseLocalEvent(source.Value, ref choice);
    }
}
