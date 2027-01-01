using Content.Shared._White.Standing;
using Content.Shared.CCVar;
using Robust.Shared.Configuration;
using Robust.Shared.Player; // Mono

namespace Content.Server.Standing;

// Mono
public sealed partial class LayingDownSystem : SharedLayingDownSystem
{
    [Dependency] private INetConfigurationManager _cfg = default!;

    protected override bool WantsAutoGetUp(EntityUid uid)
    {
        return !TryComp<ActorComponent>(uid, out var actor) ||
               _cfg.GetClientCVar(actor.PlayerSession.Channel, CCVars.AutoGetUp);
    }
}
