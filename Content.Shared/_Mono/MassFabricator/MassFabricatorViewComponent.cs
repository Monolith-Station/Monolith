using Robust.Shared.GameStates;

namespace Content.Shared._Mono.MassFabricator;

[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class MassFabricatorViewComponent : Component
{
    [AutoNetworkedField]
    public EntityUid Eye;

    [AutoNetworkedField]
    public EntityUid Fabricator;

    [AutoNetworkedField]
    public bool Returning;

    [AutoNetworkedField]
    public uint ReturnStartTick;
}

[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class MassFabricatorSupportComponent : Component
{
    public override bool SendOnlyToOwner => true;

    [AutoNetworkedField]
    public EntityUid Grid;

    [AutoNetworkedField]
    public Vector2i Origin;

    [AutoNetworkedField]
    public int Width;

    [AutoNetworkedField]
    public int[] Strengths = [];

    public int Sample(Vector2i cell)
    {
        var offset = cell - Origin;
        return (uint) offset.X < Width && (uint) offset.Y < Width
            ? Strengths[offset.Y * Width + offset.X] : -1;
    }
}
