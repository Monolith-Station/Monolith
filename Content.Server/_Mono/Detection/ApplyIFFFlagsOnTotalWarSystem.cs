using Content.Server._Mono.AlertLevel;
using Content.Server.GameTicking;
using Content.Shared.Shuttles.Components;
using Content.Shared.Shuttles.Systems;

namespace Content.Server._Mono.Detection;

public sealed partial class ApplyIFFFlagsOnTotalWarSystem : EntitySystem
{
    [Dependency] private GameTicker _ticker = default!;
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
            if (applyComp.RequiredPresets.Count > 0 && (_ticker.CurrentPreset is not { } currentPreset || !applyComp.RequiredPresets.Contains(currentPreset)))
                continue;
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