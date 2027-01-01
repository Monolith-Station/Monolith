using Content.Shared.Preferences.Loadouts;
using Content.Shared.Roles;
using Content.Shared.Store;
using Robust.Shared.Prototypes;

namespace Content.Client._Mono.Loadouts;

public sealed partial class LoadoutUplinkSystem : SharedLoadoutUplinkSystem
{
    private Dictionary<string, Dictionary<string, int>> _limits = new();

    public event Action? RestrictionsChanged;
    public int Revision { get; private set; }

    public override void Initialize()
    {
        base.Initialize();
        SubscribeNetworkEvent<LoadoutRestrictions>(message =>
        {
            _limits = message.Limits;
            Revision++;
            RestrictionsChanged?.Invoke();
        });
    }

    public override int Stock(JobPrototype job, EntityPrototype radio, ListingData listing, EntityUid? device = null) =>
        _limits.TryGetValue(job.ID, out var limits) ? limits.GetValueOrDefault(listing.ID, int.MaxValue) : 0;
}
