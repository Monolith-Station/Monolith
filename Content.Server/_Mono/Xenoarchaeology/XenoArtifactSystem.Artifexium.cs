using System.Numerics;
using Content.Server.Popups;
using Content.Shared.Popups;
using Content.Shared.Xenoarchaeology.Artifact.Components;
using Robust.Shared.Random;

namespace Content.Server.Xenoarchaeology.Artifact;

public sealed partial class XenoArtifactSystem
{
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private PopupSystem _popups = default!;

    public void ApplyArtifexium(EntityUid uid, float probability, float range)
    {
        if (!TryComp<XenoArtifactComponent>(uid, out var artifact) || IsBlocked((uid, artifact)) || TerminatingOrDeleted(uid))
            return;

        if (RobustRandom.Prob(probability))
        {
            var location = _transform.GetMapCoordinates(uid);
            _transform.AttachToGridOrMap(Spawn("EffectFlashBluespace", location));
            var offset = new Vector2(RobustRandom.NextFloat(-range, range), RobustRandom.NextFloat(-range, range));
            _transform.AttachToGridOrMap(Spawn("MobGrimForged", location.Offset(offset)));
            QueueDel(uid);
            return;
        }

        if (!TryComp<XenoArtifactUnlockingComponent>(uid, out var unlocking))
        {
            TriggerXenoArtifact((uid, artifact), null);
            if (!TryComp(uid, out unlocking))
                return;
        }

        if (unlocking.ArtifexiumApplied)
            return;

        SetArtifexiumApplied((uid, unlocking), true);
        _popups.PopupEntity(Loc.GetString("artifact-activation-artifexium"), uid, PopupType.Medium);
    }
}
