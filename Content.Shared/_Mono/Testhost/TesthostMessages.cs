using Content.Shared.Eui;
using Robust.Shared.Serialization;

namespace Content.Shared._Mono.Testhost;

[Serializable, NetSerializable]
public enum TesthostAction : byte
{
    SpawnShip,
    Respawn,
    JumpToPlanet,
}

[Serializable, NetSerializable]
public sealed class TesthostRequest(TesthostAction action, NetEntity planet = default) : EuiMessageBase
{
    public readonly TesthostAction Action = action;
    public readonly NetEntity Planet = planet;
}

[Serializable, NetSerializable]
public readonly record struct TesthostPlanet(NetEntity Id, string Name);

[Serializable, NetSerializable]
public sealed class TesthostState(float[] samples, int targetTps, int shipCooldown, bool isGhost, string feedback,
    TesthostPlanet[] planets)
    : EuiStateBase
{
    public const int HistorySize = 60;

    public readonly float[] Samples = samples;
    public readonly int TargetTps = targetTps;
    public readonly int ShipCooldown = shipCooldown;
    public readonly bool IsGhost = isGhost;
    public readonly string Feedback = feedback;
    public readonly TesthostPlanet[] Planets = planets;
}
