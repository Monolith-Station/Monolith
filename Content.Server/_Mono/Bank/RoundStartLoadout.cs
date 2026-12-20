using System.Threading.Tasks;
using Content.Shared.Preferences;
using Robust.Shared.Player;

namespace Content.Server.Station.Systems;

public sealed class RoundStartLoadout
{
    internal EntityUid? Mob;
    internal Func<Func<bool>, Action, Task>? Equip;
}

public sealed partial class StationSpawningSystem
{
    private async Task EquipPaidLoadoutAsync(ICommonSession session, PlayerPreferences prefs,
        HumanoidCharacterProfile profile, int cost, Func<bool> canFinish, Action<int> equip)
    {
        if (!canFinish())
            return;

        if (!await _bank.TryPayLoadoutAsync(session, prefs, profile, cost, canFinish, () => equip(cost)) && canFinish())
            equip(0);
    }
}
