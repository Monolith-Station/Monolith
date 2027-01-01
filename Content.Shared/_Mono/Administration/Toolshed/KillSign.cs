using Robust.Shared.GameStates;
using Robust.Shared.Serialization;

namespace Content.Shared.Administration.Components;

public abstract partial class SharedKillSignComponent
{
    public KillSignType Sign;
}

[Serializable, NetSerializable]
public enum KillSignType : byte
{
    Kill,
    Bald,
    Cat,
    Dog,
    Furry,
    It,
    Nerd,
    Peak,
    Raider,
    Stinky,
    Admin,
    Blind,
    Clueless,
    Dm,
    Dumb,
    Event,
    Fat,
    Gay,
    Harmbatong,
    Honk,
    L,
    Moff,
    Owo,
    Point,
    Ssd,
    Uwu,
    Vip,
    W,
}

[Serializable, NetSerializable]
public sealed class KillSignState(KillSignType sign) : ComponentState
{
    public KillSignType Sign = sign;
}
