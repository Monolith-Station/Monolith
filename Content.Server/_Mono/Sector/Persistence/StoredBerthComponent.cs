namespace Content.Server._Mono.Sector.Persistence;

[RegisterComponent]
public sealed partial class StoredBerthComponent : Component
{
    [DataField(required: true)]
    public string Kind = default!;

    public Guid BerthKey;

    [DataField("berthKey")]
    private string? SerializedKey
    {
        get => BerthKey == Guid.Empty ? null : BerthKey.ToString("D");
        set => BerthKey = value == null ? Guid.Empty : Guid.ParseExact(value, "D");
    }
}
