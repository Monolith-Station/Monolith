// Mono: WizDen #33370
using Content.Shared.Interaction;
using Content.Shared.Timing;
using Content.Shared.Verbs;
using Content.Shared.Xenoarchaeology.Artifact.Components;
using Content.Shared.Xenoarchaeology.Equipment.Components;
using Robust.Shared.Timing;

namespace Content.Shared.Xenoarchaeology.Equipment;

/// <summary> Controls behaviour of artifact node scanner device. </summary>
public sealed partial class NodeScannerSystem : EntitySystem
{
    [Dependency] private UseDelaySystem _useDelay = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private SharedUserInterfaceSystem _ui = default!;
    [Dependency] private SharedTransformSystem _transform = default!;

    /// <inheritdoc/>
    public override void Initialize()
    {
        SubscribeLocalEvent<NodeScannerComponent, BeforeRangedInteractEvent>(OnBeforeRangedInteract);
        SubscribeLocalEvent<NodeScannerComponent, GetVerbsEvent<UtilityVerb>>(AddScanVerb);
    }

    /// <inheritdoc />
    public override void Update(float frameTime)
    {
        var scannerQuery = EntityQueryEnumerator<NodeScannerConnectedComponent, NodeScannerComponent, TransformComponent>();
        while (scannerQuery.MoveNext(out var uid, out var connected, out var scanner, out var transform))
        {
            if (connected.NextUpdate > _timing.CurTime)
                continue;

            connected.NextUpdate = _timing.CurTime + connected.LinkUpdateInterval;

            var attachedArtifact = connected.AttachedTo;
            if (!HasComp<XenoArtifactComponent>(attachedArtifact)
                || !_transform.InRange(Transform(attachedArtifact).Coordinates, transform.Coordinates, scanner.MaxLinkedRange))
            {
                RemCompDeferred(uid, connected);
            }
        }
    }

    private void OnBeforeRangedInteract(EntityUid uid, NodeScannerComponent component, BeforeRangedInteractEvent args)
    {
        if (args.Handled || !args.CanReach || args.Target is not { } target || !HasComp<XenoArtifactComponent>(target))
            return;

        Attach(uid, target, args.User);

        args.Handled = true;
    }

    private void AddScanVerb(EntityUid uid, NodeScannerComponent component, GetVerbsEvent<UtilityVerb> args)
    {
        if (!args.CanAccess || !args.CanInteract || !HasComp<XenoArtifactComponent>(args.Target))
            return;

        var verb = new UtilityVerb
        {
            Act = () => Attach(uid, args.Target, args.User),
            Text = Loc.GetString("node-scan-tooltip")
        };

        args.Verbs.Add(verb);
    }

    private void Attach(EntityUid device, EntityUid artifact, EntityUid actor)
    {
        if (!_timing.IsFirstTimePredicted)
            return;

        if (TryComp(device, out UseDelayComponent? useDelay)
            && !_useDelay.TryResetDelay((device, useDelay), true))
            return;

        var connected = EnsureComp<NodeScannerConnectedComponent>(device);
        if (connected.AttachedTo != artifact)
        {
            connected.AttachedTo = artifact;
            Dirty(device, connected);
        }

        _ui.TryOpenUi((device, null), NodeScannerUiKey.Key, actor, predicted: true);
    }
}
