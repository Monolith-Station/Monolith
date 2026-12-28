using Content.Client.Items;
using Content.Client.SprayPainter.UI;
using Content.Client.Stylesheets;
using Content.Shared.Atmos.Piping.Unary.Components;
using Content.Shared.Charges.Components;
using Content.Shared.Decals;
using Content.Shared.SprayPainter;
using Content.Shared.SprayPainter.Prototypes;
using Content.Shared.SprayPainter.Components;
using Robust.Client.GameObjects;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Client.SprayPainter;

public sealed partial class SprayPainterSystem
{
    [Dependency] private UserInterfaceSystem _ui = default!;

    private HashSet<EntityUid> _pendingRefresh = new();

    public override void Initialize()
    {
        base.Initialize();
        Subs.ItemStatus<SprayPainterComponent>(ent => new PainterStatus(ent.Comp, CompOrNull<LimitedChargesComponent>(ent)));
        SubscribeLocalEvent<GasCanisterComponent, AppearanceChangeEvent>(OnCanisterAppearance);
        SubscribeLocalEvent<SprayPainterComponent, AfterAutoHandleStateEvent>(OnPainterState);
    }

    protected override void OnPrototypesReloaded(PrototypesReloadedEventArgs args)
    {
        base.OnPrototypesReloaded(args);
        if (!args.WasModified<SprayPaintGroupPrototype>() && !args.WasModified<DecalPrototype>()
            && !args.WasModified<AirlockGroupPrototype>() && !args.WasModified<AirlockDepartmentsPrototype>()
            && !args.WasModified<EntityPrototype>())
            return;

        _finishes.Clear();
        var query = AllEntityQuery<SprayPainterComponent>();
        while (query.MoveNext(out var uid, out var comp))
        {
            if (_ui.TryGetOpenUi<SprayPainterBoundUserInterface>(uid, SprayPainterUiKey.Key, out var ui))
                ui.Refresh(comp, true);
        }
    }

    private void OnPainterState(Entity<SprayPainterComponent> ent, ref AfterAutoHandleStateEvent args)
    {
        if (_ui.IsUiOpen(ent.Owner, SprayPainterUiKey.Key))
            _pendingRefresh.Add(ent.Owner);
    }

    public override void FrameUpdate(float frameTime)
    {
        base.FrameUpdate(frameTime);
        foreach (var uid in _pendingRefresh)
        {
            if (_ui.TryGetOpenUi<SprayPainterBoundUserInterface>(uid, SprayPainterUiKey.Key, out var ui)
                && TryComp<SprayPainterComponent>(uid, out var painter))
                ui.Refresh(painter);
        }
        _pendingRefresh.Clear();
    }

    private sealed class PainterStatus : Label
    {
        private SprayPainterComponent _painter;
        private LimitedChargesComponent? _paint;
        private DecalPaintMode? _mode;
        private bool _sample;
        private int? _remaining;

        public PainterStatus(SprayPainterComponent painter, LimitedChargesComponent? paint)
        {
            _painter = painter;
            _paint = paint;
            StyleClasses.Add(StyleNano.StyleClassItemStatus);
        }

        protected override void FrameUpdate(FrameEventArgs args)
        {
            base.FrameUpdate(args);
            if (_mode == _painter.DecalMode && _sample == _painter.Decals.Sample && _remaining == _paint?.Charges)
                return;

            _mode = _painter.DecalMode;
            _sample = _painter.Decals.Sample;
            _remaining = _paint?.Charges;
            var mode = _sample ? Robust.Shared.Localization.Loc.GetString("mono-spray-decal-sample") : DecalModeText(_painter.DecalMode);
            Text = _paint == null ? mode : Robust.Shared.Localization.Loc.GetString("mono-spray-status",
                ("mode", mode), ("current", _paint.Charges), ("max", _paint.MaxCharges));
        }
    }
}
