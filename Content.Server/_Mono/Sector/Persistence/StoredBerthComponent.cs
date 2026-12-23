namespace Content.Server._Mono.Sector.Persistence;

[RegisterComponent]
public sealed partial class StoredBerthComponent : Component
{
    [DataField(required: true)]
    public string Kind = default!;

    [DataField]
    public Guid BerthKey;
}
