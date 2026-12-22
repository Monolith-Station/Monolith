using Robust.Client.Graphics;
using Robust.Shared.Graphics;

namespace Content.Client.Explosion;

[RegisterComponent]
public sealed partial class ExplosionVisualsTexturesComponent : Component
{
    /// <summary>
    ///     Uid of the client-side point light entity for this explosion.
    /// </summary>
    public EntityUid LightEntity;

    /// <summary>
    ///     How intense an explosion needs to be at a given tile in order to progress to the next fire-intensity RSI state. See also <see cref="FireFrames"/>
    /// </summary>
    public float IntensityPerState;

    /// <summary>
    ///     The textures used for the explosion fire effect. Each fire-state is associated with an explosion
    ///     intensity range, and each stat itself has several textures.
    /// </summary>
    public List<Texture[]> FireFrames = new();

    public Color? FireColor;

    // Mono
    public bool ClassicGraphics;
    public TimeSpan FrontStart;
    public TimeSpan? Finished;
    public float Cooling;
    public float FireStrength = 1f;
    public float LightEnergy;
    public float Radius;
    public Dictionary<EntityUid, System.Numerics.Vector2> FrontOrigins = new();
}
