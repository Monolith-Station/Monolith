using Content.Shared.Stacks;
using Robust.Shared.Audio;
using Robust.Shared.GameStates;
using Robust.Shared.Map;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;
using Robust.Shared.Utility;

namespace Content.Shared._Mono.SlotMachine;

[RegisterComponent, NetworkedComponent]
public sealed partial class SlotMachineComponent : Component
{
    public const string CashSlot = "cash_slot";

    [DataField(required: true)]
    public ProtoId<StackPrototype> Currency;

    [DataField(required: true)]
    public int[] Bets = [];

    [DataField]
    public string? CasinoOutpost;

    [DataField]
    public string? CasinoCompany;

    public bool Managed => CasinoOutpost != null || CasinoCompany != null;
    public uint CasinoRevision;
    public (EntityCoordinates Position, EntityUid Board, ICommonSession Session, uint? ControlRevision, ulong? PolicyRevision)? CasinoView;

    /// <summary>Each symbol is equally likely on each of the three independent reels.</summary>
    [DataField(required: true)]
    public SlotMachineSymbol[] Symbols = [];

    /// <summary>Gross return for exactly two adjacent matches, including the stake.</summary>
    [DataField(required: true)]
    public int PairMultiplier;

    [DataField(required: true)]
    public TimeSpan SpinTime;

    /// <summary>Time between consecutive reels stopping.</summary>
    [DataField(required: true)]
    public TimeSpan StopInterval;

    [DataField]
    public SoundSpecifier? SpinSound;

    [DataField]
    public SoundSpecifier? LoseSound;

    [DataField]
    public SoundSpecifier? WinSound;

    [DataField]
    public SoundSpecifier? JackpotSound;
}

[DataDefinition]
public sealed partial class SlotMachineSymbol
{
    [DataField(required: true)]
    public SpriteSpecifier Icon = default!;

    /// <summary>Gross return for three of this symbol, including the stake.</summary>
    [DataField(required: true)]
    public int Multiplier;
}
