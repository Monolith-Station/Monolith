using Content.Server.Destructible;
using Content.Server.Gatherable.Components;
using Content.Shared.Destructible;
using Content.Shared.Interaction;
using Content.Shared.Tag;
using Content.Shared.Weapons.Melee.Events;
using Content.Shared.Whitelist;
using Robust.Server.GameObjects;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;

namespace Content.Server.Gatherable;

public sealed partial class GatherableSystem : EntitySystem
{
    [Dependency] private IPrototypeManager _proto = default!;
    [Dependency] private IRobustRandom _random = default!;
    [Dependency] private DestructibleSystem _destructible = default!;
    [Dependency] private SharedAudioSystem _audio = default!;
    [Dependency] private TagSystem _tagSystem = default!;
    [Dependency] private TransformSystem _transform = default!;
    [Dependency] private EntityWhitelistSystem _whitelistSystem = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<GatherableComponent, ActivateInWorldEvent>(OnActivate);
        SubscribeLocalEvent<GatherableComponent, AttackedEvent>(OnAttacked);
        InitializeProjectile();
        InitializeShipMining(); // Mono
    }

    private void OnAttacked(Entity<GatherableComponent> gatherable, ref AttackedEvent args)
    {
        if (_whitelistSystem.IsWhitelistFailOrNull(gatherable.Comp.ToolWhitelist, args.Used))
            return;

        Gather(gatherable, args.User);
    }

    private void OnActivate(Entity<GatherableComponent> gatherable, ref ActivateInWorldEvent args)
    {
        if (args.Handled || !args.Complex)
            return;

        if (_whitelistSystem.IsWhitelistFailOrNull(gatherable.Comp.ToolWhitelist, args.User))
            return;

        Gather(gatherable, args.User);
        args.Handled = true;
    }

    // Mono Start
    public void Gather(EntityUid gatheredUid, EntityUid? gatherer = null, GatherableComponent? component = null,
        bool spawnOnGatherer = false, int bonusOre = 0)
    // Mono End
    {
        if (!Resolve(gatheredUid, ref component))
            return;

        if (TryComp<SoundOnGatherComponent>(gatheredUid, out var soundComp))
        {
            _audio.PlayPvs(soundComp.Sound, Transform(gatheredUid).Coordinates);
        }

        // // Complete the gathering process
        // // Instead of directly destroying, raise the destruction event first
        // // This ensures that components like OreVein have their event handlers called.
        // var eventArgs = new DestructionEventArgs();
        // RaiseLocalEvent(gatheredUid, eventArgs); // Mono - just dont

        RaiseLocalEvent(gatheredUid, new GatheredEvent(gatherer, spawnOnGatherer, bonusOre)); // Mono
        component.Gathered = true; // mono
        // Now queue the entity for deletion
        QueueDel(gatheredUid);

        // Spawn the loot!
        if (component.Loot == null)
            return;

        var pos = _transform.GetMapCoordinates(gatheredUid);

        foreach (var (tag, table) in component.Loot)
        {
            if (tag != "All")
            {
                if (gatherer != null && !_tagSystem.HasTag(gatherer.Value, tag))
                    continue;
            }
            var getLoot = _proto.Index(table);
            var spawnLoot = getLoot.GetSpawns(_random);
            foreach (var loot in spawnLoot)
            {
                var spawnPos = pos.Offset(_random.NextVector2(component.GatherOffset));
                Spawn(loot, spawnPos);
            }
        }
    }
}

/// <summary>
/// Mono - Raised when entity has been gathered.
/// </summary>
public record struct GatheredEvent(EntityUid? Gatherer, bool TeleportLootToGatherer, int BonusOre = 0)
{
    /// <summary>
    /// Entity that gathered Gatherable entity.
    /// </summary>
    public EntityUid? Gatherer { get; } = Gatherer;

    public bool TeleportLootToGatherer { get; } = TeleportLootToGatherer;
}
