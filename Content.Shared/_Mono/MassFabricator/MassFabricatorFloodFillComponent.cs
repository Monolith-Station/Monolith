namespace Content.Shared._Mono.MassFabricator;

[RegisterComponent]
public sealed partial class MassFabricatorFloodFillComponent : Component
{
    // Variants sharing a group connect and occupy the same slot on a tile.
    [DataField] public string? Group;
}
