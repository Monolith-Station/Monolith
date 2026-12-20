using Content.Server._NF.Tools.Components;
using Content.Server.Storage.Components;
using Content.Shared.Access.Systems;
using Content.Shared.Atmos.Piping.Unary.Components;
using Content.Shared.Database;
using Content.Shared.DoAfter;
using Content.Shared.Interaction;
using Content.Shared.Lock;
using Content.Shared.SprayPainter;
using Content.Shared.SprayPainter.Components;
using Content.Shared.Storage.Components;
using Robust.Shared.Prototypes;

namespace Content.Server.SprayPainter;

public sealed partial class SprayPainterSystem
{
    [Dependency] private AccessReaderSystem _access = default!;
    [Dependency] private LockSystem _locks = default!;

    private Dictionary<string, SprayPaintGroupPrototype> _groupsByTarget = new();

    protected override void CacheStyles()
    {
        base.CacheStyles();
        _groupsByTarget.Clear();
        foreach (var group in Proto.EnumeratePrototypes<SprayPaintGroupPrototype>())
        {
            foreach (var target in group.Styles.Keys)
                _groupsByTarget.Add(target.Id, group);
            foreach (var target in group.AdditionalTargets)
                _groupsByTarget.Add(target.Id, group);
        }
    }

    private (SprayPaintGroupPrototype Group, string BaseStyle)? GetGroup(EntityUid target)
    {
        if (MetaData(target).EntityPrototype is not { } proto || !HasComp<AppearanceComponent>(target)
            || TryComp<DisableToolUseComponent>(target, out var disabled) && disabled is
                { Anchoring: true, Prying: true, Screwing: true, Cutting: true, Welding: true }
            || !(HasComp<EntityStorageComponent>(target) || HasComp<GasCanisterComponent>(target)))
            return null;

        if (_groupsByTarget.TryGetValue(proto.ID, out var group))
            return (group, proto.ID);

        if (proto.Parents is [var parent] && proto.TryComp<StorageFillComponent>(out _, Factory)
            && _groupsByTarget.TryGetValue(parent, out group))
            return (group, parent);

        return null;
    }

    private bool CanPaintObject(EntityUid user, EntityUid target, string baseStyle, EntProtoId style)
    {
        if (_locks.IsLocked(target) && (!_locks.CanToggleLock(target, user) || !_access.IsAllowed(user, target)))
        {
            _popups.PopupEntity(Loc.GetString("lock-comp-has-user-access-fail"), target, user);
            return false;
        }

        if (Appearance.TryGetData<string>(target, SprayPaintVisuals.Style, out var current)
            ? current == style.Id
            : baseStyle == style.Id)
        {
            _popups.PopupEntity(Loc.GetString("mono-spray-already-painted"), target, user);
            return false;
        }

        return true;
    }

    private void PaintObject(Entity<SprayPainterComponent> ent, EntityUid target, AfterInteractEvent args)
    {
        if (GetGroup(target) is not { } finish)
            return;

        args.Handled = true;
        var group = finish.Group;
        var style = ent.Comp.GetStyle(group);
        if (!group.Styles.ContainsKey(style) || !CanPaintObject(args.User, target, finish.BaseStyle, style)
            || !CheckPaint(ent, args.User, group.Cost))
            return;

        var paint = new DoAfterArgs(EntityManager, args.User, group.Delay, new SprayPaintObjectDoAfterEvent(style),
            ent, target: target, used: ent)
        {
            BreakOnMove = true,
            BreakOnDamage = true,
            NeedHand = true,
        };
        if (DoAfter.TryStartDoAfter(paint))
            _logs.Add(LogType.Action, LogImpact.Low, $"{ToPrettyString(args.User):user} started painting {ToPrettyString(target):target} as {style.Id} at {Transform(target).Coordinates:targetlocation}");
    }

    private void OnObjectDoAfter(Entity<SprayPainterComponent> ent, ref SprayPaintObjectDoAfterEvent args)
    {
        if (args.Handled || args.Cancelled || args.Target is not { } target || !CanFinishPainting(ent, args.User, target)
            || GetGroup(target) is not { } finish || !finish.Group.Styles.ContainsKey(args.Style)
            || !CanPaintObject(args.User, target, finish.BaseStyle, args.Style)
            || !CheckPaint(ent, args.User, finish.Group.Cost, spend: true))
            return;

        args.Handled = true;
        Appearance.SetData(target, SprayPaintVisuals.Style, args.Style.Id);
        MarkPainted(target, ent.Comp);
        Audio.PlayPvs(ent.Comp.SpraySound, ent);
        _logs.Add(LogType.Action, LogImpact.Low, $"{ToPrettyString(args.User):user} painted {ToPrettyString(target):target} as {args.Style.Id} at {Transform(target).Coordinates:targetlocation}");
    }
}
