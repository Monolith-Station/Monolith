using Content.Shared.Parallax.Biomes;
using Robust.Client.GameStates;
using Robust.Client.Graphics;

namespace Content.Client.Parallax;

public sealed class BiomeSystem : SharedBiomeSystem
{
    [Dependency] private IClientGameStateManager _states = default!;
    [Dependency] private IEyeManager _eyes = default!;

    public override void Initialize()
    {
        base.Initialize();
        _states.GameStateApplied += OnGameStateApplied;
    }

    public override void Shutdown()
    {
        _states.GameStateApplied -= OnGameStateApplied;
        base.Shutdown();
    }

    private void OnGameStateApplied(GameStateAppliedArgs args) =>
        PredictTerrain(_eyes.CurrentEye.Position, _states.IsPredictionEnabled);
}
