using Robust.Client.UserInterface;

namespace Content.Client._Mono.Expeditions;

public sealed class ExpeditionGpsBoundUserInterface(EntityUid owner, Enum uiKey) : BoundUserInterface(owner, uiKey)
{
    protected override void Open()
    {
        base.Open();
        this.CreateWindow<DistrictMapWindow>();
    }
}
