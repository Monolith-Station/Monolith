using Content.Shared.Chemistry;

namespace Content.Client.Chemistry.UI;

public sealed partial class ChemMasterWindow
{
    public string? CustomLabel { get; private set; }

    /// <summary>
    /// Generate a product label based on reagents in the buffer or beaker.
    /// </summary>
    /// <param name="state">State data sent by the server.</param>
    private string GenerateLabel(ChemMasterBoundUserInterfaceState state)
    {
        var reagents = state.DrawSource switch
        {
            ChemMasterDrawSource.Internal => state.BufferReagents,
            ChemMasterDrawSource.External => state.InputContainerInfo?.Reagents,
            _ => throw new($"Chemmaster {state.OutputContainerInfo} draw source is not set"),
        };
        return SharedChemMaster.GenerateLabel(reagents, _prototypeManager);
    }
}
