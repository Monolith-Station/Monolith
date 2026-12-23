using Content.Server.Cargo.Components;
using Content.Server.Cargo.Systems;
using Content.Shared.Construction;
using Content.Shared._Mono.Testhost;
using Content.Shared.Administration;
using Content.Shared.GameTicking;
using Robust.Shared.Console;
using Robust.Shared.Map;
using Robust.Shared.Network;
using Robust.Shared.Player;

namespace Content.Server._Mono.Testhost;

[AnyCommand]
public sealed class TesthostCommand : LocalizedEntityCommands
{
    public override string Command => "pzntest";

    public override void Execute(IConsoleShell shell, string argStr, string[] args)
    {
        if (shell.Player is not { } player)
            shell.WriteError(Loc.GetString("shell-cannot-run-command-from-server"));
        else
            EntityManager.System<TesthostSystem>().Open(player, admin: false);
    }
}

[RegisterComponent]
public sealed partial class TesthostItemComponent : Component;

public sealed partial class TesthostSystem
{
    private readonly Dictionary<NetUserId, TimeSpan> _cooldowns = new();

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<RoundRestartCleanupEvent>(_ => _cooldowns.Clear());
        SubscribeLocalEvent<TesthostItemComponent, FlatpackUnpackedEvent>(OnUnpacked);
        SubscribeLocalEvent<TesthostItemComponent, PriceCalculationEvent>(OnPrice,
            after: [typeof(Power.EntitySystems.BatterySystem), typeof(Materials.MaterialStorageSystem)]);
    }

    private int Remaining(ICommonSession player) => Math.Max(0,
        (int) Math.Ceiling((_cooldowns.GetValueOrDefault(player.UserId) - _timing.RealTime).TotalSeconds));

    private bool TryPlayerAction(ICommonSession player, TesthostAction action)
    {
        if (player.AttachedEntity is not { } user || TerminatingOrDeleted(user) || Transform(user).MapID == MapId.Nullspace)
            return false;

        if (Remaining(player) > 0 || !TesthostEquipment.Items.TryGetValue(action, out var prototype))
            return false;

        BlockSale(Spawn(prototype, Transform(user).Coordinates));
        _cooldowns[player.UserId] = _timing.RealTime + TimeSpan.FromSeconds(240);
        return true;
    }

    private void OnUnpacked(Entity<TesthostItemComponent> ent, ref FlatpackUnpackedEvent args) =>
        BlockSale(args.Machine);

    private void OnPrice(Entity<TesthostItemComponent> ent, ref PriceCalculationEvent args)
    {
        args.Price = 0;
        args.Handled = true;
    }

    private void BlockSale(EntityUid uid)
    {
        EnsureComp<TesthostItemComponent>(uid);
        EnsureComp<CargoSellBlacklistComponent>(uid);
        var children = Transform(uid).ChildEnumerator;
        while (children.MoveNext(out var child))
            BlockSale(child);
    }
}
