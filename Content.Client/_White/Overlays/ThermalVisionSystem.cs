using Content.Client.Overlays;
using Content.Shared._Mono.Expeditions; // Mono
using Content.Shared._White.Overlays;
using Content.Shared.Inventory;
using Content.Shared.Inventory.Events;
using Robust.Client.Graphics;

namespace Content.Client._White.Overlays;

public sealed partial class ThermalVisionSystem : EquipmentHudSystem<ThermalVisionComponent>
{
    [Dependency] private IOverlayManager _overlayMan = default!;

    private ThermalVisionOverlay _thermalOverlay = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<ThermalVisionComponent, SwitchableOverlayToggledEvent>(OnToggle);

        _thermalOverlay = new ThermalVisionOverlay();
    }

    // Mono Start
    public override void Shutdown()
    {
        base.Shutdown();
        _overlayMan.RemoveOverlay(_thermalOverlay);
        _thermalOverlay.Dispose();
    }
    // Mono End

    protected override void OnRefreshComponentHud(Entity<ThermalVisionComponent> ent,
        ref RefreshEquipmentHudEvent<ThermalVisionComponent> args)
    {
        if (!ent.Comp.IsEquipment)
            base.OnRefreshComponentHud(ent, ref args);
    }

    protected override void OnRefreshEquipmentHud(Entity<ThermalVisionComponent> ent,
        ref InventoryRelayedEvent<RefreshEquipmentHudEvent<ThermalVisionComponent>> args)
    {
        if (ent.Comp.IsEquipment)
            base.OnRefreshEquipmentHud(ent, ref args);
    }

    private void OnToggle(Entity<ThermalVisionComponent> ent, ref SwitchableOverlayToggledEvent args)
    {
        RefreshOverlay();
    }

    // Mono Start
    protected override void UpdateInternal(RefreshEquipmentHudEvent<ThermalVisionComponent> args)
    {
        base.UpdateInternal(args);
        ThermalVisionComponent? tvComp = null;
        foreach (var comp in args.Components)
        {
            if (!comp.IsActive && (comp.PulseTime <= 0f || comp.PulseAccumulator >= comp.PulseTime))
                continue;

            if (tvComp == null)
                tvComp = comp;
            else if (!tvComp.DrawOverlay && comp.DrawOverlay)
                tvComp = comp;
            else if (tvComp.DrawOverlay == comp.DrawOverlay && tvComp.PulseTime > 0f && comp.PulseTime <= 0f)
                tvComp = comp;
        }

        UpdateThermalOverlay(tvComp);
    }

    protected override void DeactivateInternal()
    {
        base.DeactivateInternal();

        UpdateThermalOverlay(null);
    }

    private void UpdateThermalOverlay(ThermalVisionComponent? comp)
    {
        _thermalOverlay.Comp = comp;

        UpdateRegistration();
    }

    internal void SetScope(ThermalScopeComponent? scope, bool whiteHot)
    {
        _thermalOverlay.WhiteHot = whiteHot;
        if (_thermalOverlay.Scope == scope)
            return;

        _thermalOverlay.Scope = scope;
        UpdateRegistration();
    }

    private void UpdateRegistration()
    {
        if (_thermalOverlay.Comp == null && _thermalOverlay.Scope == null)
            _overlayMan.RemoveOverlay(_thermalOverlay);
        else if (!_overlayMan.HasOverlay<ThermalVisionOverlay>())
            _overlayMan.AddOverlay(_thermalOverlay);
    }
    // Mono End
}
