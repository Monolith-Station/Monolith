using Content.Shared._Mono.NaniteOverlay;
using Content.Shared.Damage;
using Content.Shared.FixedPoint;
using Content.Shared.Repairable;
using Robust.Client.GameObjects;
using Robust.Client.Player;
using Robust.Shared.Timing;
using System.Numerics;

namespace Content.Client._Mono.NaniteOverlay;

public sealed partial class NaniteOverlaySystem : EntitySystem
{
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IPlayerManager _player = default!;
    [Dependency] private SpriteSystem _sprite = default!;
    [Dependency] private EntityLookupSystem _lookup = default!;

    private float _updateTimer = 0.0f;
    private bool _active = false;

    private Dictionary<EntityUid, Color> _modifiedEntities = new();
    private HashSet<Entity<RepairableComponent>> _candidates = new();
    private HashSet<EntityUid> _damaged = new();
    private List<NetEntity> _entities = new();

    public override void Initialize()
    {
        base.Initialize();

        SubscribeNetworkEvent<NaniteOverlayMessage>(OnNaniteOverlayMessage);
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        if (!_timing.IsFirstTimePredicted)
            return;

        var player = _player.LocalEntity;
        if (player == null || !TryComp<NaniteOverlayEyeComponent>(player, out var eye))
        {
            if (_active)
                ClearOverlays();
            _active = false;
            _updateTimer = 0.0f;
            return;
        }

        _active = true;

        if (_updateTimer > 0.0f)
        {
            _updateTimer -= frameTime;
            return;
        }

        _updateTimer = 1.0f;

        // 1. Find entities that have Repairable, Damageable (SpriteComponent too but everything has that)
        _candidates.Clear();
        _damaged.Clear();
        _entities.Clear();
        _lookup.GetEntitiesInRange(Transform(player.Value).Coordinates, eye.Range, _candidates, LookupFlags.Uncontained);
        foreach (var entity in _candidates)
        {
            if (!TerminatingOrDeleted(entity) && TryComp<DamageableComponent>(entity, out var damageable) && damageable.TotalDamage > 0)
            {
                _damaged.Add(entity.Owner);
                _entities.Add(GetNetEntity(entity));
            }
        }
        _candidates.Clear();

        foreach (var uid in _modifiedEntities.Keys)
        {
            if (!_damaged.Contains(uid))
                RestoreColor(uid);
        }

        // 2. Ask the server for their damage threshold
        if (_entities.Count > 0)
            RaiseNetworkEvent(new NaniteOverlayMessage(_entities.ToArray()));

        // 3. Once server replies, draw them by changing the color of the entity based on the threshold
        // 4. If we lose the overlay eye (tool put away, etc.) change the color of the entities back to what it was previously
    }

    public void OnNaniteOverlayMessage(NaniteOverlayMessage message, EntitySessionEventArgs eventArgs)
    {
        if (message.Responses == null || !_active)
            return;

        for (int i = 0; i < message.Responses.Length; i++)
        {
            if (!TryGetEntity(message.Targets[i], out var uid) || !_damaged.Contains(uid.Value))
                continue;

            ShowOverlay(uid.Value, message.Responses[i]);
        }
    }

    private void ShowOverlay(EntityUid uid, FixedPoint2 threshold)
    {
        if (threshold <= 0 || TerminatingOrDeleted(uid) || !TryComp<SpriteComponent>(uid, out var sprite) ||
            !TryComp<DamageableComponent>(uid, out var damageable) || damageable.TotalDamage <= 0)
        {
            RestoreColor(uid);
            return;
        }

        _modifiedEntities.TryAdd(uid, sprite.Color);
        var health = 1.0f - (damageable.TotalDamage / threshold).Float();
        _sprite.SetColor((uid, sprite), GetColor(health));
    }

    private Color GetColor(float health)
    {
        health = Math.Clamp(health, 0.0f, 1.0f);

        float hue = 0.0f;
        float sat = 1.0f;
        float val = 1.0f;

        if (health >= 0.85f) // Green to Yellow (Fast 15% window)
        {
            float t = (health - 0.85f) / 0.15f;
            hue = 0.1666f + (t * (0.2200f - 0.1666f));
            sat = 0.8000f + (t * (0.9000f - 0.8000f));
            val = 1.0000f - (t * (1.0000f - 0.9500f));
        }
        else if (health >= 0.50f) // Yellow to Gold-Orange (35% window)
        {
            float t = (health - 0.50f) / 0.35f;
            hue = 0.1000f + (t * (0.1666f - 0.1000f)); // Ends at 0.1000 hue (a rich neon gold-orange)
            sat = 1.0000f - (t * (1.0000f - 0.8000f));
            val = 1.0f;
        }
        else if (health >= 0.25f) // Gold-Orange to Red (25% window)
        {
            float t = (health - 0.25f) / 0.25f;
            hue = 0.0000f + (t * 0.1000f);
            sat = 1.0f;
            val = 1.0f;
        }
        else // Red to Near Black-Red (Only the final 25%)
        {
            float t = health / 0.25f;
            hue = 0.0f;
            sat = 1.0f;
            val = 0.08f + (t * 0.92f); // Floor dropped to 0.08f so your final square looks nearly dead
        }

        return Color.FromHsv(new Vector4(hue, sat, val, 1.0f));
    }

    private void RestoreColor(EntityUid uid)
    {
        if (_modifiedEntities.Remove(uid, out var original) && TryComp<SpriteComponent>(uid, out var sprite))
            _sprite.SetColor((uid, sprite), original);
    }

    private void ClearOverlays()
    {
        foreach (var uid in _modifiedEntities.Keys)
            RestoreColor(uid);

        _damaged.Clear();
    }
}
