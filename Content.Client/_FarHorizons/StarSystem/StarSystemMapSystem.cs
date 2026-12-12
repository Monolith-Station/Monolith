using System.Globalization;
using Content.Shared._FarHorizons.CCVar;
using Content.Shared._FarHorizons.StarSystem;
using Robust.Client.Graphics;
using Robust.Shared.Configuration;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization.Markdown.Mapping;
using Robust.Shared.Serialization.Markdown.Value;

namespace Content.Client._FarHorizons.StarSystem;

public sealed partial class StarSystemMapSystem : SharedStarSystemMapSystem
{
    [Dependency] private IPrototypeManager _protoMan = default!;
    [Dependency] private IOverlayManager _overlayMan = default!;
    [Dependency] private IConfigurationManager _cfg = default!;

    [Dependency] private ITileDefinitionManager _tileDefMan = default!;
    [Dependency] private IClyde _clyde = default!;

    private StarOverlay _starOverlay = default!;
    private PlanetOverlay _planetOverlay = default!;
    private AsteroidBeltOverlay _beltOverlay = default!;
    private StarLightOverlay _starLightOverlay = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<StarSystemMapComponent, AfterAutoHandleStateEvent>(OnStateChanged);
        _starOverlay = new(EntityManager, _protoMan);
        _planetOverlay = new(EntityManager, _protoMan);
        _beltOverlay = new(EntityManager, _protoMan);
        _starLightOverlay = new(EntityManager, _protoMan, _overlayMan, _tileDefMan, _cfg);

        Subs.CVar(_cfg, FHCCVars.RenderStarSystem, EnsureStarSystem, true);
    }

    public override void Shutdown()
    {
        EnsureStarSystem(false);
        base.Shutdown();
    }

    private void EnsureStarSystem(bool enabled)
    {
        if (enabled)
        {
            if (!_overlayMan.HasOverlay<StarOverlay>())
                _overlayMan.AddOverlay(_starOverlay);

            if (!_overlayMan.HasOverlay<PlanetOverlay>())
                _overlayMan.AddOverlay(_planetOverlay);

            if (!_overlayMan.HasOverlay<AsteroidBeltOverlay>())
                _overlayMan.AddOverlay(_beltOverlay);

            if (!_overlayMan.HasOverlay<StarLightOverlay>())
                _overlayMan.AddOverlay(_starLightOverlay);
        }
        else
        {
            if (_overlayMan.HasOverlay<StarOverlay>())
                _overlayMan.RemoveOverlay(_starOverlay);

            if (_overlayMan.HasOverlay<PlanetOverlay>())
                _overlayMan.RemoveOverlay(_planetOverlay);

            if (_overlayMan.HasOverlay<AsteroidBeltOverlay>())
                _overlayMan.RemoveOverlay(_beltOverlay);

            if (_overlayMan.HasOverlay<StarLightOverlay>())
                _overlayMan.RemoveOverlay(_starLightOverlay);

            _starOverlay.ResetShader();
            _planetOverlay.ResetShader();
            _beltOverlay.ResetShader();
        }
    }

    private void OnStateChanged(Entity<StarSystemMapComponent> ent, ref AfterAutoHandleStateEvent args)
    {
        ent.Comp.StarSystem = ent.Comp.System is { } system ? BuildPlanetarySystem(system) : null;
        _starOverlay.ResetShader();
        _planetOverlay.ResetShader();
        _beltOverlay.ResetShader();
        _starLightOverlay.ResetMemory();
    }

    protected override Dictionary<string, (float Parallax, float RadiusScale)> ReadShaderProjections()
    {
        var result = new Dictionary<string, (float, float)>();
        foreach (var shader in _protoMan.EnumeratePrototypes<ShaderPrototype>())
        {
            if (_protoMan.TryGetMapping<ShaderPrototype>(shader.ID, out var mapping) &&
                mapping.TryGet<MappingDataNode>("params", out var parameters) &&
                parameters.TryGet<ValueDataNode>("parallaxFactor", out var parallax) &&
                parameters.TryGet<ValueDataNode>("planetaryRadiusFactor", out var radius) &&
                float.TryParse(parallax.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parallaxValue) &&
                float.TryParse(radius.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var radiusValue))
            {
                result[shader.ID] = (parallaxValue, radiusValue);
            }
        }

        return result;
    }
}
