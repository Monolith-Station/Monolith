using Content.Client.CharacterInfo;
using Content.Client.UserInterface.Systems.Character.Controls;
using Content.Shared._Mono.Crocus;
using Content.Shared.Mobs.Systems;
using Robust.Client.Player;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Player;
using Robust.Shared.Timing;

namespace Content.Client._Mono.Crocus;

public sealed partial class CrocusObjectivesSystem : EntitySystem
{
    [Dependency] private IPlayerManager _player = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private MobStateSystem _mob = default!;
    [Dependency] private SharedTransformSystem _transform = default!;

    private static Color Tsf { get; } = Color.FromHex("#7ee1ed");
    private static Color Pdv { get; } = Color.FromHex("#ffa95b");
    private static Color Amber { get; } = Color.FromHex("#ffce79");
    private static Color Ready { get; } = Color.FromHex("#a2d987");

    private CharacterObjectiveControl? _group;
    private EntityUid _viewer;
    private bool _watching;
    private CrocusMissionUpdate? _mission;
    private CrocusReliefUpdate? _relief;
    private CrocusCivilianSitePrototype? _site;
    private CrocusObjectiveCard _primary = default!;
    private CrocusObjectiveCard _tsf = default!;
    private CrocusObjectiveCard _pdv = default!;
    private CrocusObjectiveCard _sirens = default!;
    private CrocusObjectiveCard _triage = default!;
    private CrocusObjectiveCard _pickup = default!;
    private int _remaining;
    private int _progress;
    private bool? _sheltered;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<CrocusObjectivesComponent, CharacterInfoSystem.GetCharacterInfoControlsEvent>(OnControls);
        SubscribeLocalEvent<LocalPlayerDetachedEvent>(_ => Reset());
        SubscribeNetworkEvent<CrocusMissionUpdate>(OnMission);
        SubscribeNetworkEvent<CrocusReliefUpdate>(OnRelief);
    }

    private void OnControls(Entity<CrocusObjectivesComponent> ent, ref CharacterInfoSystem.GetCharacterInfoControlsEvent args)
    {
        if (_player.LocalEntity != ent.Owner)
            return;

        _viewer = ent.Owner;
        _group ??= new CharacterObjectiveControl
        {
            Modulate = Color.White,
            Group = { Modulate = Color.White, HorizontalAlignment = Control.HAlignment.Center },
        };
        args.Controls.Add(_group);
    }

    private void Reset()
    {
        _group?.Orphan();
        _group = null;
        _watching = false;
        _mission = null;
        _relief = null;
        _site = null;
    }

    public override void FrameUpdate(float frameTime)
    {
        if (_group == null)
            return;

        var visible = _group.VisibleInTree;
        if (_watching != visible)
        {
            _watching = visible;
            if (_player.LocalEntity == _viewer && HasComp<CrocusObjectivesComponent>(_viewer))
                RaiseNetworkEvent(new CrocusWatchObjectives(GetNetEntity(_viewer), _watching));
        }

        if (!_watching)
            return;

        if (!HasComp<CrocusObjectivesComponent>(_viewer))
        {
            Reset();
            return;
        }

        if (_mission != null)
            UpdateMission(_mission, _timing.CurTime);
        else if (_relief != null && _site != null)
            UpdateRelief(_relief, _site, _timing.CurTime);
    }

    private void SetGroup(string title)
    {
        _group!.Group.Text = title;
        while (_group.ChildCount > 1)
            _group.RemoveChild(_group.ChildCount - 1);
    }

    private static CrocusObjectiveCard AddCard(Control parent)
    {
        var card = new CrocusObjectiveCard();
        parent.AddChild(card);
        return card;
    }

    private void OnMission(CrocusMissionUpdate msg)
    {
        if (!_watching || _group == null)
            return;

        _relief = null;
        if (msg.Site is not { } site)
        {
            _mission = null;
            SetGroup(string.Empty);
            return;
        }

        if (_mission == null)
        {
            SetGroup(Loc.GetString("character-info-objectives-label"));
            _primary = AddCard(_group);
            var scores = new BoxContainer();
            _group.AddChild(scores);
            _tsf = AddCard(scores);
            _pdv = AddCard(scores);
            _tsf.Set(Loc.GetString("crocus-stats-tsf"), null, Tsf);
            _pdv.Set(Loc.GetString("crocus-stats-pdv"), null, Pdv);
        }

        _mission = msg;
        _remaining = _progress = -1;
        var title = msg.Orders.Mission switch
        {
            CrocusMission.Radio => Loc.GetString("crocus-objective-radio"),
            CrocusMission.Occupation => Loc.GetString("crocus-objective-occupation"),
            CrocusMission.Nanites => Loc.GetString("crocus-objective-nanites"),
            CrocusMission.Blackout => Loc.GetString("crocus-objective-blackout"),
            CrocusMission.Demolition => Loc.GetString("crocus-objective-demolition", ("count", msg.Destroyed), ("total", msg.Targets)),
            _ => throw new ArgumentOutOfRangeException(),
        };
        _primary.Set(title, msg.Orders.Instructions(), Amber);
        _primary.SetLocation(Loc.GetString("crocus-objective-site", ("site", Loc.GetString(site)),
            ("x", msg.Position.X), ("y", msg.Position.Y)));
        if (msg.Orders.Mission is CrocusMission.Nanites or CrocusMission.Demolition)
        {
            _tsf.SetProgress(0, 0);
            _pdv.SetProgress(0, 0);
        }
        _tsf.SetValue(Loc.GetString("crocus-objective-score", ("points", msg.TsfScore)));
        _pdv.SetValue(Loc.GetString("crocus-objective-score", ("points", msg.PdvScore)));

        if (msg.Orders.Mission == CrocusMission.Nanites)
        {
            _primary.SetStatus(Loc.GetString("crocus-shipment", ("count", msg.Delivered), ("total", msg.Orders.ShipmentSize)), Amber);
            _primary.SetProgress(msg.Delivered, msg.Orders.ShipmentSize);
        }
        else if (msg.Control == CrocusControl.Contested)
            _primary.SetStatus(Loc.GetString("crocus-contested"), Amber);
        else if (msg.Control == CrocusControl.Neutral)
            _primary.SetStatus(Loc.GetString(msg.Orders.Mission == CrocusMission.Demolition ? "crocus-safe" : "crocus-neutral"), Color.LightGray);

        UpdateMission(msg, _timing.CurTime);
    }

    private void UpdateMission(CrocusMissionUpdate msg, TimeSpan now)
    {
        UpdateClock(_primary, msg.Deadline - now);
        if (msg.Orders.Mission == CrocusMission.Nanites)
            return;

        var tsf = msg.Control == CrocusControl.Tsf;
        var color = tsf ? Tsf : Pdv;
        var name = tsf ? "crocus-stats-tsf" : "crocus-stats-pdv";
        if (msg.Detonation is { } detonation)
        {
            var left = SecondsLeft(detonation - now);
            if (left == _progress)
                return;

            _progress = left;
            _primary.SetStatus(Loc.GetString("crocus-armed", ("team", Loc.GetString(name)), ("time", left)), color);
            _primary.SetProgress(msg.Orders.Fuse.TotalSeconds - left, msg.Orders.Fuse.TotalSeconds);
            return;
        }

        if (msg.Orders.Mission == CrocusMission.Demolition)
            return;

        var active = tsf || msg.Control == CrocusControl.Pdv;
        var ticks = active ? Math.Max(0, (int) Math.Floor((now - msg.NextCheck).TotalSeconds) + 1) : 0;
        if (ticks == _progress)
            return;

        _progress = ticks;
        var interval = msg.Orders.HoldInterval.TotalSeconds;
        _tsf.SetProgress(msg.TsfHold.TotalSeconds + (tsf ? ticks : 0), interval);
        _pdv.SetProgress(msg.PdvHold.TotalSeconds + (tsf ? 0 : ticks), interval);
        if (!active)
            return;

        var held = (tsf ? msg.TsfHold : msg.PdvHold).TotalSeconds + ticks;
        _primary.SetStatus(Loc.GetString("crocus-held", ("team", Loc.GetString(name)), ("time", Math.Max(0, interval - held))), color);
    }

    private void OnRelief(CrocusReliefUpdate msg)
    {
        if (!_watching || _group == null)
            return;

        _mission = null;
        if (_relief == null)
        {
            SetGroup(Loc.GetString("crocus-objective-relief"));
            _primary = AddCard(_group);
            _sirens = AddCard(_group);
            _triage = AddCard(_group);
            _pickup = AddCard(_group);
            _triage.Set(Loc.GetString("crocus-objective-triage"), Loc.GetString("crocus-objective-triage-orders"), Amber);
            _sheltered = null;
        }

        _relief = msg;
        _site = ProtoMan.Index(msg.Site);
        _remaining = _progress = -1;
        _primary.Set(Loc.GetString("crocus-objective-power"),
            Loc.GetString("crocus-objective-power-orders", ("minutes", _site.KeepPowered.TotalMinutes)), Amber);
        if (msg.PoweredSince == null)
        {
            _primary.SetValue(Loc.GetString(msg.Restored ? "crocus-civilian-outage" : "crocus-civilian-offline"), Pdv);
            _primary.SetProgress(0, 1);
        }

        var remaining = msg.Sirens switch
        {
            0 => Loc.GetString("crocus-objective-sirens-both"),
            1 => Loc.GetString(msg.ShelterSounded ? "crocus-objective-sirens-hospital" : "crocus-objective-sirens-shelter"),
            _ => null,
        };
        _sirens.Set(Loc.GetString("crocus-objective-sirens"), remaining, remaining == null ? Ready : Amber);
        _sirens.SetValue(Loc.GetString("crocus-objective-sirens-count", ("count", msg.Sirens)));
        _sirens.SetProgress(msg.Sirens, 2);
        _triage.SetValue(Loc.GetString("crocus-objective-admitted", ("count", msg.Patients)));
        UpdateRelief(msg, _site, _timing.CurTime);
    }

    private void UpdateRelief(CrocusReliefUpdate msg, CrocusCivilianSitePrototype site, TimeSpan now)
    {
        var left = msg.Ceasefire - now;
        if (SecondsLeft(left) != _remaining)
        {
            UpdateClock(_pickup, left);
            var sheltered = Transform(_viewer).MapUid == GetEntity(msg.Ground) && _mob.IsAlive(_viewer) &&
                site.Shelter.Contains(_transform.GetWorldPosition(_viewer));
            if (sheltered != _sheltered)
            {
                _sheltered = sheltered;
                _pickup.Set(Loc.GetString("crocus-objective-pickup"),
                    Loc.GetString(sheltered ? "crocus-objective-sheltered" : "crocus-objective-pickup-orders"), sheltered ? Ready : Amber);
            }
        }

        if (msg.PoweredSince is not { } start)
            return;

        var uptime = (int) Math.Clamp((now - start).TotalSeconds, 0, site.KeepPowered.TotalSeconds);
        if (_progress == uptime)
            return;

        _progress = uptime;
        var ready = uptime >= site.KeepPowered.TotalSeconds;
        _primary.SetValue(ready ? Loc.GetString("crocus-civilian-operational") :
            Loc.GetString("crocus-objective-uptime", ("time", Clock(uptime)), ("total", Clock((int) site.KeepPowered.TotalSeconds))),
            ready ? Ready : Color.White);
        _primary.SetProgress(uptime, site.KeepPowered.TotalSeconds);
    }

    private void UpdateClock(CrocusObjectiveCard card, TimeSpan time)
    {
        var left = SecondsLeft(time);
        if (_remaining == left)
            return;

        _remaining = left;
        card.SetValue(Loc.GetString("crocus-objective-time", ("time", Clock(left))));
    }

    private static int SecondsLeft(TimeSpan time) => Math.Max(0, (int) Math.Ceiling(time.TotalSeconds));
    private static string Clock(int seconds) => $"{seconds / 60}:{seconds % 60:00}";
}
