using Content.Server._Mono.Drill;
using Content.Server._Mono.Gatherable;
using Content.Server.Gatherable.Components;
using Content.Shared.Damage;
using Content.Shared.Projectiles;

namespace Content.Server.Gatherable;

public sealed partial class GatherableSystem
{
    [Dependency] private ProspectingSystem _prospecting = default!;

    private void InitializeShipMining()
    {
        SubscribeLocalEvent<GatherableComponent, DamageModifyEvent>(OnMiningDamage);
    }

    private EntityUid? MiningWeapon(EntityUid? ammo)
    {
        return TryComp<ProjectileComponent>(ammo, out var shot)
            ? shot.Weapon
            : CompOrNull<HitscanGatheringComponent>(ammo)?.Weapon;
    }

    private bool IsAsteroidRock(EntityUid uid, GatherableComponent rock)
    {
        return rock.ShipMiningHardness > 0 && Transform(uid) is { Anchored: true } xform &&
               HasComp<MineableAsteroidComponent>(xform.ParentUid);
    }

    private void OnMiningDamage(EntityUid uid, GatherableComponent rock, DamageModifyEvent args)
    {
        if (args.Tool != null && IsAsteroidRock(uid, rock) && MiningWeapon(args.Tool) is { } weapon &&
            (HasComp<ShipMiningToolComponent>(weapon) || HasComp<LaserProspectorComponent>(weapon)))
            args.Damage = new DamageSpecifier();
    }

    private static int Hardness(GatherableComponent rock, ProspectRockComponent? mark) =>
        mark is { Pocket.Spent: false, RequiredWork: > 0 } ? mark.RequiredWork : rock.ShipMiningHardness;

    internal byte Fracture(EntityUid uid) => TryComp<GatherableComponent>(uid, out var rock)
        ? rock.Work.Stage(Hardness(rock, CompOrNull<ProspectRockComponent>(uid)))
        : (byte) 0;

    internal void MineRock(EntityUid uid, EntityUid source, GatherableComponent rock, bool spawnOnGatherer = false)
    {
        if (rock.Gathered || EntityManager.IsQueuedForDeletion(uid))
            return;

        var cutter = MiningWeapon(source) ?? source;
        var ship = TryComp<ShipMiningToolComponent>(cutter, out var tool);
        var power = tool?.Power ?? CompOrNull<LaserProspectorComponent>(cutter)?.Power;
        if (power == null || !IsAsteroidRock(uid, rock))
        {
            Gather(uid, source, rock, spawnOnGatherer);
            return;
        }

        var first = rock.Work.Amount == 0;
        TryComp<ProspectRockComponent>(uid, out var mark);
        if (first && mark is { Pocket.Spent: false })
            _prospecting.BeginCut(mark, cutter, ship, rock.ShipMiningHardness);

        var hardness = Hardness(rock, mark);
        var stage = rock.Work.Stage(hardness);
        if (rock.Work.Hit(power.Value, hardness))
        {
            Gather(uid, cutter, rock, spawnOnGatherer);
            return;
        }

        var current = rock.Work.Stage(hardness);
        if ((first || current != stage) && mark is { Pocket.Spent: false })
        {
            var ev = new RockChippedEvent(current, ship);
            RaiseLocalEvent(uid, ref ev);
        }
    }
}
