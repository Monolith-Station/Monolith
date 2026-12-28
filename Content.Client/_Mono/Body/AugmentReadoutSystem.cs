using System.Numerics;
using Content.Shared._Mono.Body;
using Robust.Client.Graphics;
using Robust.Client.Player;
using Robust.Client.ResourceManagement;
using Robust.Shared.Enums;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Client._Mono.Body;

public sealed partial class AugmentReadoutSystem : EntitySystem
{
    [Dependency] private IGameTiming _clock = default!;
    [Dependency] private IOverlayManager _overlays = default!;
    [Dependency] private IPlayerManager _player = default!;
    [Dependency] private IResourceCache _resources = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;

    public override void Initialize() => _overlays.AddOverlay(new Readout(this, _resources));
    public override void Shutdown() => _overlays.RemoveOverlay<Readout>();

    private sealed class Readout(AugmentReadoutSystem system, IResourceCache resources) : Overlay
    {
        public override OverlaySpace Space => OverlaySpace.ScreenSpace;
        private Font _font = new VectorFont(resources.GetResource<FontResource>("/Fonts/NotoSans/NotoSans-Regular.ttf"), 11);
        private List<(string Text, Color Color)> _lines = new();
        private EntityUid? _viewer;
        private TimeSpan _next;

        protected override void Draw(in OverlayDrawArgs args)
        {
            if (system._player.LocalEntity is not { } user || !system.Exists(user) ||
                system.Transform(user).MapID != args.MapId || args.ViewportControl == null)
                return;
            var now = system._clock.CurTime;
            if (_viewer != user || now >= _next)
            {
                _viewer = user;
                _next = now + TimeSpan.FromSeconds(0.2);
                Refresh(user, now);
            }
            var pos = (Vector2) args.ViewportBounds.TopLeft + new Vector2(14, args.ViewportBounds.Height * 0.38f);
            foreach (var (text, color) in _lines)
            {
                args.ScreenHandle.DrawString(_font, pos + Vector2.One, text, Color.Black);
                args.ScreenHandle.DrawString(_font, pos, text, color);
                pos.Y += 19;
            }
        }

        private void Refresh(EntityUid user, TimeSpan now)
        {
            _lines.Clear();
            if (system.TryComp<KineticHeartComponent>(user, out var heart))
            {
                var value = heart.ChargeAt(now);
                var key = value >= heart.KnockdownThreshold ? "mmc-hud-knockdown" : value >= heart.Minimum ? "mmc-hud-ready" : "mmc-hud-charging";
                _lines.Add((system.Loc.GetString("mmc-hud-hibiki", ("charge", (int) value), ("capacity", heart.Capacity),
                    ("state", system.Loc.GetString(key))), value >= heart.Minimum ? Color.Cyan : Color.LightGray));
            }
            if (system.TryComp<DeferredTraumaComponent>(user, out var debt))
            {
                if (now < debt.Release)
                    _lines.Add((system.Loc.GetString("mmc-hud-bypass", ("damage", debt.Stored.Float()), ("capacity", debt.Capacity.Float()),
                        ("time", Math.Ceiling((debt.Release - now).TotalSeconds))), Color.Gold));
                else
                {
                    var duration = Math.Max(1, (debt.End - debt.Release).TotalSeconds);
                    var remaining = Math.Max(0, Math.Ceiling((debt.End - now).TotalSeconds) - 1);
                    _lines.Add((system.Loc.GetString("mmc-hud-repayment", ("damage", debt.Stored.Float() * remaining / duration),
                        ("time", remaining)), Color.OrangeRed));
                }
            }
            if (system.TryComp<AdaptivePlatingComponent>(user, out var plate))
            {
                if (plate.DisabledUntil > now)
                    _lines.Add((system.Loc.GetString("mmc-hud-offline", ("time", Math.Ceiling((plate.DisabledUntil - now).TotalSeconds))), Color.OrangeRed));
                else if (plate.Hits > 0 && plate.Expires > now && plate.Type is { } type)
                {
                    _lines.Add((system.Loc.GetString("mmc-hud-uroko", ("type", system._prototypes.Index(type).LocalizedName),
                        ("percent", MathF.Round(plate.Hits * plate.Step * 100)), ("time", Math.Ceiling((plate.Expires - now).TotalSeconds))), Color.LightSteelBlue));
                    if (plate.Blocked > 0)
                        _lines.Add((system.Loc.GetString("mmc-hud-deflected", ("amount", plate.Blocked.Float())), Color.Gold));
                }
            }
            if (system.TryComp<TraumaLockedComponent>(user, out var locked) && locked.Until > now)
                _lines.Add((system.Loc.GetString("mmc-hud-iwao", ("time", (locked.Until - now).TotalSeconds)), Color.Gold));
        }
    }
}
