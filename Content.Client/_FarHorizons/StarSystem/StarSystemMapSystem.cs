using Content.Shared._FarHorizons.CCVar;
using Content.Shared._FarHorizons.StarSystem;
using Robust.Client.Graphics;
using Robust.Shared.Configuration;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;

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

        _cfg.OnValueChanged(FHCCVars.RenderStarSystem, EnsureStarSystem, true);
    }

    // Mono Start
    public override void Shutdown()
    {
        _cfg.UnsubValueChanged(FHCCVars.RenderStarSystem, EnsureStarSystem);
        EnsureStarSystem(false);
        base.Shutdown();
    }
    // Mono End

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
}
