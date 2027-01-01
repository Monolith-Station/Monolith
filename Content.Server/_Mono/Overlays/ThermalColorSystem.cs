using Content.Shared._Mono.Overlays;
using Content.Shared._White.Overlays;
using Content.Shared.Interaction;
using Content.Shared.Verbs;
using Robust.Server.GameObjects;

namespace Content.Server._Mono.Overlays;

public sealed partial class ThermalColorSystem : EntitySystem
{
    [Dependency] private SharedInteractionSystem _interaction = default!;
    [Dependency] private UserInterfaceSystem _ui = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<ThermalVisionComponent, GetVerbsEvent<ActivationVerb>>(OnGetVerbs);
        SubscribeLocalEvent<ThermalVisionComponent, BoundUserInterfaceMessageAttempt>(OnUiAttempt);
        Subs.BuiEvents<ThermalVisionComponent>(ThermalColorUiKey.Key, subs =>
        {
            subs.Event<SetThermalColorMessage>(OnSetColor);
        });
    }

    private void OnGetVerbs(Entity<ThermalVisionComponent> ent, ref GetVerbsEvent<ActivationVerb> args)
    {
        if (!args.CanAccess || !args.CanInteract || !ent.Comp.IsEquipment && args.User != ent.Owner)
            return;

        var user = args.User;
        args.Verbs.Add(new ActivationVerb
        {
            Text = Loc.GetString("thermal-color-verb"),
            Act = () => Open(ent, user),
        });
    }

    private void Open(Entity<ThermalVisionComponent> ent, EntityUid user)
    {
        if (!CanConfigure(ent, user))
            return;

        var key = ThermalColorUiKey.Key;
        if (!_ui.HasUi(ent.Owner, key))
            _ui.SetUi(ent.Owner, key, new InterfaceData("ThermalColorBoundUserInterface"));

        _ui.SetUiState(ent.Owner, key, new ThermalColorUiState(ent.Comp.Color, ent.Comp.BlackHot));
        _ui.TryOpenUi(ent.Owner, key, user);
    }

    private void OnUiAttempt(Entity<ThermalVisionComponent> ent, ref BoundUserInterfaceMessageAttempt args)
    {
        if (args.UiKey is ThermalColorUiKey && !CanConfigure(ent, args.Actor))
            args.Cancel();
    }

    private bool CanConfigure(Entity<ThermalVisionComponent> ent, EntityUid user) =>
        (ent.Comp.IsEquipment || ent.Owner == user) && _interaction.InRangeAndAccessible(user, ent.Owner);

    private void OnSetColor(Entity<ThermalVisionComponent> ent, ref SetThermalColorMessage args)
    {
        var requested = args.Color;
        if (!float.IsFinite(requested.R) || !float.IsFinite(requested.G) || !float.IsFinite(requested.B))
            return;

        var color = new Color(Math.Clamp(requested.R, 0f, 1f), Math.Clamp(requested.G, 0f, 1f), Math.Clamp(requested.B, 0f, 1f));
        if (ent.Comp.Color == color && ent.Comp.BlackHot == args.BlackHot)
            return;

        ent.Comp.Color = color;
        ent.Comp.BlackHot = args.BlackHot;
        Dirty(ent);
        _ui.SetUiState(ent.Owner, ThermalColorUiKey.Key, new ThermalColorUiState(color, ent.Comp.BlackHot));
    }
}
