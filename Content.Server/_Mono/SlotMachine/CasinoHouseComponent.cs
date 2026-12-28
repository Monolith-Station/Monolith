using System.Text.Json.Serialization;
using Content.Shared._Mono.SlotMachine;

namespace Content.Server._Mono.SlotMachine;

[RegisterComponent, UnsavedComponent]
public sealed partial class CasinoHouseComponent : Component
{
    public string? Company;
    public uint OwnershipRevision;
    public int Balance;
    public CasinoPolicy Policy;
    public TimeSpan NextAutomation;
    public ulong Revision;
    public ulong PolicyRevision;
}

public sealed class CasinoHouseSnapshot
{
    [JsonPropertyName("separate")]
    public required bool Separate { get; init; }

    [JsonPropertyName("balance")]
    public required int Balance { get; init; }

    [JsonPropertyName("target")]
    public required int Target { get; init; }

    [JsonPropertyName("hourlyIn")]
    public required int HourlyIn { get; init; }

    [JsonPropertyName("hourlyOut")]
    public required int HourlyOut { get; init; }

    [JsonPropertyName("remainingSeconds")]
    public required double RemainingSeconds { get; init; }

    [JsonPropertyName("owner")]
    public required string? Owner { get; init; }
}
