// Mono: WizDen #33370
using Robust.Client.UserInterface;

namespace Content.Client.Xenoarchaeology.Ui;

/// <summary>
/// BUI for hand-held xeno artifact scanner,  server-provided UI updates.
/// </summary>
public sealed class NodeScannerBoundUserInterface(EntityUid owner, Enum uiKey) : BoundUserInterface(owner, uiKey)
{
    /// <inheritdoc />
    protected override void Open()
    {
        base.Open();

        this.CreateWindow<NodeScannerDisplay>().SetOwner(Owner);
    }
}
