using System.Numerics;

namespace Content.Server._Mono.Grid;

[RegisterComponent]
public sealed partial class GridStructuralStressComponent : Component
{
    public float Stress;
    public Vector2 LastImpact;
    public TimeSpan NextResponse;
    public TimeSpan NextShieldRipple;
    public TimeSpan NextShieldSound;
    public float ShieldDamage;
    public TimeSpan SpallWindow;
    public int SpallCount;
}
