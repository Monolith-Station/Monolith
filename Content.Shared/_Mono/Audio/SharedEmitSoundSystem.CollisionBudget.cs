using Content.Shared._Mono.Audio;
using Content.Shared.Sound.Components;

namespace Content.Shared.Sound;

public abstract partial class SharedEmitSoundSystem
{
    private bool TryUseCollisionSoundBudget(EntityUid source, int limit)
    {
        if (limit <= 0)
            return true;

        var transform = Transform(source);
        var scope = transform.GridUid ?? transform.MapUid;
        if (scope is not { } uid || TerminatingOrDeleted(uid))
            return false;

        var budget = EnsureComp<GridCollisionSoundBudgetComponent>(uid);
        var now = Timing.CurTime;
        if (now >= budget.ResetAt)
        {
            budget.ResetAt = now + EmitSoundOnCollideComponent.CollideCooldown;
            budget.Used = 0;
        }

        if (budget.Used >= limit)
            return false;

        budget.Used++;
        return true;
    }
}
