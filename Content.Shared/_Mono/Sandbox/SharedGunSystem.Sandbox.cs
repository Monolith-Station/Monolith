using Content.Shared._Mono.Sandbox;
using Content.Shared.DoAfter;
using Content.Shared.Weapons.Ranged.Components;

namespace Content.Shared.Weapons.Ranged.Systems;

public abstract partial class SharedGunSystem
{
    internal bool StartSandboxLoad(EntityUid user, EntityUid target, EntityUid used)
    {
        if (!TryComp<SandboxLoadComponent>(used, out var round))
            return false;

        if (_hands.GetActiveItem(user) == used)
        {
            _doAfter.TryStartDoAfter(new DoAfterArgs(EntityManager, user, round.Delay, new SandboxLoadEvent(), target, target, used)
            {
                NeedHand = true,
                BreakOnMove = true,
                BreakOnDamage = true,
            });
        }
        return true;
    }

    private bool CanFinishSandboxLoad(EntityUid target, SandboxLoadEvent args)
    {
        return !args.Cancelled && !args.Handled && args.Target == target && args.Used is { } used &&
               HasComp<SandboxLoadComponent>(used) && _hands.GetActiveItem(args.User) == used &&
               _interaction.InRangeUnobstructed(args.User, target);
    }

    internal bool CanLoadSandbox(BallisticAmmoProviderComponent ammo, EntityUid used) =>
        GetBallisticShots(ammo) < ammo.Capacity && !_whitelistSystem.IsWhitelistFailOrNull(ammo.Whitelist, used);

    internal void FinishSandboxLoad(Entity<BallisticAmmoProviderComponent> ent, SandboxLoadEvent args)
    {
        if (!CanFinishSandboxLoad(ent, args) || args.Used is not { } used || !CanLoadSandbox(ent.Comp, used) ||
            !Containers.Insert(used, ent.Comp.Container))
            return;

        args.Handled = true;
        ent.Comp.Entities.Add(used);
        Audio.PlayPredicted(ent.Comp.SoundInsert, ent.Owner, args.User);
        UpdateBallisticAppearance(ent.Owner, ent.Comp);
        DirtyField(ent.Owner, ent.Comp, nameof(BallisticAmmoProviderComponent.Entities));
    }
}
