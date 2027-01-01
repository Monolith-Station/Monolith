using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Content.Server._NF.Bank;
using Content.Server._WF.SafetyDepositBox;
using Content.Server.Administration;
using Content.Server.Administration.Logs;
using Content.Server.Administration.Managers;
using Content.Server.Database;
using Content.Server.EUI;
using Content.Shared._Mono.Administration;
using Content.Shared.Administration;
using Content.Shared.Database;
using Content.Shared.Eui;
using Robust.Shared.Console;
using Robust.Shared.Network;
using Robust.Shared.Player;
using Robust.Shared.Serialization.Markdown;
using Robust.Shared.Serialization.Markdown.Mapping;
using Robust.Shared.Serialization.Markdown.Sequence;
using Robust.Shared.Serialization.Markdown.Value;

namespace Content.Server._Mono.Administration;

[AdminCommand(AdminFlags.Admin)]
public sealed partial class EconomyAdminCommand : LocalizedCommands
{
    public override string Command => "economyadmin";

    public override void Execute(IConsoleShell shell, string argStr, string[] args)
    {
        if (shell.Player is not { } player)
        {
            shell.WriteError(Loc.GetString("economy-admin-in-game"));
            return;
        }

        if (IoCManager.Resolve<IAdminManager>().HasAdminFlag(player, AdminFlags.Admin))
            IoCManager.Resolve<EuiManager>().OpenEui(new EconomyAdminEui(), player);
    }
}

public sealed partial class EconomyAdminEui : BaseEui
{
    [Dependency] private IAdminManager _admins = default!;
    [Dependency] private IAdminLogManager _logs = default!;
    [Dependency] private IServerDbManager _db = default!;
    [Dependency] private ISharedPlayerManager _players = default!;
    [Dependency] private IEntitySystemManager _systems = default!;

    private CancellationTokenSource _lifetime = new();
    private bool _busy;
    private bool _closed;
    private int _revision;
    private Guid? _owner;
    private string? _name;
    private string? _status;
    private bool _refreshFailed;
    private List<BankProfile> _bank = new();
    private List<SafetyDepositBoxSummary> _boxes = new();
    private Guid? _selectedBox;
    private SafetyBoxAdminDetails? _details;
    private EconomyAdminItemRow[] _items = [];
    private Stack<int?> _boxPages = new();
    private Stack<int> _itemPages = new();
    private int? _beforeBox;
    private int _afterItem;

    public EconomyAdminEui()
    {
        IoCManager.InjectDependencies(this);
    }

    public override void Opened()
    {
        _admins.OnPermsChanged += OnPermsChanged;
        StateDirty();
    }

    public override void Closed()
    {
        _closed = true;
        _admins.OnPermsChanged -= OnPermsChanged;
        _lifetime.Cancel();
        _lifetime.Dispose();
    }

    private bool Allowed() => !_closed && _admins.HasAdminFlag(Player, AdminFlags.Admin) &&
        _players.TryGetSessionById(Player.UserId, out var current) && current == Player;

    private void OnPermsChanged(AdminPermsChangedEventArgs args)
    {
        if (args.Player == Player && !Allowed())
            Close();
    }

    public override EuiStateBase GetNewState()
    {
        if (!Allowed())
            return new EconomyAdminState();

        return new EconomyAdminState
        {
            Revision = _revision,
            Owner = _owner,
            Name = _name,
            Status = _status,
            RefreshFailed = _refreshFailed,
            Bank = _bank.Take(BankProfile.ListLimit).Select(row =>
                new EconomyAdminBankRow(row.Slot, SingleLine(row.Name), row.Balance, row.Selected, row.Ironman)).ToArray(),
            Boxes = _boxes.Take(SafetyDepositBoxSummary.PageSize).Select(box =>
                new EconomyAdminBoxRow(box.BoxId, box.CharacterIndex, SingleLine(box.OwnerName),
                    box.Nickname == null ? null : SingleLine(box.Nickname), SingleLine(box.ProtoId),
                    box.ItemCount, box.LastWithdrawnRoundId, box.LastWithdrawn == null)).ToArray(),
            SelectedBox = _selectedBox,
            Items = _items.Take(SafetyBoxAdminDetails.ItemPageSize).ToArray(),
            HasEarlierBoxes = _boxPages.Count != 0,
            HasMoreBoxes = _boxes.Count > SafetyDepositBoxSummary.PageSize,
            HasEarlierItems = _itemPages.Count != 0,
            HasMoreItems = _items.Length > SafetyBoxAdminDetails.ItemPageSize,
        };
    }

    public override async void HandleMessage(EuiMessageBase msg)
    {
        if (msg is CloseEuiMessage)
        {
            base.HandleMessage(msg);
            return;
        }

        if (!Allowed())
        {
            Close();
            return;
        }

        if (_busy)
            return;

        _busy = true;
        _status = null;
        _refreshFailed = false;
        var cancel = _lifetime.Token;
        try
        {
            switch (msg)
            {
                case EconomyAdminLookup lookup:
                    await Lookup(lookup.Target, cancel);
                    break;
                case EconomyAdminRefresh refresh when refresh.Revision == _revision && _owner.HasValue:
                    await Refresh(cancel);
                    break;
                case EconomyAdminBoxSelect select when select.Revision == _revision &&
                    _boxes.Take(SafetyDepositBoxSummary.PageSize).Any(box => box.BoxId == select.BoxId):
                    SelectBox(select.BoxId);
                    await RefreshItems(cancel);
                    Audit(LogImpact.Low, $"inspected safety deposit box {select.BoxId} for {_owner}");
                    break;
                case EconomyAdminPage page when page.Revision == _revision && _owner.HasValue:
                    await Page(page.Items, page.Next, cancel);
                    break;
                case EconomyAdminBankAdjust adjust when adjust.Revision == _revision && _owner.HasValue:
                    await AdjustBank(adjust, cancel);
                    break;
                case EconomyAdminBoxEdit edit when edit.Revision == _revision && _owner.HasValue:
                    await EditBox(edit, cancel);
                    break;
                default:
                    _status = "economy-admin-stale";
                    break;
            }
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            _refreshFailed = _status != null && msg is EconomyAdminBankAdjust or EconomyAdminBoxEdit;
            var action = _refreshFailed ? "refresh after" : "request";
            Audit(LogImpact.High, $"economy panel {action} {msg.GetType().Name} for {_owner} failed ({ex.GetType().Name})");
            _status ??= "economy-admin-error";
        }
        finally
        {
            _busy = false;
            if (Allowed())
            {
                _revision++;
                StateDirty();
            }
        }
    }

    private async Task Lookup(string? target, CancellationToken cancel)
    {
        _owner = null;
        _name = null;
        _bank.Clear();
        _boxes.Clear();
        _boxPages.Clear();
        _beforeBox = null;
        SelectBox(null);

        target = target?.Trim();
        if (!ValidText(target, 64))
        {
            _status = "economy-admin-invalid-account";
            return;
        }

        if (!Guid.TryParse(target, out var owner))
        {
            var matches = await _db.FindBankOwnersAsync(target!, cancel);
            cancel.ThrowIfCancellationRequested();
            if (matches.Count > 1)
            {
                _status = "cmd-bank-ambiguous-owner";
                return;
            }

            owner = matches.FirstOrDefault();
            foreach (var session in _players.Sessions)
            {
                if (!session.Name.Equals(target, StringComparison.OrdinalIgnoreCase))
                    continue;

                if (owner != Guid.Empty && owner != session.UserId.UserId)
                {
                    _status = "cmd-bank-ambiguous-owner";
                    return;
                }

                owner = session.UserId.UserId;
            }
        }

        if (owner == Guid.Empty)
        {
            _status = "cmd-bank-not-found";
            return;
        }

        var userId = new NetUserId(owner);
        var record = await _db.GetPlayerRecordByUserId(userId, cancel);
        cancel.ThrowIfCancellationRequested();
        var name = _players.TryGetSessionById(userId, out var online) ? online.Name : record?.LastSeenUserName;
        _owner = owner;
        _name = name == null ? null : SingleLine(name[..Math.Min(64, name.Length)]);
        await Refresh(cancel);
        if (name == null && _bank.Count == 0 && _boxes.Count == 0)
        {
            _owner = null;
            _status = "cmd-bank-not-found";
        }
        Audit(LogImpact.Low, $"looked up economy records for {owner}");
    }

    private async Task Refresh(CancellationToken cancel)
    {
        if (_owner is not { } owner)
            return;

        _bank = await _db.GetBankProfilesAsync(owner, null, cancel);
        await RefreshBoxes(cancel);
        await RefreshItems(cancel);
    }

    private async Task RefreshBoxes(CancellationToken cancel)
    {
        if (_owner is not { } owner)
            return;

        _boxes = await _db.GetPlayerSafetyDepositBoxSummaries(owner, _beforeBox, cancel);
        if (_selectedBox is { } selected && !_boxes.Take(SafetyDepositBoxSummary.PageSize).Any(box => box.BoxId == selected))
            SelectBox(null);
    }

    private void SelectBox(Guid? box)
    {
        _selectedBox = box;
        _itemPages.Clear();
        _afterItem = 0;
        _details = null;
        _items = [];
    }

    private async Task RefreshItems(CancellationToken cancel)
    {
        if (_owner is not { } owner || _selectedBox is not { } box)
            return;

        _details = null;
        _items = [];
        var details = await _db.GetSafetyBoxAdminDetails(owner, box, _afterItem, cancel);
        cancel.ThrowIfCancellationRequested();
        if (details == null)
        {
            SelectBox(null);
            _status ??= "cmd-inspectsafetybox-not-found";
            return;
        }

        var index = _boxes.FindIndex(row => row.BoxId == box);
        if (index < 0 || index >= SafetyDepositBoxSummary.PageSize)
        {
            SelectBox(null);
            _status ??= "economy-admin-stale";
            return;
        }

        _boxes[index] = details.Box;
        _items = details.Items.Select(item => new EconomyAdminItemRow(item.Id, ReadPrototype(item.Data))).ToArray();
        _details = details with { Items = [] };
    }

    private async Task Page(bool items, bool next, CancellationToken cancel)
    {
        if (items)
        {
            if (next && _items.Length > SafetyBoxAdminDetails.ItemPageSize)
            {
                _itemPages.Push(_afterItem);
                _afterItem = _items[SafetyBoxAdminDetails.ItemPageSize - 1].Id;
            }
            else if (!next && _itemPages.TryPop(out var previous))
                _afterItem = previous;
            else
                return;

            await RefreshItems(cancel);
            return;
        }

        if (next && _boxes.Count > SafetyDepositBoxSummary.PageSize)
        {
            _boxPages.Push(_beforeBox);
            _beforeBox = _boxes[SafetyDepositBoxSummary.PageSize - 1].Id;
        }
        else if (!next && _boxPages.TryPop(out var previous))
            _beforeBox = previous;
        else
            return;

        SelectBox(null);
        await RefreshBoxes(cancel);
    }

    private async Task AdjustBank(EconomyAdminBankAdjust request, CancellationToken cancel)
    {
        var reason = request.Reason?.Trim();
        if (!ValidText(reason, 160))
        {
            _status = "cmd-bank-invalid-reason";
            return;
        }

        var account = _bank.Take(BankProfile.ListLimit).FirstOrDefault(row => row.Slot == request.Slot);
        if (account == null || request.Delta is 0 or int.MinValue)
        {
            _status = "economy-admin-invalid-amount";
            return;
        }

        cancel.ThrowIfCancellationRequested();
        var outcome = "interrupted";
        try
        {
            var result = await _systems.GetEntitySystem<BankSystem>().AdjustBankBalanceAsync(account, request.Delta, cancel);
            outcome = result is BankAdjustmentResult.Applied or BankAdjustmentResult.AppliedSyncFailed
                ? $"{result}: {account.Balance} to {(long) account.Balance + request.Delta}"
                : result.ToString();
            _status = result switch
            {
                BankAdjustmentResult.Applied => "economy-admin-bank-updated",
                BankAdjustmentResult.AppliedSyncFailed => "cmd-bank-sync-failed",
                BankAdjustmentResult.Conflict => "economy-admin-bank-conflict",
                BankAdjustmentResult.InsufficientFunds => "cmd-bank-insufficient",
                BankAdjustmentResult.Overflow => "cmd-bank-overflow",
                BankAdjustmentResult.DepositsDisabled => "cmd-bank-disabled",
                BankAdjustmentResult.Ironman => "cmd-bank-ironman",
                _ => "cmd-bank-unavailable",
            };
        }
        finally
        {
            Audit(LogImpact.High, $"bank adjustment for {account.UserId} slot {account.Slot}, delta {request.Delta}, reason {reason}: {outcome}");
        }

        _bank.Clear();
        _bank = await _db.GetBankProfilesAsync(account.UserId, null, cancel);
    }

    private async Task EditBox(EconomyAdminBoxEdit request, CancellationToken cancel)
    {
        var reason = request.Reason?.Trim();
        if (!ValidText(reason, 160))
        {
            _status = "cmd-bank-invalid-reason";
            return;
        }

        if (_details is not { } details || details.Box.BoxId != request.BoxId || request.ItemId is { } item &&
            (details.Box.LastWithdrawn.HasValue || !_items.Take(SafetyBoxAdminDetails.ItemPageSize).Any(row => row.Id == item)))
        {
            _status = "economy-admin-stale";
            return;
        }

        Guid? replacement = request.ItemId == null ? Guid.NewGuid() : null;
        cancel.ThrowIfCancellationRequested();
        var outcome = "interrupted";
        var changed = false;
        try
        {
            changed = await _systems.GetEntitySystem<SafetyDepositBoxSystem>()
                .EditStoredBoxAsync(details, request.ItemId, replacement, cancel);
            outcome = changed ? "applied" : "stale or in use";
            _status = !changed ? "economy-admin-box-conflict" : replacement.HasValue
                ? "economy-admin-box-reset" : "economy-admin-item-removed";
        }
        finally
        {
            var action = replacement is { } id
                ? $"reset ({details.Box.ItemCount} items; replacement {id})"
                : $"remove item #{request.ItemId}";
            Audit(LogImpact.High, $"{action} on safety deposit box {details.Box.BoxId} for {details.Box.OwnerUserId} " +
                $"slot {details.Box.CharacterIndex}, reason {reason}: {outcome}");
        }

        _boxes.Clear();
        SelectBox(changed && replacement.HasValue ? replacement : details.Box.BoxId);
        await RefreshBoxes(cancel);
        await RefreshItems(cancel);
    }

    private void Audit(LogImpact impact, string action) => _logs.Add(LogType.AdminCommands, impact,
        $"{Player:actor} {action:action}");

    private static bool ValidText(string? value, int limit) => value != null && value.Length > 0 && value.Length <= limit &&
        !value.Any(UnsafeCharacter);

    private static string SingleLine(string value) => string.Concat(value.Where(c => !UnsafeCharacter(c)));

    private static bool UnsafeCharacter(char c) => char.GetUnicodeCategory(c) is UnicodeCategory.Control or
        UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator;

    private static string? ReadPrototype(string? data)
    {
        if (data == null)
            return null;

        try
        {
            using var reader = new StringReader(data);
            if (DataNodeParser.ParseYamlStream(reader).FirstOrDefault()?.Root is not MappingDataNode document ||
                !document.TryGet<SequenceDataNode>("orphans", out var roots) || roots.Count != 1 ||
                roots[0] is not ValueDataNode root || !document.TryGet<SequenceDataNode>("entities", out var groups))
                return null;

            foreach (var entry in groups)
            {
                if (entry is not MappingDataNode group || !group.TryGet<ValueDataNode>("proto", out var proto) ||
                    !group.TryGet<SequenceDataNode>("entities", out var members))
                    continue;

                if (members.Any(member => member is MappingDataNode node && node.TryGet<ValueDataNode>("uid", out var uid) &&
                    uid.Value == root.Value))
                    return ValidText(proto.Value, 128) ? proto.Value : null;
            }
        }
        catch (Exception)
        {
            return null;
        }

        return null;
    }
}
