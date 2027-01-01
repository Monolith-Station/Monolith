using System.Linq;
using System.Threading.Tasks;
using Content.Shared.Preferences;
using Content.Shared.Preferences.Loadouts;
using Robust.Shared.Player;

namespace Content.Server.Station.Systems;

public sealed class RoundStartLoadout
{
    internal EntityUid? Mob;
    internal bool SinglePayment;
    internal Func<Func<bool>, Action, Task>? Equip;
}

public sealed partial class StationSpawningSystem
{
    private async Task PayInventoryAsync(ICommonSession session, PlayerPreferences prefs,
        HumanoidCharacterProfile profile, List<(PackedItem Item, Func<EntityUid?> Place)> pending, Func<bool> valid)
    {
        var placed = new List<EntityUid>(pending.Count);
        while (pending.Count > 0)
        {
            var count = pending.Count;
            if (await _bank.TryPayLoadoutAsync(session, prefs, profile, pending.Sum(p => p.Item.Price), Accept, Rollback) ||
                pending.Count == count)
                return;
        }

        bool Accept()
        {
            if (!valid())
                return false;
            var count = pending.Count;
            for (var i = 0; i < pending.Count; i++)
            {
                if (pending[i].Place() is { } uid)
                    placed.Add(uid);
                else
                    pending.RemoveAt(i--);
            }
            return placed.Count > 0 && placed.Count == count;
        }

        void Rollback()
        {
            foreach (var uid in placed)
                Del(uid);
            placed.Clear();
        }
    }
}
