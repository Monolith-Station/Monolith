using Content.Shared.Administration.Logs;
using Content.Shared.Database;
using Content.Shared.DoAfter;
using Content.Shared.Doors.Components;
using Content.Shared.Examine; // Mono
using Content.Shared.Interaction;
using Content.Shared.Popups;
using Content.Shared.SprayPainter.Components;
using Content.Shared.SprayPainter.Prototypes;
using Content.Shared.Verbs; // Mono
using Robust.Shared.Audio.Systems;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization.Markdown.Value; // Mono
using System.Linq;

namespace Content.Shared.SprayPainter;

/// <summary>
/// System for painting airlocks using a spray painter.
/// Pipes are handled serverside since AtmosPipeColorSystem is server only.
/// </summary>
public abstract partial class SharedSprayPainterSystem : EntitySystem
{
    [Dependency] protected IPrototypeManager Proto = default!;
    [Dependency] private   ISharedAdminLogManager _adminLogger = default!;
    [Dependency] protected SharedAppearanceSystem Appearance = default!;
    [Dependency] protected SharedAudioSystem Audio = default!;
    [Dependency] protected SharedDoAfterSystem DoAfter = default!;
    [Dependency] private   SharedPopupSystem _popup = default!;

    public List<AirlockStyle> Styles { get; private set; } = new();
    public List<AirlockGroupPrototype> Groups { get; private set; } = new();

    private static readonly ProtoId<AirlockDepartmentsPrototype> Departments = "Departments";

    public override void Initialize()
    {
        base.Initialize();

        CacheStyles();

        // Mono Start
        SubscribeLocalEvent<PaintedComponent, ExaminedEvent>(OnPaintedExamined);
        SubscribeLocalEvent<SprayPainterComponent, GetVerbsEvent<AlternativeVerb>>(OnDecalVerb);
        // Mono End
        SubscribeLocalEvent<SprayPainterComponent, MapInitEvent>(OnMapInit);
        SubscribeLocalEvent<SprayPainterComponent, SprayPainterDoorDoAfterEvent>(OnDoorDoAfter);
        Subs.BuiEvents<SprayPainterComponent>(SprayPainterUiKey.Key, subs =>
        {
            // Mono Start
            subs.Event<SprayPainterDecalMessage>(OnDecalSettings);
            subs.Event<SprayPaintStyleMessage>(OnStylePicked);
            // Mono End
            subs.Event<SprayPainterSpritePickedMessage>(OnSpritePicked);
            subs.Event<SprayPainterColorPickedMessage>(OnColorPicked);
        });

        SubscribeLocalEvent<PaintableAirlockComponent, InteractUsingEvent>(OnAirlockInteract);

        SubscribeLocalEvent<PrototypesReloadedEventArgs>(OnPrototypesReloaded);
    }

    private void OnMapInit(Entity<SprayPainterComponent> ent, ref MapInitEvent args)
    {
        if (ent.Comp.ColorPalette.Count == 0)
            return;

        SetColor(ent, ent.Comp.ColorPalette.First().Key);
    }

    // Mono
    private void OnDoorDoAfter(Entity<SprayPainterComponent> ent, ref SprayPainterDoorDoAfterEvent args)
    {
        if (args.Handled || args.Cancelled)
            return;

        if (args.Args.Target is not {} target)
            return;

        if (!TryComp<PaintableAirlockComponent>(target, out var airlock)
            || !Proto.TryIndex(airlock.Group, out var group) || !group.StylePaths.ContainsValue(args.Sprite)
            || !CanFinishPainting(ent, args.User, target)
            || IsSameStyle(target, airlock, args.Sprite, args.Department)
            || !CheckPaint(ent, args.User, ent.Comp.AirlockCost, spend: true))
            return;

        airlock.Department = args.Department;
        Dirty(target, airlock);

        Audio.PlayPredicted(ent.Comp.SpraySound, ent, args.Args.User);
        Appearance.SetData(target, DoorVisuals.BaseRSI, args.Sprite);
        MarkPainted(target, ent.Comp);
        _adminLogger.Add(LogType.Action, LogImpact.Low, $"{ToPrettyString(args.Args.User):user} painted {ToPrettyString(args.Args.Target.Value):target}");

        args.Handled = true;
    }

    #region UI messages

    private void OnColorPicked(Entity<SprayPainterComponent> ent, ref SprayPainterColorPickedMessage args)
    {
        SetColor(ent, args.Key);
    }

    private void OnSpritePicked(Entity<SprayPainterComponent> ent, ref SprayPainterSpritePickedMessage args)
    {
        // Mono
        if ((uint) args.Index >= Styles.Count || args.Index == ent.Comp.Index)
            return;

        ent.Comp.Index = args.Index;
        DirtyField(ent, ent.Comp, nameof(SprayPainterComponent.Index)); // Mono
    }

    private void SetColor(Entity<SprayPainterComponent> ent, string? paletteKey)
    {
        if (paletteKey == null || paletteKey == ent.Comp.PickedColor)
            return;

        if (!ent.Comp.ColorPalette.ContainsKey(paletteKey))
            return;

        ent.Comp.PickedColor = paletteKey;
        DirtyField(ent, ent.Comp, nameof(SprayPainterComponent.PickedColor)); // Mono
    }

    #endregion

    // Mono
    private bool IsSameStyle(EntityUid target, PaintableAirlockComponent airlock, string sprite, string? department)
    {
        if (airlock.Department?.Id != department)
            return false;

        if (Appearance.TryGetData<string>(target, DoorVisuals.BaseRSI, out var current))
            return current == sprite;

        if (MetaData(target).EntityPrototype is not { } proto)
            return false;

        foreach (var source in Proto.EnumerateParents(proto, includeSelf: true))
        {
            if (Proto.GetPrototypeData(source).TryGetValue("Sprite", out var data) &&
                data.TryGet<ValueDataNode>("sprite", out var path))
                return path.Value == sprite;
        }

        return false;
    }

    // Mono
    private void OnAirlockInteract(Entity<PaintableAirlockComponent> ent, ref InteractUsingEvent args)
    {
        if (args.Handled)
            return;

        if (!TryComp<SprayPainterComponent>(args.Used, out var painter))
            return;

        if ((uint) painter.Index >= Styles.Count || !Proto.TryIndex(ent.Comp.Group, out var group)
            || !CheckPaint(args.Used, args.User, painter.AirlockCost))
            return;

        var style = Styles[painter.Index];
        if (!group.StylePaths.TryGetValue(style.Name, out var sprite))
        {
            string msg = Loc.GetString("spray-painter-style-not-available");
            _popup.PopupClient(msg, args.User, args.User);
            return;
        }

        if (IsSameStyle(ent, ent.Comp, sprite, style.Department))
        {
            args.Handled = true;
            _popup.PopupClient(Loc.GetString("mono-spray-already-painted"), args.User, args.User);
            return;
        }

        var doAfterEventArgs = new DoAfterArgs(EntityManager, args.User, painter.AirlockSprayTime, new SprayPainterDoorDoAfterEvent(sprite, style.Department), args.Used, target: ent, used: args.Used)
        {
            BreakOnMove = true,
            BreakOnDamage = true,
            NeedHand = true,
        };
        if (!DoAfter.TryStartDoAfter(doAfterEventArgs, out var id))
            return;

        args.Handled = true;

        // Log the attempt
        _adminLogger.Add(LogType.Action, LogImpact.Low, $"{ToPrettyString(args.User):user} is painting {ToPrettyString(ent):target} to '{style.Name}' at {Transform(ent).Coordinates:targetlocation}");
    }

    #region Style caching

    // Mono
    protected virtual void OnPrototypesReloaded(PrototypesReloadedEventArgs args)
    {
        if (!args.WasModified<AirlockGroupPrototype>() && !args.WasModified<AirlockDepartmentsPrototype>()
            && !args.WasModified<SprayPaintGroupPrototype>())
            return;

        Styles.Clear();
        Groups.Clear();
        CacheStyles();

        // style index might be invalid now so check them all
        var max = Math.Max(0, Styles.Count - 1);
        var query = AllEntityQuery<SprayPainterComponent>();
        while (query.MoveNext(out var uid, out var comp))
        {
            if (comp.Index < 0 || comp.Index > max)
            {
                comp.Index = max;
                DirtyField(uid, comp, nameof(SprayPainterComponent.Index));
            }
        }
    }

    protected virtual void CacheStyles()
    {
        // collect every style's name
        var names = new SortedSet<string>(StringComparer.Ordinal); // Mono: use the same indices on every client
        foreach (var group in Proto.EnumeratePrototypes<AirlockGroupPrototype>())
        {
            Groups.Add(group);
            foreach (var style in group.StylePaths.Keys)
            {
                names.Add(style);
            }
        }

        // get their department ids too for the final style list
        var departments = Proto.Index<AirlockDepartmentsPrototype>(Departments);
        Styles.Capacity = names.Count;
        foreach (var name in names)
        {
            departments.Departments.TryGetValue(name, out var department);
            Styles.Add(new AirlockStyle(name, department));
        }
    }

    #endregion
}

public record struct AirlockStyle(string Name, string? Department);
