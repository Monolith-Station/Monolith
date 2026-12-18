using System.Numerics;
using Content.Server._Crescent.ShipShields;
using Content.Server.Explosion.EntitySystems;
using Content.Shared._Crescent.ShipShields;
using Content.Shared._Mono.Grid;
using Content.Shared.Explosion.Components;
using Robust.Shared.Audio;
using Robust.Shared.Map;
using Robust.Shared.Physics.Collision.Shapes;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Player;

namespace Content.Server._Mono.Grid;

public sealed partial class GridImpactEffectsSystem
{
    [Dependency] private FixtureSystem _fixtures = default!;
    [Dependency] private ExplosionSystem _explosions = default!;

    private const string ShieldSound = "/Audio/_Mono/Effects/Impacts/energyhit.ogg";

    public void ShieldHit(ShipShieldEmitterComponent emitter, float damage, EntityCoordinates origin,
        Vector2 offset = default, ExplosiveComponent? explosion = null)
    {
        if (emitter.Shielded is not { } grid || emitter.Shield is not { } shield || TerminatingOrDeleted(grid) ||
            _fixtures.GetFixtureOrNull(shield, "shield")?.Shape is not ChainShape chain)
            return;

        var radius = explosion is { TotalIntensity: > 0f, IntensitySlope: > 0f, MaxIntensity: > 0f }
            ? _explosions.IntensityToRadius(explosion.TotalIntensity, explosion.IntensitySlope, explosion.MaxIntensity)
            : 0f;
        var magnitude = MathF.Sqrt(MathF.Max(0f, damage)) + radius * 6f;
        var strength = magnitude / (magnitude + 35f);
        var point = _transform.ToMapCoordinates(origin).Offset(offset);
        var local = _transform.ToCoordinates(shield, point).Position;
        var radii = new Vector2(chain.Vertices[0].X, chain.Vertices[chain.Count / 4].Y);
        var angle = MathF.Atan2(local.Y / radii.Y, local.X / radii.X);
        var vertex = (int) MathF.Round(angle * chain.Count / MathF.Tau);
        if (vertex < 0)
            vertex += chain.Count;

        var state = EnsureComp<GridStructuralStressComponent>(grid);
        state.Shield = shield;
        state.Contacts.Add(new ShieldContact((ushort) vertex, (byte) MathF.Round(strength * 255f)));

        var now = _timing.CurTime;
        if (now < state.NextShieldSound)
            return;

        var load = ShipShieldsSystem.CalculateLoadDamage(emitter);
        var strain = Math.Clamp(MathF.Max(emitter.Damage / MathF.Max(1f, emitter.DamageLimit), load / MathF.Max(1f, emitter.MaxDraw)), 0f, 1f);
        var volume = MathF.Min(1f, strength + strain * 0.45f);
        if (volume < 0.25f)
            return;

        state.NextShieldSound = now + TimeSpan.FromSeconds(4f - strain);
        var listeners = Filter.BroadcastGrid(grid);
        if (listeners.Count == 0)
            return;

        var parameters = AudioParams.Default.WithVolume(-18f + volume * 9f).WithPitchScale(0.9f + strain * 0.4f);
        _audio.PlayGlobal(new SoundPathSpecifier(ShieldSound), listeners, true, parameters);
    }

    private void SendShieldContacts(EntityUid grid, GridStructuralStressComponent state)
    {
        var shield = state.Shield;
        if (!TerminatingOrDeleted(shield) && _fixtures.GetFixtureOrNull(shield, "shield")?.Shape is ChainShape chain)
        {
            var center = _transform.GetMapCoordinates(shield);
            var range = MathF.Max(chain.Vertices[0].X, chain.Vertices[chain.Count / 4].Y) + 40f;
            var filter = Filter.Empty().AddWhere(session =>
            {
                if (session.AttachedEntity is { } viewer && (Transform(viewer).GridUid == grid || InRange(viewer)))
                    return true;
                foreach (var eye in session.ViewSubscriptions)
                {
                    if (InRange(eye))
                        return true;
                }
                return false;
            });
            if (filter.Count > 0)
                RaiseNetworkEvent(new ShieldContactsEvent(GetNetEntity(shield), state.Contacts.ToArray()), filter);

            bool InRange(EntityUid uid) => TryComp(uid, out TransformComponent? xform) && xform.MapID == center.MapId &&
                Vector2.DistanceSquared(_transform.GetWorldPosition(xform), center.Position) <= range * range;
        }
        state.Contacts.Clear();
    }
}
