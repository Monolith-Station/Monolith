using Content.Server._Mono.Sandbox;
using Content.Shared._Mono.Sandbox;
using Content.Shared.Weapons.Ranged.Components;
using Robust.Shared.Map;

namespace Content.Server.Weapons.Ranged.Systems;

public sealed partial class GunSystem
{
    private SandboxRound Payload(EntityUid round) =>
        TryComp<SandboxPayloadComponent>(round, out var payload) ? payload.Round : SandboxRound.Legacy;

    internal (SandboxRound First, SandboxRound Second) SandboxLoad(EntityUid gun)
    {
        if (!TryComp<BallisticAmmoProviderComponent>(gun, out var ammo) || ammo.Entities.Count == 0)
            return default;
        var rounds = ammo.Entities;
        var first = Payload(rounds[ammo.FireInLoadOrder ? 0 : rounds.Count - 1]);
        var second = rounds.Count < 2 ? SandboxRound.Empty : Payload(rounds[ammo.FireInLoadOrder ? 1 : rounds.Count - 2]);
        return (first, second);
    }

    internal void SelectSandboxRound(EntityUid gun, SandboxRound round)
    {
        if (!TryComp<BallisticAmmoProviderComponent>(gun, out var ammo) || ammo.Entities.Count != 2)
            return;
        var rounds = ammo.Entities;
        var next = ammo.FireInLoadOrder ? 0 : 1;
        if (Payload(rounds[next]) != round && Payload(rounds[1 - next]) == round)
            (rounds[0], rounds[1]) = (rounds[1], rounds[0]);
    }

    internal bool ShootSandbox(EntityUid uid, GunComponent gun, EntityCoordinates point)
    {
        if (TryComp<AutoShootGunComponent>(uid, out var auto) && (auto.Enabled || auto.RemainingTime > TimeSpan.Zero))
            return false;
        if (auto != null)
            auto.RemainingTime = Timing.TickPeriod;
        try
        {
            AttemptShoot(uid, uid, gun, point, phaseProjectiles: true);
            return true;
        }
        finally
        {
            gun.PhaseProjectiles = false;
            gun.ShootCoordinates = null;
            if (auto != null)
                auto.RemainingTime = TimeSpan.Zero;
        }
    }
}
