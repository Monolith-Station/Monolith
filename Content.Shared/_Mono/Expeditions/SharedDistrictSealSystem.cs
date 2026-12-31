using Content.Shared.Lock;
using Content.Shared.Popups;
using Robust.Shared.GameStates;

namespace Content.Shared._Mono.Expeditions;

[RegisterComponent, NetworkedComponent]
public sealed partial class DistrictClaimLockComponent : Component;

public sealed partial class SharedDistrictSealSystem : EntitySystem
{
    [Dependency] private LockSystem _lock = default!;
    [Dependency] private SharedPopupSystem _popup = default!;

    public override void Initialize()
    {
        SubscribeLocalEvent<DistrictClaimLockComponent, LockToggleAttemptEvent>(OnToggleAttempt);
    }

    private void OnToggleAttempt(Entity<DistrictClaimLockComponent> ent, ref LockToggleAttemptEvent args)
    {
        if (args.Cancelled)
            return;

        args.Cancelled = true;
        if (args.Silent)
            return;

        var message = _lock.IsLocked(ent.Owner) ? "district-seal-needs-tag" : "district-seal-spent";
        _popup.PopupClient(Loc.GetString(message), ent.Owner, args.User);
    }
}
