using System.Numerics;
using Content.Server.Forensics;
using Content.Shared._Mono.Clothing;
using Content.Shared.Chemistry.Components;
using Content.Shared.Clothing.Components;
using Content.Shared.Examine;
using Content.Shared.FixedPoint;
using Content.Shared.Inventory;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Server._Mono.Clothing;

[RegisterComponent]
public sealed partial class ClothingStainDecayComponent : Component
{
    public TimeSpan Start;
    public TimeSpan Lifetime;
    public byte InitialAmount;
    public byte LastAmount;
}

public sealed partial class ClothingStainSystem : EntitySystem
{
    [Dependency] private SharedAppearanceSystem _appearance = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private ShotSplatterSystem _splatter = default!;
    [Dependency] private InventorySystem _inventory = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private IGameTiming _timing = default!;

    private TimeSpan _nextFade;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<ClothingComponent, ExaminedEvent>(OnExamined);
        SubscribeLocalEvent<ClothingStainDecayComponent, EntityUnpausedEvent>(OnUnpaused);
    }

    private void OnUnpaused(Entity<ClothingStainDecayComponent> ent, ref EntityUnpausedEvent args)
    {
        ent.Comp.Start += args.PausedTime;
    }

    private byte Remaining(ClothingStainDecayComponent decay)
    {
        if (decay.Lifetime <= TimeSpan.Zero)
            return 0;

        var elapsed = (_timing.CurTime - decay.Start) / decay.Lifetime;
        return (byte) Math.Ceiling(decay.InitialAmount * Math.Clamp(1 - elapsed, 0, 1));
    }

    public override void Update(float frameTime)
    {
        if (_timing.CurTime < _nextFade)
            return;

        _nextFade = _timing.CurTime + TimeSpan.FromSeconds(30);
        var query = EntityQueryEnumerator<ClothingStainDecayComponent, AppearanceComponent>();
        while (query.MoveNext(out var uid, out var decay, out var appearance))
        {
            var amount = Remaining(decay);
            if (amount > 0 && decay.LastAmount - amount < Math.Max(1, decay.InitialAmount / 24))
                continue;

            if (!_appearance.TryGetData(uid, ClothingStainVisuals.Stain, out ClothingStain stain, appearance) || amount == 0)
            {
                if (stain.Amount > 0)
                    _appearance.RemoveData(uid, ClothingStainVisuals.Stain, appearance);
                RemComp<ClothingStainDecayComponent>(uid);
                continue;
            }

            decay.LastAmount = stain.Amount = amount;
            _appearance.SetData(uid, ClothingStainVisuals.Stain, stain, appearance);
        }
    }

    private void OnExamined(Entity<ClothingComponent> ent, ref ExaminedEvent args)
    {
        if (args.IsInDetailsRange && TryComp<AppearanceComponent>(ent, out var appearance) &&
            _appearance.TryGetData(ent, ClothingStainVisuals.Stain, out ClothingStain stain, appearance) && stain.Amount > 0)
            args.PushText(Loc.GetString("clothing-stain-examine"));
    }

    public void OnBloodSpill(EntityUid wearer, Solution blood)
    {
        if (!TryComp<ClothingStainSourceComponent>(wearer, out var source) || source.FullBloodVolume <= 0 ||
            !TryGetPigment(source, blood, out var color, out _, out var pigment))
            return;

        var volume = FixedPoint2.Min(blood.Volume, FixedPoint2.New(pigment));
        var scaled = (long) volume.Value * byte.MaxValue + source.BloodStainRemainder;
        var (amount, remainder) = Math.DivRem(scaled, source.FullBloodVolume.Value);
        source.BloodStainRemainder = (int) remainder;
        if (amount > 0)
            StainTorso((wearer, source), color, (byte) Math.Min(amount, byte.MaxValue), allLayers: true);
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

    public bool TryGetPigment(ClothingStainSourceComponent source, Solution solution, out Color color, out float strength)
    {
        return TryGetPigment(source, solution, out color, out strength, out _);
    }

    private bool TryGetPigment(ClothingStainSourceComponent source, Solution solution, out Color color, out float strength, out float pigment)
    {
        color = default;
        strength = 0;
        pigment = 0;
        if (solution.Volume <= 0)
            return false;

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

        foreach (var slot in wearer.Comp.GearSlots)
            StainSlot(wearer, slot, color, amount);
    }

    private bool StainSlot(Entity<ClothingStainSourceComponent> wearer, string slot, Color color, byte amount)
    {
        if (amount == 0 || !_inventory.TryGetSlotEntity(wearer, slot, out var item) || !HasComp<ClothingComponent>(item))
            return false;

        var appearance = EnsureComp<AppearanceComponent>(item.Value);
        var decay = EnsureComp<ClothingStainDecayComponent>(item.Value);
        var remaining = Remaining(decay);
        _appearance.TryGetData(item.Value, ClothingStainVisuals.Stain, out ClothingStain stain, appearance);
        if (remaining > 0 && (stain.Red != color.RByte || stain.Green != color.GByte || stain.Blue != color.BByte))
        {
            var previous = new Color(stain.Red, stain.Green, stain.Blue);
            color = Color.InterpolateBetween(previous, color, (float) amount / (remaining + amount));
        }

        var total = (byte) Math.Min(byte.MaxValue, remaining + amount);
        decay.Start = _timing.CurTime;
        decay.Lifetime = wearer.Comp.StainLifetime;
        decay.InitialAmount = decay.LastAmount = total;
        var mixed = new ClothingStain(color.RByte, color.GByte, color.BByte, total);
        if (mixed != stain)
            _appearance.SetData(item.Value, ClothingStainVisuals.Stain, mixed, appearance);

        return true;
    }

    private bool CanReachMark(EntityUid user, EntityUid target, ShotSplatterComponent mark, out Vector2 observer)
    {
        observer = Vector2.Zero;
        if (mark.WallMarks.Length == 0)
            return true;

        observer = ShotSplatterComponent.GetObserverOffset(_transform, Transform(target), _transform.GetMapCoordinates(user));
        foreach (var layer in mark.WallMarks)
        {
            if (layer.Expires > _timing.CurTime && layer.IsFacing(observer))
                return true;
        }
        return false;
    }

    public bool CanClean(EntityUid user, EntityUid target, CleansForensicsComponent cleaner)
    {
        return cleaner.StainRemoval > 0 && (TryComp<ShotSplatterComponent>(target, out var mark) && CanReachMark(user, target, mark, out _) ||
               TryComp<AppearanceComponent>(target, out var appearance) &&
               _appearance.TryGetData(target, ClothingStainVisuals.Stain, out ClothingStain _, appearance));
    }

    public void Clean(EntityUid user, EntityUid target, CleansForensicsComponent cleaner)
    {
        if (cleaner.StainRemoval == 0)
            return;

        if (TryComp<ShotSplatterComponent>(target, out var mark) && CanReachMark(user, target, mark, out var observer))
        {
            if (TryComp<WallRunoffComponent>(target, out var runoff))
                _splatter.CleanWall(target, runoff, mark, observer);
            else
            {
                RemComp(target, mark);
                if (HasComp<DrySplatterComponent>(target))
                    QueueDel(target);
            }
        }

        if (!TryComp<AppearanceComponent>(target, out var appearance) ||
            !_appearance.TryGetData(target, ClothingStainVisuals.Stain, out ClothingStain stain, appearance))
            return;

        if (TryComp<ClothingStainDecayComponent>(target, out var decay))
            stain.Amount = Remaining(decay);

        if (cleaner.StainRemoval >= stain.Amount)
        {
            _appearance.RemoveData(target, ClothingStainVisuals.Stain, appearance);
            RemComp<ClothingStainDecayComponent>(target);
        }
        else
        {
            stain.Amount -= cleaner.StainRemoval;
            if (decay != null)
            {
                decay.Lifetime -= _timing.CurTime - decay.Start;
                decay.Start = _timing.CurTime;
                decay.InitialAmount = decay.LastAmount = stain.Amount;
            }
            _appearance.SetData(target, ClothingStainVisuals.Stain, stain, appearance);
        }
    }
}
