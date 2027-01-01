using System.Linq;
using Content.Shared.Eui;
using Robust.Shared.Localization;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization;

namespace Content.Shared._Mono.Administration;

[Serializable, NetSerializable]
public sealed class StartShipBattle : EuiMessageBase
{
    public const int MaxEnemies = 12;
    public const int MaxDelay = 600;
    public const int MinRange = 150;
    public const int MaxRange = 3500;
    public string PlayerShip = string.Empty;
    public List<(string Ship, string Core, int Delay, int Range)> Enemies = new();

    public static string BoundsMessage() => Loc.GetString("ship-battle-bounds",
        ("maxDelay", MaxDelay), ("minRange", MinRange), ("maxRange", MaxRange));

    public static bool IsCore(IPrototypeManager prototypes, EntityPrototype proto)
    {
        return !proto.Abstract && prototypes.EnumerateParents(proto, true).Any(p => p.ID == "NpcStationAiRammer");
    }
}

[Serializable, NetSerializable]
public sealed class EndShipBattle : EuiMessageBase;

[Serializable, NetSerializable]
public sealed class ShipBattleError(string reason) : EuiMessageBase
{
    public string Reason = reason;
}
