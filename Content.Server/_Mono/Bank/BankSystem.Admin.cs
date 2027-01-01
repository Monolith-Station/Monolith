using System.Threading;
using System.Threading.Tasks;
using Content.Server.Database;
using Content.Shared._Mono.CCVar;
using Content.Shared._Mono.Traits.Physical;
using Content.Shared._NF.Bank.Components;
using Content.Shared._NF.Bank.Events;
using Content.Shared.CCVar;
using Content.Shared.Preferences;
using Robust.Shared.Network;

namespace Content.Server._NF.Bank;

public enum BankAdjustmentResult
{
    Applied,
    AppliedSyncFailed,
    Conflict,
    InsufficientFunds,
    Overflow,
    DepositsDisabled,
    Ironman,
    Unavailable,
}

public sealed partial class BankSystem
{
    public async Task<BankAdjustmentResult> AdjustBankBalanceAsync(BankProfile profile, int delta, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        var userId = new NetUserId(profile.UserId);
        if (delta == 0 || profile.Balance < 0 || profile.Slot < 0 ||
            profile.Slot >= _cfg.GetCVar(CCVars.GameMaxCharacterSlots))
            return BankAdjustmentResult.Unavailable;

        if (delta > 0 && !_cfg.GetCVar(MonoCVars.DepositEnabled))
            return BankAdjustmentResult.DepositsDisabled;

        if (_playerManager.TryGetSessionById(userId, out var player))
        {
            if (!player.Channel.AuthType.HasStaticUserId())
                return BankAdjustmentResult.Unavailable;

            if (delta < 0 && player.AttachedEntity is { } attached && HasComp<IronmanComponent>(attached) &&
                _prefsManager.GetPreferencesOrNull(userId)?.SelectedCharacterIndex == profile.Slot)
                return BankAdjustmentResult.Ironman;
        }

        if (delta < 0 && profile.Ironman)
            return BankAdjustmentResult.Ironman;

        var balance = (long) profile.Balance + delta;
        if (balance < 0)
            return BankAdjustmentResult.InsufficientFunds;
        if (balance > int.MaxValue)
            return BankAdjustmentResult.Overflow;

        using var reservation = _prefsManager.TryLockBankAccount(userId, profile.Slot);
        if (reservation == null)
            return BankAdjustmentResult.Conflict;

        if (_prefsManager.TryGetCachedPreferences(userId, out var prefs))
        {
            if (prefs.Characters.GetValueOrDefault(profile.Slot) is not HumanoidCharacterProfile cached ||
                delta < 0 && cached.TraitPreferences.Contains(BankProfile.IronmanTrait))
                return BankAdjustmentResult.Conflict;
            if (cached.BankBalance != profile.Balance)
            {
                await ReconcileBankAsync(userId, profile.Slot, false);
                return BankAdjustmentResult.Conflict;
            }
        }

        try
        {
            if (!await _db.TryAdjustBankBalanceAsync(profile, delta, cancel))
            {
                await ReconcileBankAsync(userId, profile.Slot, false);
                return BankAdjustmentResult.Conflict;
            }
        }
        catch
        {
            await ReconcileBankAsync(userId, profile.Slot, false);
            throw;
        }

        return PublishBalance(userId, profile.Slot, (int) balance, true)
            ? BankAdjustmentResult.Applied
            : BankAdjustmentResult.AppliedSyncFailed;
    }

    private bool PublishBalance(NetUserId userId, int slot, int balance, bool sendPreferences)
    {
        try
        {
            if (!_prefsManager.UpdateCachedBankBalance(userId, slot, balance) ||
                !_playerManager.TryGetSessionById(userId, out var session))
                return true;

            if (_prefsManager.GetPreferencesOrNull(userId)?.SelectedCharacterIndex == slot)
            {
                if (session.AttachedEntity is { } uid && TryComp<BankAccountComponent>(uid, out var account))
                    UpdateBankBalance(uid, account);

                RaiseLocalEvent(new BalanceChangedEvent(session, balance));
                if (sendPreferences)
                    RefreshATMViews(session);
            }

            if (sendPreferences)
                _prefsManager.SendPreferences(session);
            return true;
        }
        catch (Exception ex)
        {
            _log.Error($"Bank session update failed ({ex.GetType().Name}).");
            return false;
        }
    }

    private async Task ReconcileBankAsync(NetUserId userId, int slot, bool savings)
    {
        try
        {
            if (_prefsManager.TryGetCachedPreferences(userId, out _))
            {
                var rows = await _db.GetBankProfilesAsync(userId.UserId, slot, default);
                PublishBalance(userId, slot, rows.Count == 1 ? rows[0].Balance : 0, true);
            }
            if (savings)
                _coins.PublishBalance(userId, await _db.GetMonoCoinsAsync(userId));
        }
        catch (Exception ex)
        {
            _log.Error($"Could not reconcile bank for {userId}, slot {slot} ({ex.GetType().Name}).");
        }
    }

    private async Task<bool> AdjustOfflineAsync(NetUserId userId, PlayerPreferences prefs,
        HumanoidCharacterProfile profile, int delta)
    {
        var slot = prefs.IndexOfCharacter(profile);
        if (slot < 0)
            return false;

        var rows = await _db.GetBankProfilesAsync(userId.UserId, slot, default);
        if (rows.Count != 1 || rows[0].Balance != profile.BankBalance)
            return false;

        return await AdjustBankBalanceAsync(rows[0], delta, default) is
            BankAdjustmentResult.Applied or BankAdjustmentResult.AppliedSyncFailed;
    }
}
