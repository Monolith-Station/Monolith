using System.Threading;
using System.Threading.Tasks;
using Content.Shared.Preferences;
using Robust.Shared.Network;

namespace Content.Server.Preferences.Managers;

public interface IBankAccountReservation : IDisposable
{
    bool IsCurrent { get; }
}

public sealed partial class ServerPreferencesManager
{
    private Dictionary<NetUserId, Task> _profileWrites = new();
    private Dictionary<NetUserId, BankLock> _bankAdjustments = new();

    private bool IsBankAdjustmentPending(NetUserId userId) => _bankAdjustments.ContainsKey(userId);

    private Task? PendingWrite(NetUserId userId) =>
        _profileWrites.GetValueOrDefault(userId) ?? _bankAdjustments.GetValueOrDefault(userId)?.Completion.Task;

    private async Task WaitForProfileWrites(NetUserId userId, CancellationToken cancel)
    {
        while (PendingWrite(userId) is { } pending)
            await pending.WaitAsync(cancel);
    }

    private async Task SaveInOrder(NetUserId userId, PlayerPrefData data, Func<Task> save)
    {
        var previous = PendingWrite(userId);
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _profileWrites[userId] = completion.Task;
        try
        {
            if (previous != null)
                await previous;

            if (data.PrefsLoaded)
                await save();
            return;
        }
        catch (Exception ex)
        {
            data.PrefsLoaded = false;
            _sawmill.Error($"Could not save preferences for {userId} ({ex.GetType().Name}). Rejecting queued changes.");
        }
        finally
        {
            if (_profileWrites[userId] == completion.Task)
                _profileWrites.Remove(userId);
            completion.SetResult();
        }

        if (_cachedPlayerPrefs.GetValueOrDefault(userId) != data || !_playerManager.TryGetSessionById(userId, out var session))
            return;

        try
        {
            await RefreshPreferencesAsync(session, default);
        }
        catch (Exception ex)
        {
            _sawmill.Error($"Could not reload preferences for {userId} ({ex.GetType().Name}).");
        }
    }

    public IBankAccountReservation? TryLockBankAccount(NetUserId userId, int slot)
    {
        if (_profileWrites.ContainsKey(userId) || IsBankAdjustmentPending(userId) ||
            _cachedPlayerPrefs.TryGetValue(userId, out var data) && !data.PrefsLoaded)
            return null;

        var reservation = new BankLock(this, userId, slot);
        _bankAdjustments.Add(userId, reservation);
        return reservation;
    }

    private sealed class BankLock(ServerPreferencesManager owner, NetUserId userId, int slot) : IBankAccountReservation
    {
        public TaskCompletionSource Completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int? Slot = slot;
        public bool IsCurrent => Slot != null;

        public void Dispose()
        {
            if (owner._bankAdjustments.GetValueOrDefault(userId) != this)
                return;

            owner._bankAdjustments.Remove(userId);
            Slot = null;
            Completion.SetResult();
        }
    }

    public bool UpdateCachedBankBalance(NetUserId userId, int slot, int balance)
    {
        if (!_bankAdjustments.TryGetValue(userId, out var reservation) || reservation.Slot != slot ||
            !_cachedPlayerPrefs.TryGetValue(userId, out var data) || !data.PrefsLoaded || data.Prefs is not { } prefs ||
            prefs.Characters.GetValueOrDefault(slot) is not HumanoidCharacterProfile current)
            return false;

        if (current.BankBalance != balance)
        {
            var characters = new Dictionary<int, ICharacterProfile>(prefs.Characters)
            {
                [slot] = current.WithBankBalance(balance),
            };
            data.Prefs = new PlayerPreferences(characters, prefs.SelectedCharacterIndex, prefs.AdminOOCColor);
        }

        return true;
    }
}
