using Content.Shared._Mono.PowerTransmission;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Shared.Map;

namespace Content.Client._Mono.PowerTransmission;

public sealed class PowerTransmissionLaserSystem : SharedPowerTransmissionLaserSystem
{
    [Dependency] private SpriteSystem _sprites = default!;
    [Dependency] private SharedUserInterfaceSystem _ui = default!;
    [Dependency] private IOverlayManager _overlays = default!;

    public override void Initialize()
    {
        base.Initialize();
        _overlays.AddOverlay(new PowerTransmissionBeamOverlay());
        SubscribeLocalEvent<PowerTransmissionLaserComponent, ComponentStartup>(OnStartup);
        SubscribeLocalEvent<PowerTransmissionLaserComponent, ComponentShutdown>(OnShutdown);
        Subs.BuiEvents<PowerTransmissionConsoleComponent>(PowerTransmissionUiKey.Key, subs =>
        {
            subs.Event<SetPowerBeamMessage>(PredictBeam);
            subs.Event<TurnLaserMessage>(PredictTurn);
        });
    }

    private void OnStartup(Entity<PowerTransmissionLaserComponent> ent, ref ComponentStartup args)
    {
        // Placement previews only draw the root sprite.
        if (IsClientSide(ent.Owner) || !TryComp<SpriteComponent>(ent, out var sprite) ||
            !_sprites.TryGetLayer((ent.Owner, sprite), "ptlHousing", out var layer, false))
            return;

        // WorldSpaceEntities overlays draw before sprites at the same depth.
        var uid = SpawnAttachedTo(null, new EntityCoordinates(ent.Owner, 0f, 0f));
        var housing = AddComp<SpriteComponent>(uid);
        var index = _sprites.AddRsiLayer((uid, housing), layer.State, layer.ActualRsi);
        _sprites.LayerSetOffset((uid, housing), index, layer.Offset);
        _sprites.SetDrawDepth((uid, housing), (int) Content.Shared.DrawDepth.DrawDepth.SmallObjects);
        _sprites.LayerSetVisible(layer, false);
        ent.Comp.Housing = uid;
    }

    private void OnShutdown(Entity<PowerTransmissionLaserComponent> ent, ref ComponentShutdown args)
    {
        if (ent.Comp.Housing is not { } uid)
            return;
        QueueDel(uid);
        if (!TerminatingOrDeleted(ent) && TryComp<SpriteComponent>(ent, out var sprite))
            _sprites.LayerSetVisible((ent.Owner, sprite), "ptlHousing", true);
    }

    private void PredictTurn(Entity<PowerTransmissionConsoleComponent> console, ref TurnLaserMessage args)
    {
        const PowerTransmissionUiKey key = PowerTransmissionUiKey.Key;
        if (!_ui.TryGetUiState<PowerTransmissionState>(console.Owner, key, out var state))
            return;

        var source = args.Source;
        var a = Array.FindIndex(state.Stations, s => s.Local && s.Id == source);
        if (a < 0)
            return;

        var local = state.Stations[a];
        if (local.ManualWatts > 0f && args.Partner == null)
        {
            if (TryGetEntity(local.Beam, out var manual) && TryComp<PowerTransmissionBeamComponent>(manual, out var shot))
                CutBeam((manual.Value, shot));
            var cleared = (LaserStation[]) state.Stations.Clone();
            cleared[a] = local with { Beam = null, StartedAt = null, ManualWatts = 0f };
            _ui.SetUiState(console.Owner, key, new PowerTransmissionState(cleared));
            return;
        }

        var target = args.Partner ?? local.Partner;
        var b = Array.FindIndex(state.Stations, s => s.Id == target);
        if (b < 0 || a == b)
            return;

        var peer = state.Stations[b];
        var linking = args.Partner != null;
        if (linking && (local.Emagged || peer.Emagged || !local.AnchoredGrid || !peer.AnchoredGrid ||
                        local.Partner != null || peer.Partner != null))
            return;

        if (!linking && TryGetEntity(local.Beam, out var uid) && TryComp<PowerTransmissionBeamComponent>(uid, out var beam))
            CutBeam((uid.Value, beam));

        var stations = (LaserStation[]) state.Stations.Clone();
        stations[a] = local with { Partner = args.Partner, Turning = linking, Blocked = false, Beam = null, StartedAt = null };
        stations[b] = peer with { Partner = linking ? source : null, Turning = linking, Blocked = false, Beam = null, StartedAt = null };
        _ui.SetUiState(console.Owner, key, new PowerTransmissionState(stations));
    }

    private void PredictBeam(Entity<PowerTransmissionConsoleComponent> console, ref SetPowerBeamMessage args)
    {
        const PowerTransmissionUiKey key = PowerTransmissionUiKey.Key;
        if (Transform(console).MapUid is not { } map || !_ui.TryGetUiState<PowerTransmissionState>(console.Owner, key, out var state))
            return;

        var sourceId = args.Source;
        var targetId = args.Partner;
        var a = Array.FindIndex(state.Stations, s => s.Id == sourceId);
        var b = Array.FindIndex(state.Stations, s => s.Id == targetId);
        if (a < 0 || b < 0)
            return;
        var local = state.Stations[a];
        var peer = state.Stations[b];
        if (!local.Local || local.Partner != peer.Id || peer.Partner != local.Id)
            return;

        NetEntity? beamId = null;
        TimeSpan? started = null;
        if (args.Enabled)
        {
            if (local.Beam != null || peer.Beam != null || local.ShieldBlocked || peer.ShieldBlocked ||
                !local.AnchoredGrid || !peer.AnchoredGrid ||
                local.Blocked || peer.Blocked || local.Turning || peer.Turning)
                return;
            var beam = SpawnBeam(map, local.Position, peer.Position, local.Id, peer.Id);
            beamId = GetNetEntity(beam.Owner);
            started = beam.Comp.StartedAt;
        }
        else if (TryGetEntity(local.Beam, out var uid) && TryComp<PowerTransmissionBeamComponent>(uid, out var beam))
            CutBeam((uid.Value, beam));
        else
            return;

        var stations = (LaserStation[]) state.Stations.Clone();
        stations[a] = local with { Beam = beamId, StartedAt = started };
        stations[b] = peer with { Beam = beamId, StartedAt = started };
        _ui.SetUiState(console.Owner, key, new PowerTransmissionState(stations));
    }

    public override void Shutdown()
    {
        if (_overlays.TryGetOverlay<PowerTransmissionBeamOverlay>(out var overlay))
        {
            _overlays.RemoveOverlay(overlay);
            overlay.Dispose();
        }
        base.Shutdown();
    }

    public override void FrameUpdate(float frameTime)
    {
        var ease = 1f - MathF.Exp(-4f * frameTime);
        var beams = EntityQueryEnumerator<PowerTransmissionBeamComponent>();
        while (beams.MoveNext(out var beam))
        {
            // Server-only cuts arrive partway through the animation. Keep the first visible frame across prediction replays.
            if (beam.CutAt is not { } cut)
                beam.VisualCutAt = null;
            else
                beam.VisualCutAt ??= TimeSpan.FromTicks(Math.Min(Timing.CurTime.Ticks, (cut + TimeSpan.FromSeconds(0.25)).Ticks));

            var watts = beam.FlowWatts;
            var speed = 0.6f + 12f * MathF.Log2(1f + MathF.Abs(watts) / 100_000_000f);
            beam.FlowDirection += ((watts < 0f ? -1f : 1f) - beam.FlowDirection) * ease;
            beam.HelixSpeed += (MathF.Min(speed, 72f) - beam.HelixSpeed) * ease;

            var travel = beam.FlowDirection * frameTime;
            beam.FlowTime += travel;
            beam.HelixPhase = (beam.HelixPhase + beam.HelixSpeed * travel) % MathF.Tau;
        }

        var query = EntityQueryEnumerator<PowerTransmissionLaserComponent, SpriteComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out _, out var sprite, out var xform))
            _sprites.LayerSetRotation((uid, sprite), "ptlBase", -xform.LocalRotation);
    }
}
