namespace Content.Server._Mono.Expeditions;

[RegisterComponent]
public sealed partial class ExpeditionRoadsComponent : Component
{
    public List<List<Vector2i>> Routes = new();
    public List<(Direction Side, List<Vector2i> Path)> Approaches = new();
}
