using Content.Server.Construction;
using Content.Server.Power.Components;
using Content.Shared.Placeable;
using Content.Shared.Xenoarchaeology.Artifact.Components;
using Content.Shared.Xenoarchaeology.Equipment.Components;

namespace Content.Server.Xenoarchaeology.Equipment;

public sealed partial class ArtifactAnalyzerSystem
{
    private void InitializeUpgrades()
    {
        SubscribeLocalEvent<ArtifactAnalyzerComponent, MapInitEvent>(OnAnalyzerMapInit);
        SubscribeLocalEvent<ArtifactAnalyzerComponent, RefreshPartsEvent>(OnRefreshParts);
        SubscribeLocalEvent<ArtifactAnalyzerComponent, UpgradeExamineEvent>(OnUpgradeExamine);
    }

    private void OnAnalyzerMapInit(Entity<ArtifactAnalyzerComponent> ent, ref MapInitEvent args)
    {
        if (TryComp<ApcPowerReceiverComponent>(ent, out var receiver))
            ent.Comp.BaseLoad = receiver.Load;

        if (!TryComp<ItemPlacerComponent>(ent, out var placer))
            return;

        EntityUid? artifact = null;
        foreach (var placed in placer.PlacedEntities)
        {
            if (!HasComp<XenoArtifactComponent>(placed) || TerminatingOrDeleted(placed))
                continue;

            artifact = placed;
            break;
        }

        if (ent.Comp.CurrentArtifact != artifact)
        {
            ent.Comp.CurrentArtifact = artifact;
            Dirty(ent);
        }

        UpdateLoad(ent);
    }

    protected override void UpdateLoad(Entity<ArtifactAnalyzerComponent> ent)
    {
        if (ent.Comp.BaseLoad <= 0 || !TryComp<ApcPowerReceiverComponent>(ent, out var receiver))
            return;

        receiver.Load = ent.Comp.CurrentArtifact == null ? ent.Comp.IdleLoad : ent.Comp.BaseLoad * ent.Comp.LoadMultiplier;
    }

    private void OnRefreshParts(Entity<ArtifactAnalyzerComponent> ent, ref RefreshPartsEvent args)
    {
        var capacitor = args.PartRatings.GetValueOrDefault("Capacitor", 1f);
        ent.Comp.LoadMultiplier = MathF.Pow(ent.Comp.LoadPerCapacitorTier, capacitor - 1);
        UpdateLoad(ent);

        var manipulator = args.PartRatings.GetValueOrDefault("Manipulator", 1f);
        var preview = (int) MathF.Floor((manipulator - 1) * ent.Comp.HintsPerManipulatorTier);
        if (ent.Comp.PreviewPrerequisites == preview)
            return;

        ent.Comp.PreviewPrerequisites = preview;
        Dirty(ent);
    }

    private void OnUpgradeExamine(Entity<ArtifactAnalyzerComponent> ent, ref UpgradeExamineEvent args)
    {
        args.AddPercentageUpgrade("mono-artifact-analyzer-power", ent.Comp.LoadMultiplier);
        args.AddUpgrade(Loc.GetString("mono-artifact-analyzer-preview", ("count", ent.Comp.PreviewPrerequisites)));
    }
}
