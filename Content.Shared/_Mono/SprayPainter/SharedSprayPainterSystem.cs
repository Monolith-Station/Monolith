using Content.Shared.Charges.Components;
using Content.Shared.Charges.Systems;
using Content.Shared.Decals;
using Content.Shared.Examine;
using Content.Shared.Interaction;
using Content.Shared.SprayPainter.Components;
using Content.Shared.Verbs;
using Robust.Shared.Network;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Shared.SprayPainter;

public abstract partial class SharedSprayPainterSystem
{
    [Dependency] protected SharedChargesSystem Charges = default!;
    [Dependency] protected SharedInteractionSystem Interaction = default!;
    [Dependency] protected IGameTiming Timing = default!;
    [Dependency] private INetManager _net = default!;

    private void OnStylePicked(Entity<SprayPainterComponent> ent, ref SprayPaintStyleMessage args)
    {
        if (string.IsNullOrEmpty(args.Group.Id) || string.IsNullOrEmpty(args.Style.Id)
            || !Proto.TryIndex(args.Group, out var group) || !group.Styles.ContainsKey(args.Style)
            || ent.Comp.GetStyle(group) == args.Style)
            return;

        if (args.Style == group.DefaultStyle)
            ent.Comp.Styles.Remove(args.Group);
        else
            ent.Comp.Styles[args.Group] = args.Style;
        DirtyField(ent, ent.Comp, nameof(SprayPainterComponent.Styles));
    }

    protected bool CanFinishPainting(EntityUid painter, EntityUid user, EntityUid target)
    {
        return !TerminatingOrDeleted(target) && !EntityManager.IsQueuedForDeletion(target)
            && !TerminatingOrDeleted(painter) && !EntityManager.IsQueuedForDeletion(painter)
            && !TerminatingOrDeleted(user) && !EntityManager.IsQueuedForDeletion(user)
            && Interaction.TryGetUsedEntity(user, out var used) && used == painter
            && Interaction.InRangeAndAccessible(user, target);
    }

    protected bool CheckPaint(EntityUid painter, EntityUid user, int cost, bool spend = false)
    {
        if (cost < 0)
            return false;
        if (cost == 0 || !TryComp<LimitedChargesComponent>(painter, out var charges))
            return true;

        if (Charges.HasInsufficientCharges(painter, cost, charges))
        {
            if (_net.IsServer)
                _popup.PopupEntity(Loc.GetString("mono-spray-empty"), painter, user);
            return false;
        }

        if (spend)
            Charges.UseCharges(painter, cost, charges);
        return true;
    }

    protected void MarkPainted(EntityUid target, SprayPainterComponent painter)
    {
        if (painter.FreshPaintDuration <= TimeSpan.Zero)
            return;

        var painted = EnsureComp<PaintedComponent>(target);
        painted.DryTime = Timing.CurTime + painter.FreshPaintDuration;
        Dirty(target, painted);
    }

    private void OnPaintedExamined(Entity<PaintedComponent> ent, ref ExaminedEvent args)
    {
        if (args.IsInDetailsRange && Timing.CurTime < ent.Comp.DryTime)
            args.PushText(Loc.GetString("mono-spray-fresh"));
    }

    public static bool CanPaintDecal(DecalPrototype decal)
    {
        return (decal.Tags.Contains("station") || decal.Tags.Contains("markings")) && !decal.Tags.Contains("dirty");
    }

    private void OnDecalSettings(Entity<SprayPainterComponent> ent, ref SprayPainterDecalMessage args)
    {
        var settings = args.ApplyTo(ent.Comp.Decals);
        if (settings == ent.Comp.Decals || string.IsNullOrEmpty(settings.Prototype.Id)
            || !Proto.TryIndex<DecalPrototype>(settings.Prototype, out var decal) || !CanPaintDecal(decal))
            return;

        if (settings.Tint is { } tint && !(tint.R is >= 0 and <= 1 && tint.G is >= 0 and <= 1
            && tint.B is >= 0 and <= 1 && tint.A is >= 0 and <= 1))
            return;

        ent.Comp.Decals = settings;
        DirtyField(ent, ent.Comp, nameof(SprayPainterComponent.Decals));
    }

    private void OnDecalVerb(Entity<SprayPainterComponent> ent, ref GetVerbsEvent<AlternativeVerb> args)
    {
        if (!args.CanAccess || !args.CanInteract || args.Hands == null)
            return;

        var user = args.User;
        var next = ent.Comp.DecalMode switch
        {
            DecalPaintMode.Off => DecalPaintMode.Add,
            DecalPaintMode.Add => DecalPaintMode.Remove,
            _ => DecalPaintMode.Off,
        };
        args.Verbs.Add(new AlternativeVerb
        {
            Text = DecalModeText(next),
            Act = () =>
            {
                ent.Comp.DecalMode = next;
                DirtyField(ent, ent.Comp, nameof(SprayPainterComponent.DecalMode));
                if (ent.Comp.Decals.Sample)
                {
                    ent.Comp.Decals.Sample = false;
                    DirtyField(ent, ent.Comp, nameof(SprayPainterComponent.Decals));
                }
                Audio.PlayPredicted(ent.Comp.DecalModeSound, ent, user);
            },
        });
    }

    public static string DecalModeText(DecalPaintMode mode) => Robust.Shared.Localization.Loc.GetString(mode switch
    {
        DecalPaintMode.Add => "mono-spray-decal-add",
        DecalPaintMode.Remove => "mono-spray-decal-remove",
        _ => "mono-spray-decal-off",
    });
}
