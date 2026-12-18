using System.Numerics;
using Content.Server._Crescent.ShipShields;
using Content.Shared._Crescent.ShipShields;
using Content.Shared._Mono.Grid;
using Robust.Shared.Audio;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Player;

namespace Content.Server._Mono.Grid;

public sealed partial class GridImpactEffectsSystem
{
    private const string ShieldSound = "/Audio/_Mono/Effects/Impacts/energyhit.ogg";

    private const float ShieldInterval = 0.5f;

    public void ShieldHit(ShipShieldEmitterComponent emitter, float damage, EntityCoordinates origin, Vector2 offset = default)
    {
        if (damage <= 0f || emitter.Shielded is not { } grid || emitter.Shield is not { } shield || TerminatingOrDeleted(grid))
            return;

        var state = EnsureComp<GridStructuralStressComponent>(grid);
        var now = _timing.CurTime;
        if (now < state.NextShieldRipple)
        {
            state.ShieldDamage += damage;
            return;
        }

        var interval = TimeSpan.FromSeconds(ShieldInterval);
        if (now <= state.NextShieldRipple + interval)
            damage += state.ShieldDamage;
        state.ShieldDamage = 0f;
        state.NextShieldRipple = now + interval;

        if (!TryComp<MapGridComponent>(grid, out var mapGrid) || !TryComp<ShipShieldVisualsComponent>(shield, out var visuals))
            return;

        var point = _transform.ToMapCoordinates(origin).Offset(offset);
        var load = ShipShieldsSystem.CalculateLoadDamage(emitter);
        var limit = MathF.Max(1f, emitter.DamageLimit);
        var strain = Math.Clamp(MathF.Max(emitter.Damage / limit, load / MathF.Max(1f, emitter.MaxDraw)), 0f, 1f);
        var strength = Math.Clamp(MathF.Sqrt(damage / limit * 10f) + strain * 0.45f, 0.12f, 1f);

        var center = Transform(shield).LocalPosition;
        var radii = (mapGrid.LocalAABB.Size + new Vector2(visuals.Padding)) * 0.5f;
        if (radii.X <= 0f || radii.Y <= 0f)
            return;

        var relative = (_transform.ToCoordinates(grid, point).Position - center) / radii;
        if (relative.LengthSquared() < 0.0001f)
            return;

        var unit = Vector2.Normalize(relative);
        var contact = center + unit * radii;
        var normal = unit / radii;
        var angle = MathF.Atan2(normal.Y, normal.X);
        var world = _transform.ToMapCoordinates(new EntityCoordinates(grid, contact));
        var filter = Filter.Empty().AddInRange(world, 30f);
        if (filter.Count > 0)
            RaiseNetworkEvent(new GridImpactEvent(GetNetEntity(grid), GridImpactKind.Shield, strength, contact, angle), filter);

        if (now < state.NextShieldSound || strength < 0.25f)
            return;

        state.NextShieldSound = now + TimeSpan.FromSeconds(4f - strain);
        var listeners = Filter.BroadcastGrid(grid);
        if (listeners.Count == 0)
            return;

        var parameters = AudioParams.Default.WithVolume(-18f + strength * 9f).WithPitchScale(0.9f + strain * 0.4f);
        _audio.PlayGlobal(new SoundPathSpecifier(ShieldSound), listeners, true, parameters);
    }
}
