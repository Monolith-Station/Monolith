using System.Numerics;
using Content.Server.Radio.EntitySystems;
using Content.Shared._Mono.Body;
using Content.Shared.Actions;
using Content.Shared.ActionBlocker;
using Robust.Shared.Player;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Inventory;
using Content.Shared.Item.ItemToggle;
using Content.Shared.Popups;
using Content.Shared.ProximityDetection.Systems;
using Content.Shared.Radio;
using Content.Shared.Radio.Components;
using Content.Shared.Verbs;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Server._Mono.Body;

public sealed partial class TacticalLinkSystem : EntitySystem
{
    [Dependency] private ActionBlockerSystem _blocker = default!;
    [Dependency] private SharedActionsSystem _actions = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private SharedHandsSystem _hands = default!;
    [Dependency] private InventorySystem _inventory = default!;
    [Dependency] private ProximityDetectionSystem _proximity = default!;
    [Dependency] private ItemToggleSystem _toggle = default!;
    [Dependency] private RadioSystem _radio = default!;
    [Dependency] private SharedPopupSystem _popup = default!;
    [Dependency] private IGameTiming _clock = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;

    public override void Initialize()
    {
        SubscribeLocalEvent<TacticalLinkComponent, MapInitEvent>(OnInit);
        SubscribeLocalEvent<TacticalLinkComponent, ComponentShutdown>(OnShutdown);
        SubscribeLocalEvent<TacticalLinkComponent, GetItemActionsEvent>(OnEquip);
        SubscribeLocalEvent<TacticalLinkComponent, TacticalPingEvent>(OnPing);
        SubscribeLocalEvent<TacticalLinkComponent, TacticalSettingsEvent>(OnSettings);
        SubscribeNetworkEvent<SetTacticalSettingsEvent>(OnConfigure);
        SubscribeLocalEvent<HeadsetComponent, GetVerbsEvent<Verb>>(OnChannels);
        SubscribeLocalEvent<MotionTrailComponent, GetVerbsEvent<Verb>>(OnShareContact);
    }

    private void OnInit(Entity<TacticalLinkComponent> ent, ref MapInitEvent args)
    {
        if (!ent.Comp.Advanced)
            return;
        SetHeadsetAction(ent, false);
        _actions.AddAction(ent, ref ent.Comp.ActionId, ent.Comp.Action);
        if (ent.Comp.SettingsAction is { } settings)
            _actions.AddAction(ent, ref ent.Comp.SettingsId, settings);
    }

    private void OnShutdown(Entity<TacticalLinkComponent> ent, ref ComponentShutdown args)
    {
        _actions.RemoveAction(ent.Comp.ActionId);
        _actions.RemoveAction(ent.Comp.SettingsId);
        if (ent.Comp.Advanced && !TerminatingOrDeleted(ent))
            SetHeadsetAction(ent, true);
    }

    private void SetHeadsetAction(EntityUid user, bool enabled)
    {
        if (!_inventory.TryGetSlotEntity(user, "ears", out var headset) || TerminatingOrDeleted(headset.Value) ||
            !TryComp<TacticalLinkComponent>(headset, out var link) || link.Advanced)
            return;

        link.Configuring = false;
        if (enabled)
            _actions.AddAction(user, ref link.ActionId, link.Action, headset.Value);
        else
            _actions.RemoveAction(link.ActionId);
    }

    private EncryptionKeyHolderComponent? Keys(EntityUid user) =>
        TryComp<WearingHeadsetComponent>(user, out var worn) ? CompOrNull<EncryptionKeyHolderComponent>(worn.Headset) : null;

    private void OnSettings(Entity<TacticalLinkComponent> ent, ref TacticalSettingsEvent args)
    {
        if (args.Handled || !ent.Comp.Advanced || args.Performer != ent.Owner ||
            !TryComp<ActorComponent>(ent, out var actor) || ent.Comp.HandheldChannel is not { } handheld)
            return;
        var keys = Keys(ent);
        ent.Comp.Configuring = true;
        args.Handled = true;
        RaiseNetworkEvent(new OpenTacticalSettingsEvent(keys == null ? [] : [.. keys.Channels], ent.Comp.Channel ?? keys?.DefaultChannel,
            ent.Comp.Frequency, _prototypes.Index(handheld).Frequency, ent.Comp.Mark) { Marks = ent.Comp.Marks }, actor.PlayerSession);
    }

    private void OnConfigure(SetTacticalSettingsEvent msg, EntitySessionEventArgs args)
    {
        if (args.SenderSession.AttachedEntity is not { } user || !_blocker.CanInteract(user, user))
            return;
        if (!TryComp<TacticalLinkComponent>(user, out var link) &&
            (!TryComp<WearingHeadsetComponent>(user, out var worn) || !TryComp(worn.Headset, out link)))
            return;
        if (!link.Configuring || !link.Advanced && (msg.Frequency != null || msg.Mark != TacticalMark.Position))
            return;
        link.Configuring = false;
        if (msg.Mark == TacticalMark.Contact || Array.IndexOf(link.Marks, msg.Mark) < 0)
            return;
        string network;
        if (msg.Frequency is { } frequency)
        {
            if (frequency is < 1000 or > 3000 || msg.Channel != null || link.HandheldChannel == null)
                return;
            network = Loc.GetString("mmc-shirase-frequency", ("frequency", frequency.ToString()));
        }
        else
        {
            if (msg.Channel == null || Keys(user)?.Channels.Contains(msg.Channel) != true ||
                !_prototypes.TryIndex<RadioChannelPrototype>(msg.Channel, out var channel))
            {
                _popup.PopupEntity(Loc.GetString("mmc-ping-no-channel"), user, user);
                return;
            }
            network = channel.LocalizedName;
        }
        link.Channel = msg.Channel;
        link.Frequency = msg.Frequency;
        link.Mark = msg.Mark;
        _popup.PopupEntity(Loc.GetString("mmc-shirase-set", ("network", network),
            ("mark", Loc.GetString($"mmc-mark-{msg.Mark.ToString().ToLowerInvariant()}"))), user, user);
    }

    private void OnEquip(Entity<TacticalLinkComponent> ent, ref GetItemActionsEvent args)
    {
        if (args.SlotFlags == SlotFlags.EARS && !HasComp<TacticalLinkComponent>(args.User))
            args.AddAction(ref ent.Comp.ActionId, ent.Comp.Action);
    }

    private void OnChannels(Entity<HeadsetComponent> ent, ref GetVerbsEvent<Verb> args)
    {
        var user = args.User;
        if (!args.CanAccess || !args.CanInteract || !TryComp<WearingHeadsetComponent>(user, out var worn) ||
            worn.Headset != ent.Owner || !TryComp<EncryptionKeyHolderComponent>(ent, out var keys) ||
            !TryComp<TacticalLinkComponent>(user, out var link) && !TryComp(ent, out link))
            return;
        if (keys.Channels.Count == 0 || !TryComp<ActorComponent>(user, out var actor))
            return;
        args.Verbs.Add(new Verb
        {
            Text = Loc.GetString("mmc-shirase-network"),
            Act = () =>
            {
                link.Configuring = true;
                RaiseNetworkEvent(new OpenTacticalSettingsEvent([.. keys.Channels], link.Channel ?? keys.DefaultChannel,
                    link.Frequency, link.HandheldChannel is { } handheld ? _prototypes.Index(handheld).Frequency : 0,
                    link.Mark) { NetworkOnly = true }, actor.PlayerSession);
            },
        });
    }

    private void OnShareContact(Entity<MotionTrailComponent> ent, ref GetVerbsEvent<Verb> args)
    {
        var user = args.User;
        if (!args.CanInteract || !args.CanAccess || !HasComp<TacticalLinkComponent>(user) || !_hands.IsHolding(user, ent.Owner))
            return;
        args.Verbs.Add(new Verb
        {
            Text = Loc.GetString("mmc-ping-contact"),
            Act = () =>
            {
                if (!_hands.IsHolding(user, ent.Owner) || !_toggle.IsActivated(ent.Owner) ||
                    !TryComp<TacticalLinkComponent>(user, out var link) || _proximity.GetTarget(ent) is not { } target || !Exists(target))
                {
                    _popup.PopupEntity(Loc.GetString("mmc-ping-no-contact"), user, user);
                    return;
                }
                var position = _transform.GetMapCoordinates(target);
                var step = ent.Comp.Resolution;
                var rounded = new Vector2(MathF.Round(position.X / step), MathF.Round(position.Y / step)) * step;
                Send(user, link, new MapCoordinates(rounded, position.MapId), true);
            },
        });
    }

    private void OnPing(Entity<TacticalLinkComponent> ent, ref TacticalPingEvent args)
    {
        if (!args.Handled && _transform.IsValid(args.Target))
            args.Handled = Send(args.Performer, ent.Comp, _transform.ToMapCoordinates(args.Target), false);
    }

    private bool Send(EntityUid user, TacticalLinkComponent link, MapCoordinates point, bool contact)
    {
        var now = _clock.CurTime;
        if (now - link.LastPing < TimeSpan.FromSeconds(0.35) || Transform(user).MapID != point.MapId)
            return false;
        EntityUid source;
        RadioChannelPrototype proto;
        if (link.Advanced && link.Frequency != null && link.HandheldChannel is { } handheld)
        {
            source = user;
            proto = _prototypes.Index(handheld);
        }
        else if (TryComp<WearingHeadsetComponent>(user, out var worn) &&
            TryComp<HeadsetComponent>(worn.Headset, out var headset) && headset.Enabled &&
            TryComp<EncryptionKeyHolderComponent>(worn.Headset, out var keys) &&
            (link.Channel ?? keys.DefaultChannel) is { } channel && keys.Channels.Contains(channel) &&
            _prototypes.TryIndex<RadioChannelPrototype>(channel, out var selected))
        {
            source = worn.Headset;
            proto = selected;
        }
        else
        {
            _popup.PopupEntity(Loc.GetString("mmc-ping-no-channel"), user, user);
            return false;
        }
        var mark = contact ? TacticalMark.Contact : link.Mark;
        if (mark == TacticalMark.Position && link.Advanced && link.LastPing != default && now - link.LastPing < TimeSpan.FromSeconds(1) &&
            Vector2.DistanceSquared(link.LastPosition.Position, point.Position) < 1)
            mark = TacticalMark.Danger;
        var anchor = _transform.ToCoordinates(point);
        var marker = new TacticalMarkerEvent(point, GetNetCoordinates(anchor), link.Lifetime, mark, GetNetEntity(user));
        link.LastPing = now;
        link.LastPosition = point;
        if (!_radio.SendMarker(user, source, proto, marker, link.Frequency))
            _popup.PopupEntity(Loc.GetString("mmc-ping-no-signal"), user, user);
        return true;
    }
}
