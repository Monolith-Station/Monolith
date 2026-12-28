using Content.Shared.Explosion;
using Content.Shared.Explosion.Components;
using Robust.Client.Graphics;
using Robust.Client.ResourceManagement;
using Robust.Shared.GameStates;
using Robust.Shared.Graphics.RSI;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing; // Mono
using Robust.Shared.Configuration; // Mono
using Content.Client._Mono.Explosion; // Mono

namespace Content.Client.Explosion;

/// <summary>
///     This system is responsible for showing the client-side explosion effects (light source & fire-overlay).
/// </summary>
public sealed partial class ExplosionOverlaySystem : EntitySystem
{
    [Dependency] private IPrototypeManager _protoMan = default!;
    [Dependency] private IResourceCache _resCache = default!;
    [Dependency] private IOverlayManager _overlayMan = default!;
    [Dependency] private SharedPointLightSystem _lights = default!;
    [Dependency] private SharedMapSystem _maps = default!;
    [Dependency] private SharedAppearanceSystem _appearance = default!;
    [Dependency] private IGameTiming _timing = default!; // Mono
    [Dependency] private IConfigurationManager _config = default!; // Mono
    // Mono Start
    private ExplosionOverlay _overlay = default!;
    private ExplosionShockwaveOverlay _shockwave = default!;
    // Mono End

    public override void Initialize()
    {
        base.Initialize();
        UpdatesOutsidePrediction = true; // Mono

        SubscribeLocalEvent<ExplosionVisualsComponent, ComponentInit>(OnExplosionInit);
        SubscribeLocalEvent<ExplosionVisualsComponent, EntityTerminatingEvent>(OnCompRemove); // Mono
        SubscribeLocalEvent<ExplosionVisualsComponent, ComponentHandleState>(OnExplosionHandleState);
        // Mono Start
        _overlay = new ExplosionOverlay(_appearance);
        _overlayMan.AddOverlay(_overlay);
        _shockwave = new ExplosionShockwaveOverlay(_appearance);
        _overlayMan.AddOverlay(_shockwave);
        // Mono End
    }

    private void OnExplosionHandleState(EntityUid uid, ExplosionVisualsComponent component, ref ComponentHandleState args)
    {
        if (args.Current is not ExplosionVisualsState state)
            return;

        component.Epicenter = state.Epicenter;
        component.SpaceTiles = state.SpaceTiles;
        component.Tiles.Clear();

        foreach (var (nent, data) in state.Tiles)
        {
            component.Tiles[GetEntity(nent)] = data;
        }

        component.Intensity = state.Intensity;
        component.ExplosionType = state.ExplosionType;
        component.SpaceMatrix = state.SpaceMatrix;
        component.SpaceTileSize = state.SpaceTileSize;
    }

    private void OnCompRemove(EntityUid uid, ExplosionVisualsComponent component, EntityTerminatingEvent args) // Mono
    {
        if (TryComp(uid, out ExplosionVisualsTexturesComponent? textures) && !Deleted(textures.LightEntity))
            QueueDel(textures.LightEntity);
    }

    private void OnExplosionInit(EntityUid uid, ExplosionVisualsComponent component, ComponentInit args)
    {
        // Mono
        var textures = EnsureComp<ExplosionVisualsTexturesComponent>(uid);
        textures.ClassicGraphics = _config.GetCVar(ExplosionCVars.ClassicGraphics);
        textures.FrontStart = _timing.CurTime;
        var area = 0;
        foreach (var layer in component.Tiles.Values)
        {
            foreach (var ring in layer.Values)
                area += ring.Count;
        }
        if (component.SpaceTiles != null)
        {
            foreach (var ring in component.SpaceTiles.Values)
                area += ring.Count;
        }
        textures.Radius = MathF.Max(1f, MathF.Sqrt(area / MathF.PI));

        if (!_protoMan.TryIndex(component.ExplosionType, out ExplosionPrototype? type))
        {
            return;
        }

        // Map may have been deleted.
        if (_maps.MapExists(component.Epicenter.MapId))
        {
            // spawn in a client-side light source at the epicenter
            var lightEntity = Spawn("ExplosionLight", component.Epicenter);
            var light = _lights.EnsureLight(lightEntity);

            _lights.SetRadius(lightEntity, component.Intensity.Count, light);
            // Mono
            textures.LightEnergy = MathF.Min(6f, MathF.Sqrt(component.Intensity.Count));
            _lights.SetEnergy(lightEntity, textures.LightEnergy, light);
            var lightColor = textures.ClassicGraphics || type.FireColor == null ? type.LightColor : Color.InterpolateBetween(type.LightColor, Color.Gray, 0.32f);
            _lights.SetColor(lightEntity, lightColor, light);
            textures.LightEntity = lightEntity;
        }


        textures.FireColor = type.FireColor;
        textures.IntensityPerState = type.IntensityPerState;

        var fireRsi = _resCache.GetResource<RSIResource>(type.TexturePath).RSI;
        foreach (var state in fireRsi)
        {
            textures.FireFrames.Add(state.GetFrames(RsiDirection.South));
            if (textures.FireFrames.Count == type.FireStates)
                break;
        }
    }

    // Mono
    public override void Update(float frameTime)
    {
        base.Update(frameTime);
        var query = EntityQueryEnumerator<ExplosionVisualsComponent, ExplosionVisualsTexturesComponent>();
        while (query.MoveNext(out var uid, out var visuals, out var textures))
        {
            if (textures.ClassicGraphics || textures.Cooling >= 1f)
                continue;

            if (textures.Finished == null)
            {
                if (!_appearance.TryGetData(uid, ExplosionAppearanceData.Progress, out int index) || index < visuals.Intensity.Count - 1)
                    continue;
                textures.Finished = _timing.CurTime;
            }

            var duration = MathHelper.Lerp(0.55f, 0.8f, Math.Clamp(textures.Radius / 24f, 0f, 1f));
            textures.Cooling = Math.Clamp((float) (_timing.CurTime - textures.Finished.Value).TotalSeconds / duration, 0f, 1f);
            var fade = Math.Clamp((textures.Cooling - 0.18f) / 0.42f, 0f, 1f); // Mono
            textures.FireStrength = 1f - fade * fade * (3f - 2f * fade);
            if (textures.LightEnergy <= 0f || TerminatingOrDeleted(textures.LightEntity))
                continue;
            if (textures.FireStrength <= 0f)
            {
                QueueDel(textures.LightEntity);
                textures.LightEnergy = 0f;
                continue;
            }
            _lights.SetEnergy(textures.LightEntity, textures.LightEnergy * textures.FireStrength);
        }
    }

    public override void Shutdown()
    {
        base.Shutdown();
        // Mono Start
        _overlayMan.RemoveOverlay(_overlay);
        _overlay.Dispose();
        _overlayMan.RemoveOverlay(_shockwave);
        _shockwave.Dispose();
        // Mono End
    }
}
