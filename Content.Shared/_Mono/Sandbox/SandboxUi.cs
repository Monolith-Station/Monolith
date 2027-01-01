using System.Numerics;
using Robust.Shared.Serialization;

namespace Content.Shared._Mono.Sandbox;

[Serializable, NetSerializable]
public enum SandboxUiKey : byte { Key }

[Serializable, NetSerializable]
public enum SandboxVisuals : byte { Running }

[Serializable, NetSerializable]
public enum SandboxMode : byte { Active, SemiActive, Passive, Cursor }

[Serializable, NetSerializable]
public enum SandboxOrder : byte { Launch, Retask, Hold, Resume, Attack, Destroy }

[Serializable, NetSerializable]
public enum SandboxPhase : byte { Cruise, Route, Orbit, Terminal, Hold, Inertial, Weave }

public static class SandboxPhaseExtensions
{
    public static bool CanStop(this SandboxPhase phase) => phase is not (SandboxPhase.Terminal or SandboxPhase.Weave or SandboxPhase.Hold);
}

[Serializable, NetSerializable]
public enum SandboxRound : byte { Empty, Legacy, BVK, BVCM, Atlant }

[Serializable, NetSerializable]
public record struct SandboxTarget(NetEntity Id, int Min, int Max)
{
    public static bool TryAllocate(SandboxTarget[] tracks, int missiles, int unavailable, int[] counts)
    {
        const int coverageBonus = SandboxPlan.MaxSalvo * SandboxPlan.MaxSalvo + 1;
        var width = missiles + 1;
        var scores = new int[width];
        var choices = new int[width * tracks.Length];
        scores[0] = 1;
        for (var i = tracks.Length - 1; i >= 0; i--)
        {
            if ((unavailable & (1 << i)) != 0)
                continue;
            var track = tracks[i];
            for (var total = missiles; total >= track.Min; total--)
            {
                for (var size = track.Min; size <= Math.Min(track.Max, total); size++)
                {
                    var previous = scores[total - size];
                    var score = previous + coverageBonus - size * size;
                    if (previous == 0 || score < scores[total])
                        continue;
                    scores[total] = score;
                    choices[i * width + total] = size;
                }
            }
        }
        if (scores[missiles] == 0)
            return false;
        for (var i = 0; i < tracks.Length; i++)
        {
            counts[i] = choices[i * width + missiles];
            missiles -= counts[i];
        }
        return true;
    }
}

[Serializable, NetSerializable]
public sealed record SandboxPlan(SandboxMode Mode, Vector2 Aim, Vector2[] Route, SandboxTarget[] Tracks,
    bool Loiter, bool Link, bool Weave, string? Company, bool ExcludeCompany)
{
    public const int MaxPoints = 12;
    public const int MaxTracks = 16;
    public const int MaxSalvo = 16;
}

[Serializable, NetSerializable]
public record struct SandboxTube(NetEntity Id, SandboxRound Round, SandboxRound Other, int Cooldown)
{
    public bool CanLaunch(SandboxRound round) => Cooldown == 0 &&
        round is SandboxRound.BVK or SandboxRound.BVCM or SandboxRound.Atlant && (Round == round || Other == round);
}

[Serializable, NetSerializable]
public record struct SandboxTrack(NetEntity Id, Vector2 Position, string? Name, bool Locked);

[Serializable, NetSerializable]
public record struct SandboxContact(NetEntity Id, int Flight, SandboxRound Round, SandboxMode Mode,
    SandboxPhase Phase, Vector2 Position, NetEntity? Target, int Remaining, int Decoys, int Load, bool Offline, bool Flaring);

[Serializable, NetSerializable]
public sealed class SandboxState(int revision, Vector2 origin, float range, bool online, SandboxTube[] tubes,
    SandboxTrack[] tracks, SandboxContact[] missiles, SandboxCosts costs, int capacity, int load) : BoundUserInterfaceMessage
{
    public SandboxCosts Costs = costs;
    public int Capacity = capacity;
    public int Load = load;
    public int Revision = revision;
    public Vector2 Origin = origin;
    public float Range = range;
    public bool Online = online;
    public SandboxTube[] Tubes = tubes;
    public SandboxTrack[] Tracks = tracks;
    public SandboxContact[] Missiles = missiles;
}

[Serializable, NetSerializable]
public sealed class SandboxCommand(int revision, SandboxOrder order, NetEntity[] selection, SandboxPlan? plan,
    SandboxRound[] rounds) : BoundUserInterfaceMessage
{
    public int Revision = revision;
    public SandboxOrder Order = order;
    public NetEntity[] Selection = selection;
    public SandboxPlan? Plan = plan;
    public SandboxRound[] Rounds = rounds;
}

[Serializable, NetSerializable]
public sealed class SandboxAim(int flight, Vector2 point) : BoundUserInterfaceMessage
{
    public int Flight = flight;
    public Vector2 Point = point;
}
