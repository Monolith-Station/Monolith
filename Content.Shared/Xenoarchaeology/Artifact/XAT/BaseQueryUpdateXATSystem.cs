// Mono: WizDen #33370
using Content.Shared.Xenoarchaeology.Artifact.Components;
using Robust.Shared.Network;

namespace Content.Shared.Xenoarchaeology.Artifact.XAT;

/// <summary>
/// Base type for xeno artifact trigger systems, that are relied on updating loop.
/// </summary>
/// <typeparam name="T">Type of XAT component that system will work with.</typeparam>
public abstract partial class BaseQueryUpdateXATSystem<T> : BaseXATSystem<T> where T : Component
{
    [Dependency] protected INetManager Net = default!;
    protected EntityQuery<XenoArtifactComponent> _xenoArtifactQuery;

    /// <inheritdoc />
    public override void Initialize()
    {
        base.Initialize();

        _xenoArtifactQuery = GetEntityQuery<XenoArtifactComponent>();
    }

    /// <inheritdoc />
    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        if (!Net.IsServer)
            return;

        var query = EntityQueryEnumerator<T, XenoArtifactNodeComponent>();
        while (query.MoveNext(out var uid, out var comp, out var node))
        {
            if (node.Attached is not { } owner || !_xenoArtifactQuery.TryComp(owner, out var component))
                continue;

            Entity<XenoArtifactComponent> artifact = (owner, component);

            if (!CanTrigger(artifact, (uid, node)))
                continue;

            UpdateXAT(artifact, (uid, comp, node), frameTime);
        }
    }

    /// <summary>
    /// Handles update logic that is related to trigger component.
    /// </summary>
    protected abstract void UpdateXAT(
        Entity<XenoArtifactComponent> artifact,
        Entity<T, XenoArtifactNodeComponent> node,
        float frameTime
    );
}
