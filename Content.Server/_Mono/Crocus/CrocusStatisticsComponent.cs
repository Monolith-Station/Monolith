using Content.Shared._Mono.Crocus;

namespace Content.Server._Mono.Crocus;

[RegisterComponent, UnsavedComponent]
public sealed partial class CrocusStatisticsComponent : Component
{
    public CrocusTeamTotals Tsf = new("crocus-stats-tsf");
    public CrocusTeamTotals Pdv = new("crocus-stats-pdv");
    public HashSet<EntityUid> ThrownGrenades = new();
}

public sealed class CrocusTeamTotals(LocId name)
{
    public LocId Name = name;
    public int Score;
    public TimeSpan HoldTime;
    public Dictionary<CrocusMission, int> Objectives = new();
    public int Deployments;
    public int Kills;
    public int Shots;
    public int Grenades;
    public int Revivals;
    public int PointsSpent;
}

[RegisterComponent, UnsavedComponent]
public sealed partial class CrocusFirearmComponent : Component;

[RegisterComponent, UnsavedComponent]
public sealed partial class CrocusDeploymentComponent : Component
{
    public CrocusTeamTotals Team = default!;
    public CrocusTeamTotals? WoundSource;
    public TimeSpan NextMapEdit;

    /// <summary>
    /// Balance after the last vend. A bundle raises a vend event for each item, but only charges once.
    /// </summary>
    public int VendorBalance;
}
