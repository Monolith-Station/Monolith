using Content.Server._Mono.AlertLevel;
using Content.Shared.Shuttles.Components;
using Content.Shared.Shuttles.Systems;

namespace Content.Server._Mono.Detection;

public sealed partial class ApplyIFFFlagsOnTotalWarSystem : EntitySystem
{
    [Dependency] private SharedShuttleSystem _shuttle = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<WarLevelChangedEvent>(OnWarLevelChanged);
    }

    private void OnWarLevelChanged(WarLevelChangedEvent args)
    {
        var query = EntityQueryEnumerator<ApplyIFFFlagsOnTotalWarComponent>();
        while (query.MoveNext(out var uid, out var applyComp))
        {
            if (args.WarLevel)
            {
                _shuttle.AddIFFFlag(uid, applyComp.AddFlags, ignoreReadOnly: true);
                _shuttle.RemoveIFFFlag(uid, applyComp.RemoveFlags, ignoreReadOnly: true);
            }
            else
            {
                _shuttle.AddIFFFlag(uid, applyComp.ReverseAddFlags, ignoreReadOnly: true);
                _shuttle.RemoveIFFFlag(uid, applyComp.AddFlags, ignoreReadOnly: true);
            }
        }
    }
}