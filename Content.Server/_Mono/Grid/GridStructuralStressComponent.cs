using System.Numerics;
using Content.Shared._Mono.Grid;
using Content.Shared._Mono.Radar;

namespace Content.Server._Mono.Grid;

[RegisterComponent]
public sealed partial class GridStructuralStressComponent : Component
{
    public float Stress;
    public Vector2 LastImpact;
    public TimeSpan NextResponse;
    public TimeSpan NextShieldSound;
    public EntityUid Shield;
    public List<ShieldContact> Contacts = new();
    public TimeSpan SpallWindow;
    public int SpallCount;
    public List<RadarHullHit> HullHits = new();
}
