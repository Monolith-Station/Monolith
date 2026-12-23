using Content.Server.Atmos.EntitySystems;

namespace Content.Server.Atmos.Components;

[RegisterComponent, UnsavedComponent, Access(typeof(AtmosphereSystem))]
public sealed partial class PlanetAtmosphereComponent : Component
{
    public const float DefaultOutdoorHalfLife = 4f;

    [DataField]
    public float OutdoorHalfLife = DefaultOutdoorHalfLife;

    public readonly HashSet<TileAtmosphere> OutdoorTiles = new();
    public TimeSpan LastDispersion;
    public float AmbientPressure;
}
