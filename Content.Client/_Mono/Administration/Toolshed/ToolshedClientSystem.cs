using Content.Client.Administration.Managers;
using Content.Shared._Mono.Administration.Toolshed;
using Robust.Client.GameObjects;
using Robust.Client.Player;
using Robust.Client.ViewVariables;
using Robust.Shared.ViewVariables;

namespace Content.Client._Mono.Administration.Toolshed;

public sealed partial class ToolshedClientSystem : EntitySystem
{
    [Dependency] private InputSystem _input = default!;
    [Dependency] private IPlayerManager _players = default!;
    [Dependency] private IClientAdminManager _admins = default!;
    [Dependency] private IClientViewVariablesManager _variables = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeNetworkEvent<RefreshInputEvent>(OnRefreshInput);
        SubscribeNetworkEvent<InspectEntityEvent>(OnInspectEntity);
    }

    private void OnRefreshInput(RefreshInputEvent ev)
    {
        if (_players.LocalEntity is { } uid && !TerminatingOrDeleted(uid) && GetNetEntity(uid) == ev.Target)
            _input.SetEntityContextActive();
    }

    private void OnInspectEntity(InspectEntityEvent ev)
    {
        if (_admins.CanViewVar() && ev.Target.IsValid() && !ev.Target.IsClientSide())
            _variables.OpenVV(new ViewVariablesEntitySelector(ev.Target));
    }
}
