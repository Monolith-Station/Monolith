using Stopwatch = System.Diagnostics.Stopwatch;
using System.Threading;
using System.Threading.Tasks;
using Content.Server.Database;
using Content.Shared._Mono.CCVar;
using Content.Shared._Mono.Traits.Physical;
using Content.Shared._NF.Bank.Components;
using Content.Shared.Preferences;
using Robust.Shared.Network;
using Robust.Shared.Player;
using Robust.Shared.Timing;

namespace Content.Server._NF.Bank;

public sealed partial class BankSystem
{
    [Dependency] private IGameTiming _bankTiming = default!;

    private GameTick _settlementTick;
    private TimeSpan _settlementWait;

    private sealed record Payment(ICommonSession Session, EntityUid? Entity, BankChange Change)
    {
        public NetUserId User => new(Change.UserId);
        public bool Savings => Change.SavingsBefore != Change.SavingsAfter;
        public BankChange? Stored { get; } = Session.Channel.AuthType.HasStaticUserId() ? Change : null;
    }

    private Payment? PreparePayment(EntityUid actor, int delta, bool tax = true)
    {
        if (delta == 0 || !HasComp<BankAccountComponent>(actor) ||
            delta < 0 && HasComp<IronmanComponent>(actor) ||
            delta > 0 && !_cfg.GetCVar(MonoCVars.DepositEnabled) ||
            !_playerManager.TryGetSessionByEntity(actor, out var session) ||
            !_prefsManager.TryGetCachedPreferences(session.UserId, out var prefs) ||
            prefs.SelectedCharacter is not HumanoidCharacterProfile profile)
            return null;

        var savings = 0;
        if (delta > 0 && tax)
        {
            GetTaxedDepositAmount(delta, profile.BankBalance, out var sector, out savings);
            if (sector < 0 || savings < 0 || (long) sector + savings != delta)
                return null;
            delta = sector;
        }

        return PreparePayment(session, prefs, profile, delta, savings, actor);
    }

    private Payment? PreparePayment(ICommonSession session, PlayerPreferences prefs, HumanoidCharacterProfile profile,
        int delta, int savings, EntityUid? actor = null)
    {
        var slot = prefs.IndexOfCharacter(profile);
        if (slot < 0 || !ReferenceEquals(_prefsManager.GetPreferencesOrNull(session.UserId), prefs) ||
            profile.BankBalance < 0 || (long) profile.BankBalance + delta is < 0 or > int.MaxValue)
            return null;

        var before = savings == 0 ? 0L : _coins.GetMonoCoinsBalance(session.UserId) ?? 0L;
        if (before < 0 || before < -(long) savings || savings > 0 && before > long.MaxValue - savings)
            return null;

        return new Payment(session, actor, new BankChange(session.UserId.UserId, slot, profile.BankBalance,
            profile.BankBalance + delta, before, before + savings));
    }

    private bool IsCurrent(Payment payment)
    {
        return _playerManager.TryGetSessionById(payment.User, out var session) && session == payment.Session &&
               (payment.Change.After <= payment.Change.Before && payment.Change.SavingsAfter <= payment.Change.SavingsBefore ||
                _cfg.GetCVar(MonoCVars.DepositEnabled)) &&
               _prefsManager.GetPreferencesOrNull(payment.User) is { } prefs &&
               (payment.Entity is not { } entity || session.AttachedEntity == entity &&
                   prefs.SelectedCharacterIndex == payment.Change.Slot && HasComp<BankAccountComponent>(entity) &&
                   (payment.Change.After >= payment.Change.Before || !HasComp<IronmanComponent>(entity))) &&
               prefs.Characters.GetValueOrDefault(payment.Change.Slot) is HumanoidCharacterProfile profile &&
               profile.BankBalance == payment.Change.Before;
    }

    public Task<bool> TryPurchaseAsync(EntityUid buyer, int debt, Func<bool> accept,
        EntityUid? seller = null, int payout = 0)
    {
        if (debt < 0 || payout < 0)
            return Task.FromResult(false);

        var charge = debt > 0 ? PreparePayment(buyer, -debt) : null;
        var credit = payout > 0 && seller is { } owner ? PreparePayment(owner, payout) : null;
        if (debt > 0 && charge == null || payout > 0 && credit == null)
            return Task.FromResult(false);

        if (charge == null && credit == null)
            return Task.FromResult(accept());

        return SettleAsync(charge ?? credit!, charge == null ? null : credit, accept);
    }

    public Task<bool> TryDepositAsync(EntityUid actor, int amount, Func<bool> accept)
    {
        return amount > 0 && PreparePayment(actor, amount) is { } payment
            ? SettleAsync(payment, null, accept)
            : Task.FromResult(false);
    }

    internal async Task<bool> TryPayLoadoutAsync(ICommonSession session, PlayerPreferences prefs,
        HumanoidCharacterProfile profile, int amount, Func<bool> accept, Action? rollback = null)
    {
        if (amount <= 0 || !ReferenceEquals(prefs.SelectedCharacter, profile))
            return false;

        await _prefsManager.WaitForProfileWrites(session.UserId, default);
        if (!ReferenceEquals(_prefsManager.GetPreferencesOrNull(session.UserId), prefs) ||
            !_playerManager.TryGetSessionById(session.UserId, out var current) || current != session)
            return false;

        var savings = (int) Math.Clamp(_coins.GetMonoCoinsBalance(session.UserId) ?? 0L, 0L, amount);
        var payment = PreparePayment(session, prefs, profile, savings - amount, -savings);
        return payment != null && await SettleAsync(payment, null,
            () => ReferenceEquals(_prefsManager.GetPreferencesOrNull(session.UserId), prefs) && accept(), rollback);
    }

    private bool TrySettleNow(Payment? payment)
    {
        if (payment == null || !IsCurrent(payment))
            return false;

        if (_settlementTick != _bankTiming.CurTick)
        {
            _settlementTick = _bankTiming.CurTick;
            _settlementWait = TimeSpan.Zero;
        }
        if (payment.Stored != null && _settlementWait >= _bankTiming.TickPeriod)
            return false;

        var result = SettleAsync(payment, null, null);
        return result.IsCompletedSuccessfully && result.GetAwaiter().GetResult();
    }

    private async Task<bool> SettleAsync(Payment first, Payment? second, Func<bool>? accept, Action? rollback = null)
    {
        using (var firstLock = _prefsManager.TryLockBankAccount(first.User, first.Change.Slot))
        using (var secondLock = second == null ? null : _prefsManager.TryLockBankAccount(second.User, second.Change.Slot))
        using (var firstSavings = first.Savings ? _coins.TryReserve(first.User) : null)
        using (var secondSavings = second is { Savings: true } ? _coins.TryReserve(second.User) : null)
        {
            if (firstLock == null || second != null && secondLock == null ||
                first.Savings && firstSavings == null || second is { Savings: true } && secondSavings == null)
                return false;

            var stored = first.Stored ?? second?.Stored;
            var other = first.Stored == null ? null : second?.Stored;
            IBankSettlement? transaction = null;
            var committed = false;
            try
            {
                if (stored != null)
                {
                    transaction = await PrepareSettlementAsync(stored, other, accept == null);
                    if (transaction == null)
                        return false;
                }

                if (!firstLock.IsCurrent || secondLock is { IsCurrent: false } ||
                    !IsCurrent(first) || second != null && !IsCurrent(second) || accept != null && !accept())
                    return false;

                transaction?.Commit();
                committed = true;
                PublishPayment(first);
                if (second != null)
                    PublishPayment(second);
            }
            catch (Exception ex)
            {
                _log.Error($"Bank settlement failed ({ex.GetType().Name}).");
                return false;
            }
            finally
            {
                if (!committed)
                    rollback?.Invoke();
                if (transaction != null)
                {
                    var release = ReleaseSettlementAsync(transaction);
                    if (!committed)
                        await release;
                }

                if (!committed)
                {
                    if (first.Stored != null)
                        await ReconcileBankAsync(first.User, first.Change.Slot, first.Savings);
                    if (second?.Stored != null)
                        await ReconcileBankAsync(second.User, second.Change.Slot, second.Savings);
                }
            }
        }

        return true;
    }

    private async Task<IBankSettlement?> PrepareSettlementAsync(BankChange first, BankChange? second, bool immediate)
    {
        if (!immediate)
            return await _db.PrepareBankSettlementAsync(first, second, default);

        using var deadline = new CancellationTokenSource();
        var write = _db.PrepareBankSettlementAsync(first, second, deadline.Token);
        if (write.IsCompleted)
            return await write;

        var start = Stopwatch.GetTimestamp();
        try
        {
            if (write.Wait(_bankTiming.TickPeriod - _settlementWait))
                return await write;
        }
        finally
        {
            _settlementWait += Stopwatch.GetElapsedTime(start);
        }

        deadline.Cancel();
        if (await write is { } late)
            await ReleaseSettlementAsync(late);
        return null;
    }

    private async Task ReleaseSettlementAsync(IBankSettlement transaction)
    {
        try
        {
            await transaction.DisposeAsync();
        }
        catch (Exception ex)
        {
            _log.Error($"Bank transaction disposal failed ({ex.GetType().Name}).");
        }
    }

    private void PublishPayment(Payment payment)
    {
        PublishBalance(payment.User, payment.Change.Slot, payment.Change.After, false);
        if (!payment.Savings)
            return;

        try
        {
            _coins.PublishBalance(payment.User, payment.Change.SavingsAfter);
        }
        catch (Exception ex)
        {
            _log.Error($"Savings notification failed ({ex.GetType().Name}).");
        }
    }
}
