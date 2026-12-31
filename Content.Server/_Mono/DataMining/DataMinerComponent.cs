using Content.Shared._Mono.Store;
using Content.Shared.Radio;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.DataMining;

[RegisterComponent]
public sealed partial class DataMinerComponent : Component
{
    [DataField(required: true)]
    public float MinimumPower;

    [DataField(required: true)]
    public TimeSpan Interval;

    [DataField(required: true)]
    public CurrencyInjection Injection = default!;

    [DataField(required: true)]
    public CurrencyInjection FullInjection = default!;

    [DataField(required: true)]
    public List<ProtoId<RadioChannelPrototype>> Channels = new();

    [DataField(required: true)]
    public ProtoId<RadioChannelPrototype> BroadcastChannel;

    [DataField(required: true)]
    public float BroadcastThreshold;

    /// <summary>
    /// Grid where this miner was the only anchored miner at deployment.
    /// </summary>
    public EntityUid? MiningGrid;

    public TimeSpan Progress;
}
