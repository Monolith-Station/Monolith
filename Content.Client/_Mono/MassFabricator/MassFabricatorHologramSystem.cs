using System.Linq;
using System.Numerics;
using Content.Shared._Mono.MassFabricator;
using Content.Shared.Maps;
using Robust.Client.GameObjects;
using Content.Client.IconSmoothing;
using Content.Client.Clickable;
using Content.Client.Graphics;
using Content.Client.DoAfter;
using Robust.Client.Graphics;
using Robust.Client.ResourceManagement;
using Robust.Shared.ContentPack;
using Robust.Shared.GameStates;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization.Manager;
using Robust.Shared.Timing;

namespace Content.Client._Mono.MassFabricator;

public sealed partial class MassFabricatorHologramSystem : EntitySystem
{
    private const string PlanShader = "MonoMassFabricatorPlan";
    private const float IdleOpacity = 0.42f;

    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private IResourceCache _resources = default!;
    [Dependency] private ISerializationManager _serialization = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private DoAfterSystem _doAfter = default!;

    private SpriteSystem _sprites = default!;
    private MassFabricatorClientSystem _fabricator = default!;

    public override void Initialize()
    {
        base.Initialize();
        _sprites = EntityManager.System<SpriteSystem>();
        _fabricator = EntityManager.System<MassFabricatorClientSystem>();
        SubscribeLocalEvent<MassFabricatorHologramComponent, ComponentStartup>(OnStartup);
        SubscribeLocalEvent<MassFabricatorHologramComponent, AfterAutoHandleStateEvent>(OnState);
        SubscribeLocalEvent<MassFabricatorHologramComponent, BeforePostShaderRenderEvent>(OnShaderRender);
    }

    public override void FrameUpdate(float frameTime)
    {
        var plans = EntityQueryEnumerator<MassFabricatorHologramComponent, SpriteComponent>();
        while (plans.MoveNext(out var uid, out var plan, out var sprite))
        {
            if (plan.Kind == MassFabricatorBlueprintKind.Entity)
                UpdateEntityFlashDepth(uid, plan, sprite);
        }
    }

    private void UpdateEntityFlashDepth(EntityUid uid, MassFabricatorHologramComponent plan, SpriteComponent sprite)
    {
        if (plan.PrintState == MassFabricatorPrintState.Fading)
        {
            if (plan.PreFlashDrawDepth != null)
                return;

            plan.PreFlashDrawDepth = sprite.DrawDepth;
            _sprites.SetDrawDepth((uid, sprite),
                Math.Max((int) Content.Shared.DrawDepth.DrawDepth.Effects, sprite.DrawDepth + 1));
        }
        else if (plan.PreFlashDrawDepth is { } originalDepth)
        {
            _sprites.SetDrawDepth((uid, sprite), originalDepth);
            plan.PreFlashDrawDepth = null;
        }
    }

    private void OnStartup(Entity<MassFabricatorHologramComponent> ent, ref ComponentStartup args) =>
        ShowPlan(ent.Owner);

    private void OnState(Entity<MassFabricatorHologramComponent> ent, ref AfterAutoHandleStateEvent args)
    {
        if (ent.Comp.Running)
            ShowPlan(ent.Owner);
    }

    public void ShowPlan(EntityUid uid)
    {
        if (HasComp<SpriteComponent>(uid) || !TryComp<MassFabricatorHologramComponent>(uid, out var plan) ||
            plan.Target.Length == 0)
            return;

        var target = plan.Target;
        if (plan.Kind == MassFabricatorBlueprintKind.Entity &&
            _prototypes.TryIndex<EntityPrototype>(target, out var prototype))
        {
            SpriteComponent sprite;
            prototype.TryGetComponent<SpriteComponent>(out var template, Factory);
            if (prototype.TryGetComponent<IconSmoothComponent>(out _, Factory))
            {
                sprite = AddComp<SpriteComponent>(uid);
                if (template != null)
                    _sprites.SetDrawDepth((uid, sprite), template.DrawDepth);
                _sprites.AddTextureLayer((uid, sprite), _sprites.GetPrototypeIcon(prototype).Default);
                Comp<ClickableComponent>(uid).Bounds = new ClickableComponent.DirBoundData
                {
                    All = sprite.Bounds,
                };
            }
            else if (template != null)
            {
                sprite = _serialization.CreateCopy(template, notNullableOverride: true);
                AddComp(uid, sprite);
            }
            else
                sprite = AddComp<SpriteComponent>(uid);

            if (!sprite.AllLayers.Any(layer => layer.Visible && (layer.Texture != null || layer.RsiState.IsValid)))
                _sprites.AddTextureLayer((uid, sprite), _sprites.GetPrototypeIcon(prototype).Default);

            ApplyShader(uid, sprite);
        }
        else if (plan.Kind == MassFabricatorBlueprintKind.Tile &&
                 _prototypes.TryIndex<ContentTileDefinition>(target, out var tile) && tile.Sprite is { } path)
        {
            var sprite = AddComp<SpriteComponent>(uid);
            _sprites.SetDrawDepth((uid, sprite), (int) Content.Shared.DrawDepth.DrawDepth.FloorTiles);
            var texture = _resources.GetResource<TextureResource>(path).Texture;
            _sprites.AddTextureLayer((uid, sprite), texture);
            ApplyShader(uid, sprite);
        }
    }

    private void ApplyShader(EntityUid uid, SpriteComponent sprite)
    {
        var shader = _prototypes.Index<ShaderPrototype>(PlanShader).InstanceUnique();
        shader.SetParameter("texHeight", (float) sprite.AllLayers.Max(layer => layer.PixelSize.Y));
        for (var i = 0; i < sprite.AllLayers.Count(); i++)
            sprite.LayerSetShader(i, "unshaded");
        _sprites.SetPostShader(sprite, new SpriteComponent.PostShaderArgs(PlanShader, shader)
        {
            Before = ContentPostShaderIds.BeforeOutlines,
            RaiseShaderEvent = true,
        });
        _sprites.SetVisible((uid, sprite), true);
    }

    private float PrintProgress(Entity<MassFabricatorHologramComponent> ent)
    {
        var plan = ent.Comp;
        if (plan.Printer != null &&
            _doAfter.TryFindActiveDoAfter<MassFabricatorPrintDoAfterEvent>(ent.Owner, out _, out _, out var progress))
            return progress;

        return plan.PrintDuration <= TimeSpan.Zero ? 1f : (float) ((_timing.CurTime - plan.PrintStarted) / plan.PrintDuration);
    }

    private void OnShaderRender(Entity<MassFabricatorHologramComponent> ent, ref BeforePostShaderRenderEvent args)
    {
        if (args.Id != PlanShader)
            return;

        var erase = EntityManager.System<MassFabricatorEraseSystem>().IsHighlighted(ent.Owner);
        var blue = new Vector3(0.12f, 0.38f, 0.85f);
        var brightBlue = new Vector3(0.15f, 0.43f, 0.9f);
        var first = erase ? new Vector3(1f, 0.08f, 0.08f) : blue;
        var second = erase ? new Vector3(1f, 0.16f, 0.16f) : brightBlue;
        var removed = TryComp<MassFabricatorComponent>(ent.Comp.Fabricator, out var fabricator) &&
            !fabricator.HasBlueprint(ent.Comp.Blueprint);
        if (!erase && (removed || ent.Comp.Unsupported || ent.Comp.NoWaveStart))
        {
            first = new Vector3(1f, 0.32f, 0.04f);
            second = new Vector3(1f, 0.65f, 0.15f);
        }
        else if (!erase && _fabricator.NeedsWave(ent.Comp))
        {
            first = new Vector3(1f, 0.82f, 0.04f);
            second = new Vector3(1f, 1f, 0.38f);
        }
        var alpha = IdleOpacity;
        var flash = 0f;
        if (ent.Comp.PrintState == MassFabricatorPrintState.Fading)
        {
            var elapsed = (float) (_timing.CurTime - ent.Comp.PrintEnds).TotalSeconds;
            var fade = Math.Clamp(elapsed / MassFabricatorHologramComponent.FadeSeconds, 0f, 1f);
            first = new Vector3(0.8f, 0.85f, 0.95f);
            second = Vector3.One;
            alpha = 1f - fade;
            flash = alpha;
        }
        else if (ent.Comp.PrintState == MassFabricatorPrintState.Printing)
        {
            var progress = PrintProgress(ent);
            if (!removed)
            {
                first = blue;
                second = brightBlue;
            }
            alpha = IdleOpacity + (1f - IdleOpacity) * Math.Clamp(progress, 0f, 1f);
        }

        args.Shader.SetParameter("color1", first);
        args.Shader.SetParameter("color2", second);
        args.Shader.SetParameter("opacity", alpha);
        args.Shader.SetParameter("flash", flash);
        args.Shader.SetParameter("t", (float) (_timing.CurTime.TotalSeconds % 16) * 0.125f);
    }
}
