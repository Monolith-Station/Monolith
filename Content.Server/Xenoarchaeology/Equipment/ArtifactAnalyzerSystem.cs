// Mono: WizDen #33370
using Content.Server.Research.Systems;
using Content.Server.Xenoarchaeology.Artifact;
using Content.Shared.Popups;
using Content.Shared.Xenoarchaeology.Artifact.Components;
using Content.Shared.Xenoarchaeology.Equipment;
using Content.Shared.Xenoarchaeology.Equipment.Components;
using Robust.Server.GameObjects;
using Robust.Shared.Audio.Systems;

namespace Content.Server.Xenoarchaeology.Equipment;

/// <inheritdoc />
public sealed partial class ArtifactAnalyzerSystem : SharedArtifactAnalyzerSystem
{
    [Dependency] private UserInterfaceSystem _ui = default!;
    [Dependency] private SharedAudioSystem _audio = default!;
    [Dependency] private SharedPopupSystem _popup = default!;
    [Dependency] private ResearchSystem _research = default!;
    [Dependency] private XenoArtifactSystem _xenoArtifact = default!;

    /// <inheritdoc/>
    public override void Initialize()
    {
        base.Initialize();

        InitializeUpgrades();
        Subs.BuiEvents<AnalysisConsoleComponent>(ArtifactAnalyzerUiKey.Key, subs =>
        {
            subs.Event<AnalysisConsoleExtractButtonPressedMessage>(OnExtractButtonPressed);
        });
    }

    private void OnExtractButtonPressed(Entity<AnalysisConsoleComponent> ent, ref AnalysisConsoleExtractButtonPressedMessage args)
    {
        if (!TryGetArtifactFromConsole(ent, out var artifact) || GetNetEntity(artifact.Value) != args.Artifact)
            return;

        if (Extract(ent, artifact.Value) is not { } receipt)
        {
            _popup.PopupEntity(Loc.GetString("mono-artifact-analyzer-no-server"), ent, args.Actor);
            return;
        }

        _ui.ServerSendUiMessage(ent.Owner, args.UiKey, receipt, args.Actor);
    }

    public void Extract(Entity<AnalysisConsoleComponent> ent)
    {
        if (TryGetArtifactFromConsole(ent, out var artifact))
            Extract(ent, artifact.Value);
    }

    private AnalysisConsoleExtractedMessage? Extract(Entity<AnalysisConsoleComponent> ent, Entity<XenoArtifactComponent> artifact)
    {
        if (!_research.TryGetClientServer(ent, out var server, out var serverComponent))
            return null;

        var receipt = new AnalysisConsoleExtractedMessage();
        var points = _xenoArtifact.ExtractResearch(artifact, receipt.Nodes);
        if (points > 0)
        {
            _research.ModifyServerPoints(server.Value, points, serverComponent);
            _audio.PlayPvs(ent.Comp.ExtractSound, artifact);
            _popup.PopupEntity(Loc.GetString("analyzer-artifact-extract-popup"), artifact, PopupType.Large);
        }

        return receipt;
    }
}
