using Content.Server.Body.Components;
using Content.Server.Body.Systems;
using Content.Shared._Mono.Body;
using Content.Shared._Mono.Engineering;
using Content.Shared.ActionBlocker;
using Content.Shared.Actions;
using Content.Shared.Damage;
using Content.Shared.FixedPoint;
using Robust.Shared.Audio;
using Robust.Shared.Audio.Systems;
using Content.Shared.Interaction;
using Content.Shared.Popups;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Server._Mono.Body;

[RegisterComponent]
public sealed partial class CirculatoryLinkComponent : Component
{
    [DataField(required: true)] public SoundSpecifier ConnectSound = default!;
    [DataField(required: true)] public SoundSpecifier DisconnectSound = default!;
    [DataField(required: true)] public SoundSpecifier SelectorSound = default!;
    [DataField(required: true)] public EntProtoId LinkAction;
    [DataField(required: true)] public EntProtoId ModeAction;
    [DataField(required: true)] public FixedPoint2 BloodRate;
    [DataField(required: true)] public FixedPoint2 OxygenRate;
    [DataField(required: true)] public FixedPoint2 ChemicalRate;
    [DataField(required: true)] public float DonorReserve;
    [DataField(required: true)] public float Range;
    [DataField(required: true)] public TimeSpan Interval;
    public CirculatoryMode Mode;
    public bool Configuring;
    public EntityUid? LinkId;
    public EntityUid? ModeId;
    public EntityUid? Recipient;
    public TimeSpan NextTick;
}

public sealed partial class CirculatoryLinkSystem : EntitySystem
{
    [Dependency] private MieyoModeSystem _modes = default!;
    [Dependency] private SharedAudioSystem _audio = default!;
    [Dependency] private SharedActionsSystem _actions = default!;
    [Dependency] private IGameTiming _clock = default!;
    [Dependency] private BloodstreamSystem _blood = default!;
    [Dependency] private SharedInteractionSystem _interaction = default!;
    [Dependency] private ActionBlockerSystem _blocker = default!;
    [Dependency] private DamageableSystem _damage = default!;
    [Dependency] private SharedPopupSystem _popup = default!;

    public override void Initialize()
    {
        SubscribeLocalEvent<CirculatoryLinkComponent, MapInitEvent>(OnInit);
        SubscribeLocalEvent<CirculatoryLinkComponent, ComponentShutdown>(OnShutdown);
        SubscribeLocalEvent<CirculatoryLinkComponent, CirculatoryLinkEvent>(OnLink);
        SubscribeLocalEvent<CirculatoryLinkComponent, CycleCirculatoryModeEvent>(OnMode);
        SubscribeLocalEvent<CirculatoryLinkComponent, MieyoModesEvent>(OnModes);
        SubscribeLocalEvent<CirculatoryLinkComponent, MieyoSelectedEvent>(OnSelected);
    }

    private void OnInit(Entity<CirculatoryLinkComponent> ent, ref MapInitEvent args)
    {
        _actions.AddAction(ent, ref ent.Comp.LinkId, ent.Comp.LinkAction);
        _actions.AddAction(ent, ref ent.Comp.ModeId, ent.Comp.ModeAction);
    }

    private void OnShutdown(Entity<CirculatoryLinkComponent> ent, ref ComponentShutdown args)
    {
        if (!TerminatingOrDeleted(ent.Owner))
            RemCompDeferred<CirculatoryFlowComponent>(ent);
        _actions.RemoveAction(ent.Comp.LinkId);
        _actions.RemoveAction(ent.Comp.ModeId);
    }

    private void OnMode(Entity<CirculatoryLinkComponent> ent, ref CycleCirculatoryModeEvent args)
    {
        if (args.Handled)
            return;
        args.Handled = true;
        ent.Comp.Configuring = true;
        _audio.PlayPvs(ent.Comp.SelectorSound, ent.Owner);
        _modes.Open(ent.Owner, ent.Owner);
    }

    private void OnModes(Entity<CirculatoryLinkComponent> ent, ref MieyoModesEvent args)
    {
        if (!ent.Comp.Configuring || args.User != ent.Owner)
            return;
        args.Options.AddRange([MieyoMode.Blood, MieyoMode.Oxygen, MieyoMode.Chemicals]);
        if (ent.Comp.Recipient != null)
            args.Options.Add(MieyoMode.Disconnect);
        args.Active = ent.Comp.Mode switch
        {
            CirculatoryMode.Blood => MieyoMode.Blood,
            CirculatoryMode.Oxygen => MieyoMode.Oxygen,
            _ => MieyoMode.Chemicals,
        };
    }

    private void OnSelected(Entity<CirculatoryLinkComponent> ent, ref MieyoSelectedEvent args)
    {
        ent.Comp.Configuring = false;
        if (args.Mode == MieyoMode.Disconnect)
        {
            Stop(ent);
            return;
        }
        ent.Comp.Mode = args.Mode switch
        {
            MieyoMode.Oxygen => CirculatoryMode.Oxygen,
            MieyoMode.Chemicals => CirculatoryMode.Perfusion,
            _ => CirculatoryMode.Blood,
        };
        if (TryComp<CirculatoryFlowComponent>(ent, out var flow) && flow.Mode != ent.Comp.Mode)
        {
            flow.Mode = ent.Comp.Mode;
            flow.Transferring = false;
            Dirty(ent.Owner, flow);
        }
        _popup.PopupEntity(Loc.GetString(ent.Comp.Mode switch
        {
            CirculatoryMode.Blood => "mmc-link-blood",
            CirculatoryMode.Oxygen => "mmc-link-oxygen",
            _ => "mmc-link-perfusion",
        }), ent, ent);
    }

    private void OnLink(Entity<CirculatoryLinkComponent> ent, ref CirculatoryLinkEvent args)
    {
        if (args.Handled || args.Target == ent.Owner || !HasComp<BloodstreamComponent>(args.Target))
            return;
        args.Handled = true;
        if (ent.Comp.Recipient != null)
        {
            Stop(ent);
            return;
        }
        ent.Comp.Recipient = args.Target;
        _audio.PlayPvs(ent.Comp.ConnectSound, ent.Owner);
        var flow = EnsureComp<CirculatoryFlowComponent>(ent);
        flow.Recipient = args.Target;
        flow.Mode = ent.Comp.Mode;
        Dirty(ent.Owner, flow);
        ent.Comp.NextTick = _clock.CurTime + ent.Comp.Interval;
        _actions.SetToggled(ent.Comp.LinkId, true);
        _popup.PopupEntity(Loc.GetString("mmc-link-start", ("donor", ent.Owner), ("patient", args.Target)), args.Target);
    }

    private void Stop(Entity<CirculatoryLinkComponent> ent)
    {
        ent.Comp.Recipient = null;
        RemComp<CirculatoryFlowComponent>(ent);
        _audio.PlayPvs(ent.Comp.DisconnectSound, ent.Owner);
        _actions.SetToggled(ent.Comp.LinkId, false);
        _popup.PopupEntity(Loc.GetString("mmc-link-stop"), ent, ent);
    }

    private bool CanMaintain(EntityUid donor, EntityUid patient, CirculatoryLinkComponent link) =>
        HasComp<BloodstreamComponent>(patient) && HasComp<BloodstreamComponent>(donor) &&
        _blocker.CanInteract(donor, patient) && _interaction.InRangeUnobstructed(donor, patient, link.Range);

    public bool IsPerfused(EntityUid patient)
    {
        var query = EntityQueryEnumerator<CirculatoryFlowComponent, CirculatoryLinkComponent>();
        while (query.MoveNext(out var donor, out var flow, out var link))
        {
            if (flow.Recipient == patient && link.Mode == CirculatoryMode.Perfusion && CanMaintain(donor, patient, link))
                return true;
        }
        return false;
    }

    public override void Update(float frameTime)
    {
        var query = EntityQueryEnumerator<CirculatoryLinkComponent>();
        while (query.MoveNext(out var uid, out var comp))
        {
            if (comp.Recipient is not { } target || comp.NextTick > _clock.CurTime)
                continue;
            comp.NextTick = _clock.CurTime + comp.Interval;
            if (!CanMaintain(uid, target, comp) || !TryComp<CirculatoryFlowComponent>(uid, out var flow))
            {
                Stop((uid, comp));
                continue;
            }

            var transferring = Transfer(uid, target, comp);
            if (flow.Transferring == transferring)
                continue;
            flow.Transferring = transferring;
            Dirty(uid, flow);
        }
    }

    private bool Transfer(EntityUid uid, EntityUid target, CirculatoryLinkComponent comp)
    {
        if (comp.Mode != CirculatoryMode.Oxygen)
            return _blood.TransferCirculatoryFluid(uid, target, comp);
        var healing = new DamageSpecifier();
        healing.DamageDict["Asphyxiation"] = -comp.OxygenRate;
        var delta = _damage.TryChangeDamage(target, healing, ignoreResistances: true, ignoreGlobalModifiers: true);
        if (delta == null || delta.GetTotal() >= 0)
            return false;
        _damage.TryChangeDamage(uid, -delta, ignoreResistances: true, ignoreGlobalModifiers: true);
        return true;
    }
}
