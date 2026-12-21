using System.Threading.Tasks;
using Content.Server.Database;
using Content.Shared._Mono.MonoCoins;
using Robust.Server.Player;
using Robust.Shared.Network;
using System.Collections.Concurrent;

namespace Content.Server._Mono.MonoCoins;

/// <summary>
/// System that handles MonoCoins balance for players.
/// </summary>
public sealed partial class MonoCoinsManager
{
    [Dependency] private IPlayerManager _player = default!;
    [Dependency] private IServerDbManager _db = default!;
    [Dependency] private INetManager _net = default!;

    private readonly ConcurrentDictionary<NetUserId, long> _cachedBalance = new();

    public void Initialize()
    {
        _net.RegisterNetMessage<MsgMonoCoins>();
        _net.RegisterNetMessage<MsgMonoCoinsRequest>(OnRequestBalance);
        _net.Connected += OnConnected;
        _net.Disconnect += OnDisconnected;
    }

    /// <summary>
    /// Handles requests for MonoCoins balance from clients.
    /// </summary>
    private void OnRequestBalance(MsgMonoCoinsRequest msg)
    {
        SendBalance(msg.MsgChannel);
    }

    private void OnConnected(object? sender, NetChannelArgs e)
    {
        SendBalance(e.Channel, true);
    }

    private void OnDisconnected(object? sender, NetDisconnectedArgs e)
    {
        if (!_player.TryGetSessionById(e.Channel.UserId, out var session) || session.Channel == e.Channel)
            _cachedBalance.TryRemove(e.Channel.UserId, out _);
    }

    private async void SendBalance(INetChannel player, bool refresh = false)
    {
        try
        {
            var balance = await GetMonoCoinsBalanceAsync(player.UserId, refresh);
            if (player.IsConnected)
                _net.ServerSendMessage(new MsgMonoCoins { Coins = balance }, player);
        }
        catch (Exception ex)
        {
            Logger.GetSawmill("monocoins").Error($"Savings refresh failed ({ex.GetType().Name}).");
        }
    }

    /// <summary>
    /// Gets the MonoCoins balance for a player from the cache or the database.
    /// </summary>
    /// <param name="userId">The player's UserId</param>
    /// <returns>The player's MonoCoins balance, or 0 if not found</returns>
    public async Task<long> GetMonoCoinsBalanceAsync(NetUserId userId, bool refresh = false)
    {
        if (!refresh && !_pending.ContainsKey(userId) && _cachedBalance.TryGetValue(userId, out var balance))
            return balance;

        using var reservation = await ReserveAsync(userId);
        if (!refresh && _cachedBalance.TryGetValue(userId, out balance))
            return balance;

        _cachedBalance.TryRemove(userId, out _);
        balance = await _db.GetMonoCoinsAsync(userId);
        _cachedBalance[userId] = balance;
        return balance;
    }

    public long? GetMonoCoinsBalance(NetUserId userId)
    {
        return _cachedBalance.TryGetValue(userId, out var balance) ? balance : null;
    }

    /// <summary>
    /// Sets the MonoCoins balance for a player in the database.
    /// </summary>
    /// <param name="userId">The player's UserId</param>
    /// <param name="balance">The new balance</param>
    public async Task SetMonoCoinsBalanceAsync(NetUserId userId, long balance)
    {
        using var reservation = await ReserveAsync(userId);
        await _db.SetMonoCoinsAsync(userId, balance);
        PublishBalance(userId, Math.Max(0L, balance));
    }

    /// <summary>
    /// Adds MonoCoins to a player's balance in the database.
    /// </summary>
    /// <param name="userId">The player's UserId</param>
    /// <param name="amount">The amount to add</param>
    /// <returns>The new balance</returns>
    public async Task<long> AddMonoCoinsAsync(NetUserId userId, long amount)
    {
        using var reservation = await ReserveAsync(userId);
        var balance = await _db.AddMonoCoinsAsync(userId, amount);
        PublishBalance(userId, balance);
        return balance;
    }

    public async Task<(long Sender, long Recipient)?> TryTransferAsync(NetUserId sender, NetUserId recipient, long amount)
    {
        if (amount <= 0 || sender == recipient)
            return null;

        var senderFirst = sender.UserId.CompareTo(recipient.UserId) < 0;
        using var first = await ReserveAsync(senderFirst ? sender : recipient);
        using var second = await ReserveAsync(senderFirst ? recipient : sender);
        (long Sender, long Recipient)? result = null;
        try
        {
            result = await _db.TryTransferMonoCoinsAsync(sender.UserId, recipient.UserId, amount);
        }
        finally
        {
            if (result == null)
            {
                await ReconcileAsync(sender);
                await ReconcileAsync(recipient);
            }
        }

        if (result is not { } balances)
            return null;

        _cachedBalance[sender] = balances.Sender;
        _cachedBalance[recipient] = balances.Recipient;
        NotifyBalance(sender, balances.Sender);
        NotifyBalance(recipient, balances.Recipient);
        return balances;
    }

    private async Task ReconcileAsync(NetUserId userId)
    {
        try
        {
            var balance = await _db.GetMonoCoinsAsync(userId);
            if (GetMonoCoinsBalance(userId) != balance)
                PublishBalance(userId, balance);
        }
        catch (Exception ex)
        {
            _cachedBalance.TryRemove(userId, out _);
            Logger.GetSawmill("monocoins").Error($"Savings reconciliation failed ({ex.GetType().Name}).");
        }
    }

    private Dictionary<NetUserId, TaskCompletionSource> _pending = new();

    private async Task<IDisposable> ReserveAsync(NetUserId userId)
    {
        while (_pending.TryGetValue(userId, out var active))
            await active.Task;

        return TryReserve(userId)!;
    }

    internal IDisposable? TryReserve(NetUserId userId)
    {
        if (_pending.ContainsKey(userId))
            return null;

        _pending.Add(userId, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        return new Reservation(this, userId);
    }

    private sealed class Reservation(MonoCoinsManager owner, NetUserId userId) : IDisposable
    {
        public void Dispose()
        {
            if (owner._pending.Remove(userId, out var active))
                active.SetResult();
        }
    }

    internal void PublishBalance(NetUserId userId, long balance)
    {
        _cachedBalance[userId] = balance;
        NotifyBalance(userId, balance);
    }

    private void NotifyBalance(NetUserId userId, long balance)
    {
        try
        {
            if (_player.TryGetSessionById(userId, out var session))
                _net.ServerSendMessage(new MsgMonoCoins { Coins = balance }, session.Channel);
        }
        catch (Exception ex)
        {
            Logger.GetSawmill("monocoins").Error($"Savings notification failed ({ex.GetType().Name}).");
        }
    }
}
