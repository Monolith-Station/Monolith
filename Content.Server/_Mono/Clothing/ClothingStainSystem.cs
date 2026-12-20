using Content.Server.Forensics;
using Content.Shared._Mono.Clothing;
using Content.Shared.Chemistry.Components;
using Content.Shared.Chemistry.Reagent;
using Content.Shared.Clothing.Components;
using Content.Shared.Examine;
using Content.Shared.FixedPoint;
using Content.Shared.Inventory;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Clothing;

public sealed partial class ClothingStainSystem : EntitySystem
{
    [Dependency] private SharedAppearanceSystem _appearance = default!;
    [Dependency] private InventorySystem _inventory = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<ClothingComponent, ExaminedEvent>(OnExamined);
    }

    private void OnExamined(Entity<ClothingComponent> ent, ref ExaminedEvent args)
    {
        if (args.IsInDetailsRange && TryComp<AppearanceComponent>(ent, out var appearance) &&
            _appearance.TryGetData(ent, ClothingStainVisuals.Stain, out ClothingStain stain, appearance) && stain.Amount > 0)
            args.PushText(Loc.GetString("clothing-stain-examine"));
    }

    public void OnBloodSpill(EntityUid wearer, ProtoId<ReagentPrototype> blood, FixedPoint2 volume)
    {
        if (volume <= 0 || !TryComp<ClothingStainSourceComponent>(wearer, out var source) || source.FullBloodVolume <= 0)
            return;

        var scaled = (long) volume.Value * byte.MaxValue + source.BloodStainRemainder;
        var (amount, remainder) = Math.DivRem(scaled, source.FullBloodVolume.Value);
        source.BloodStainRemainder = (int) remainder;
        if (amount > 0)
            StainTorso((wearer, source), _prototypes.Index(blood).SubstanceColor, (byte) Math.Min(amount, byte.MaxValue), allLayers: true);
    }

    public void OnSplash(EntityUid wearer, Solution portion)
    {
        if (TryComp<ClothingStainSourceComponent>(wearer, out var source) && source.SplashAmount > 0 &&
            TryGetPigment(source, portion, out var color, out var strength))
            StainTorso((wearer, source), color, (byte) MathF.Round(source.SplashAmount * strength));
    }

    public void OnPuddleContact(Entity<ClothingStainSourceComponent> wearer, Solution solution, bool entered, bool prone)
    {
        if (!TryGetPigment(wearer.Comp, solution, out var color, out var strength))
            return;

        if (entered)
            StainSlot(wearer, wearer.Comp.FootwearSlot, color, (byte) MathF.Round(wearer.Comp.StepAmount * strength));

        if (!prone)
            return;

        var amount = (byte) MathF.Round(wearer.Comp.ProneAmount * strength);
        StainTorso(wearer, color, amount);
        foreach (var slot in wearer.Comp.ProneSlots)
            StainSlot(wearer, slot, color, amount);
    }

    private bool TryGetPigment(ClothingStainSourceComponent source, Solution solution, out Color color, out float strength)
    {
        color = default;
        strength = 0;
        if (solution.Volume <= 0)
            return false;

        var pigment = 0f;
        foreach (var (reagent, quantity) in solution.Contents)
        {
            var tint = _prototypes.Index(reagent.Prototype).SubstanceColor;
            var weight = quantity.Float() * source.ReagentStrengths.GetValueOrDefault(reagent.Prototype, tint.A);
            if (weight <= 0)
                continue;

            pigment += weight;
            color = Color.InterpolateBetween(color, tint, weight / pigment);
        }

        strength = Math.Min(1f, pigment / Math.Max(solution.Volume.Float(), source.FullExposureVolume));
        return strength > 0;
    }

    private void StainTorso(Entity<ClothingStainSourceComponent> wearer, Color color, byte amount, bool allLayers = false)
    {
        var slots = wearer.Comp.Slots;
        for (var i = 0; i < slots.Length; i++)
        {
            if (allLayers && slots.AsSpan(0, i).Contains(slots[i]))
                continue;

            if (StainSlot(wearer, slots[i], color, amount) && !allLayers)
                break;
        }
    }

    private bool StainSlot(EntityUid wearer, string slot, Color color, byte amount)
    {
        if (amount == 0 || !_inventory.TryGetSlotEntity(wearer, slot, out var item) || !HasComp<ClothingComponent>(item))
            return false;

        var appearance = EnsureComp<AppearanceComponent>(item.Value);
        if (_appearance.TryGetData(item.Value, ClothingStainVisuals.Stain, out ClothingStain stain, appearance) &&
            (stain.Red != color.RByte || stain.Green != color.GByte || stain.Blue != color.BByte))
        {
            var previous = new Color(stain.Red, stain.Green, stain.Blue);
            color = Color.InterpolateBetween(previous, color, (float) amount / (stain.Amount + amount));
        }

        var total = (byte) Math.Min(byte.MaxValue, stain.Amount + amount);
        var mixed = new ClothingStain(color.RByte, color.GByte, color.BByte, total);
        if (mixed != stain)
            _appearance.SetData(item.Value, ClothingStainVisuals.Stain, mixed, appearance);

        return true;
    }

    public bool CanClean(EntityUid target, CleansForensicsComponent cleaner)
    {
        return cleaner.StainRemoval > 0 && TryComp<AppearanceComponent>(target, out var appearance) &&
               _appearance.TryGetData(target, ClothingStainVisuals.Stain, out ClothingStain _, appearance);
    }

    public void Clean(EntityUid target, CleansForensicsComponent cleaner)
    {
        if (cleaner.StainRemoval == 0 || !TryComp<AppearanceComponent>(target, out var appearance) ||
            !_appearance.TryGetData(target, ClothingStainVisuals.Stain, out ClothingStain stain, appearance))
            return;

        if (cleaner.StainRemoval >= stain.Amount)
            _appearance.RemoveData(target, ClothingStainVisuals.Stain, appearance);
        else
        {
            stain.Amount -= cleaner.StainRemoval;
            _appearance.SetData(target, ClothingStainVisuals.Stain, stain, appearance);
        }
    }
}
