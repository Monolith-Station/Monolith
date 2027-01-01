using Content.Server._Mono.GridClaimer;
using Content.Server._NF.Shipyard.Systems;
using Content.Server.Shuttles.Components;
using Content.Shared._NF.Shipyard.Components;
using Content.Shared.Examine;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Verbs;
using Robust.Shared.Player;

namespace Content.Server._Mono.Salvage;

public sealed partial class ShipwreckSystem
{
    [Dependency] private SharedHandsSystem _hands = default!;
    [Dependency] private ShipyardSystem _shipyard = default!;
    [Dependency] private ShipOwnershipSystem _ownership = default!;

    public override void Initialize()
    {
        base.Initialize();
        InitializeSurveys();
        SubscribeLocalEvent<WreckDeedComponent, ExaminedEvent>(OnExamined);
        SubscribeLocalEvent<WreckDeedComponent, GetVerbsEvent<AlternativeVerb>>(OnGetVerbs);
    }

    private bool CanRecover(Entity<WreckDeedComponent> ent)
    {
        var grid = ent.Comp.Grid;
        if (ent.Comp.Deleted || !HasComp<ShuttleComponent>(grid) || HasComp<ShuttleDeedComponent>(grid) ||
            TryComp<ClaimableGridComponent>(grid, out var claim) && claim.DeedRecovered ||
            Transform(ent).GridUid != grid || EntityManager.IsQueuedForDeletion(grid))
            return false;

        return ent.Comp.Console is not { } console ||
               !HasComp<ShuttleConsoleComponent>(console) || Transform(console).GridUid != grid;
    }

    private void OnExamined(Entity<WreckDeedComponent> ent, ref ExaminedEvent args)
    {
        if (args.IsInDetailsRange && CanRecover(ent))
            args.PushMarkup(Loc.GetString("shipwreck-deed-examine"));
    }

    private void OnGetVerbs(Entity<WreckDeedComponent> ent, ref GetVerbsEvent<AlternativeVerb> args)
    {
        if (!args.CanAccess || !args.CanInteract || !args.CanComplexInteract || args.Hands == null || !CanRecover(ent))
            return;

        var user = args.User;
        args.Verbs.Add(new AlternativeVerb
        {
            Text = Loc.GetString("shipwreck-deed-recover"),
            Act = () => RecoverDeed(ent, user),
        });
    }

    private void RecoverDeed(Entity<WreckDeedComponent> ent, EntityUid user)
    {
        if (!CanRecover(ent))
            return;

        var grid = ent.Comp.Grid;
        var deed = Spawn("ShuttleDeed");
        _shipyard.BindShuttleDeed(grid, deed, Name(grid), Name(user).Trim(), purchasedWithVoucher: false);
        EnsureComp<ClaimableGridComponent>(grid).DeedRecovered = true;
        if (TryComp<ActorComponent>(user, out var actor))
            _ownership.RegisterShipOwnership(grid, actor.PlayerSession);

        _hands.PickupOrDrop(user, deed, dropNear: true);
    }
}
