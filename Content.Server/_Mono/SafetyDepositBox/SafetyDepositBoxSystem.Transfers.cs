using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Content.Server.Database;
using Content.Server._Mono.SafetyDepositBox;
using Content.Shared._Mono.SafetyDepositBox;
using Content.Shared._NF.Bank.Components;
using Content.Shared._WF.SafetyDepositBox.BUI;
using Content.Shared._WF.SafetyDepositBox.Components;
using Content.Shared._WF.SafetyDepositBox.Events;
using Content.Shared.Database;
using Content.Shared.Labels.Components;
using Content.Shared.Preferences;
using Content.Shared.Storage;
using Robust.Server.GameObjects;
using Robust.Shared.Map;

namespace Content.Server._WF.SafetyDepositBox;

public sealed partial class SafetyDepositBoxSystem
{
    [Dependency] private MetaDataSystem _metadata = default!;
    private HashSet<EntityUid> _purchasing = new();
    private Dictionary<(EntityUid Console, EntityUid Player), RecoveryOffer> _recoveryOffers = new();

    private sealed record RecoveryOffer(Viewer Viewer, Guid BoxId, Guid Token, HashSet<int> ItemIds);

    private async void OnPurchase(EntityUid uid, SafetyDepositConsoleComponent component, SafetyDepositPurchaseMessage args)
    {
        if (!TryViewer(uid, component, args.Actor, out var viewer))
            return;

        var proto = args.BoxProto;
        if (proto != component.SmallBoxProto && proto != component.MediumBoxProto && proto != component.LargeBoxProto)
        {
            Notify(viewer, "safety-deposit-invalid-size");
            return;
        }

        var cost = GetBoxCost(proto);
        var player = viewer.Player;
        var user = viewer.Session.UserId;
        if (cost <= 0 || !TryComp<BankAccountComponent>(player, out var bank))
        {
            Notify(viewer, "safety-deposit-no-account");
            return;
        }

        var savings = _coinBase.GetMonoCoinsBalance(user) ?? 0L;
        var available = bank.Balance;
        if (available + savings < cost)
        {
            Notify(viewer, "safety-deposit-insufficient", false, ("cost", cost.ToString("N0")),
                ("bank", available.ToString("N0")), ("savings", savings.ToString("N0")));
            return;
        }

        if (!_purchasing.Add(player))
            return;

        WayfarerSafetyDepositBox? reservation = null;
        EntityUid? staged = null;
        var paid = false;
        var issued = false;
        var delivered = false;
        try
        {
            var ownerName = Name(player);
            staged = Spawn(proto);
            Freeze(staged.Value);
            reservation = await _dbManager.ReserveSafetyDepositBox(user.UserId, viewer.CharacterIndex, ownerName, proto.Id);
            if (!IsCurrent(viewer) || !IsLive(staged.Value) || !_prefsManager.TryGetCachedPreferences(user, out var prefs) ||
                prefs.SelectedCharacter is not HumanoidCharacterProfile profile || !HasComp<BankAccountComponent>(player))
                return;

            SetOwner(staged.Value, viewer, reservation.BoxId, ownerName);
            // Withdraw from bank
            if (!_bankSystem.TryBankWithdraw(viewer.Session, prefs, profile, cost, out _, true))
            {
                Notify(viewer, "safety-deposit-payment-failed");
                return;
            }

            paid = true;
            issued = await _dbManager.CompleteSafetyDepositBoxPurchase(reservation, viewer.RoundId);
            if (!issued || !IsCurrent(viewer) || !IsLive(staged.Value))
            {
                Notify(viewer, "safety-deposit-unavailable");
                return;
            }

            Deliver(staged.Value, player);
            delivered = true;
            _adminLogger.Add(LogType.Action, LogImpact.Medium,
                $"{viewer.Session:actor} purchased safety deposit box {reservation.BoxId} for {cost} credits");
            Notify(viewer, "safety-deposit-purchased", true, ("id", reservation.BoxId.ToString()[..8]));
        }
        catch (Exception ex)
        {
            Log.Error($"Safety deposit purchase failed for {user}: {ex}");
            _adminLogger.Add(LogType.Action, LogImpact.High,
                $"{viewer.Session:actor} failed safety deposit purchase {reservation?.BoxId}, charged: {paid}");
            Notify(viewer, "safety-deposit-unavailable");
        }
        finally
        {
            if (!delivered)
            {
                Del(staged);
                if (reservation != null)
                    await ResolveUndeliveredPurchase(viewer, reservation, paid, issued);
            }
            _purchasing.Remove(player);
            if (IsCurrent(viewer))
                UpdateUI(uid, component, player);
        }
    }

    private async Task ResolveUndeliveredPurchase(Viewer viewer, WayfarerSafetyDepositBox reservation, bool paid, bool issued)
    {
        var resolved = false;
        try
        {
            if (!paid)
                resolved = await _dbManager.CancelSafetyDepositBoxPurchase(reservation);
            else if (!issued)
                resolved = await _dbManager.CompleteSafetyDepositBoxPurchase(reservation, null);
            else
                resolved = await _dbManager.DepositSafetyDepositBoxItems(reservation.BoxId, reservation.OwnerUserId,
                    reservation.CharacterIndex, reservation.ProtoId, viewer.RoundId, [], null);
        }
        catch (Exception ex)
        {
            Log.Error($"Failed to resolve safety deposit reservation {reservation.BoxId}: {ex}");
        }

        _adminLogger.Add(LogType.Action, resolved ? LogImpact.Medium : LogImpact.High,
            $"{viewer.Session:actor} safety deposit reservation {reservation.BoxId}, charged: {paid}, issued: {issued}, {(paid ? "stored" : "cancelled")}: {resolved}");
    }

    private async void OnDeposit(EntityUid uid, SafetyDepositConsoleComponent component, SafetyDepositDepositMessage args)
    {
        if (!TryViewer(uid, component, args.Actor, out var viewer))
            return;

        // Check if there's a box in the slot
        if (component.BoxSlot.Item is not { } box || !IsLive(box) ||
            !TryComp<SafetyDepositBoxComponent>(box, out var info) || info.BoxId != args.BoxId ||
            !TryComp<StorageComponent>(box, out var storage) || !TryComp<SafetyDepositFilterComponent>(box, out var filter) ||
            !TryPrototype(box, out var prototype))
        {
            Notify(viewer, "safety-deposit-invalid-box");
            return;
        }

        // Verify ownership
        var owner = viewer.Session.UserId.UserId;
        var id = args.BoxId;
        if (info.OwnerId != owner || info.CharacterIndex != viewer.CharacterIndex)
        {
            Notify(viewer, "safety-deposit-not-owner");
            return;
        }

        if (!_pendingBoxes.Add(id))
            return;

        var fallback = Transform(uid).Coordinates;
        var saved = false;
        string? rejected = null;
        try
        {
            // Serialize each item in the box - store prototype + component data
            var data = new List<string>(storage.Container.ContainedEntities.Count);
            foreach (var item in storage.Container.ContainedEntities)
            {
                if (!CanDepositItem(filter, item))
                {
                    if (IsLive(item))
                        rejected = Name(item);
                    return;
                }

                using var writer = new StringWriter();
                if (!_loader.TrySaveEntity(item, writer) || writer.GetStringBuilder().Length == 0)
                    return;
                data.Add(writer.ToString());
            }

            // Get nickname from label if it exists
            var nickname = CompOrNull<LabelComponent>(box)?.CurrentLabel;
            if (!IsCurrent(viewer) || component.BoxSlot.Item != box || !IsLive(box))
                return;

            _transform.DetachEntity(box);
            Freeze(box);
            if (Transform(box).ParentUid.IsValid() || component.BoxSlot.Item == box)
                return;

            saved = await _dbManager.DepositSafetyDepositBoxItems(id, owner, viewer.CharacterIndex,
                prototype.ID, viewer.RoundId, data, string.IsNullOrEmpty(nickname) ? null : nickname);
            if (!saved)
                return;

            Del(box);
            _adminLogger.Add(LogType.Action, LogImpact.Medium,
                $"{viewer.Session:actor} deposited safety deposit box {id} with {data.Count} items");
            Notify(viewer, "safety-deposit-saved", true);
        }
        catch (Exception ex)
        {
            Log.Error($"Safety deposit failed for {id}: {ex}");
        }
        finally
        {
            _pendingBoxes.Remove(id);
            if (!saved)
            {
                if (IsLive(box) && !Transform(box).ParentUid.IsValid())
                    ReturnBox(viewer, box, fallback);
                _adminLogger.Add(LogType.Action, LogImpact.Medium, $"{viewer.Session:actor} failed to deposit safety deposit box {id}");
                if (rejected != null)
                    Notify(viewer, "safety-deposit-restricted", false, ("item", rejected));
                else
                    Notify(viewer, component.BoxSlot.Item == box ? "safety-deposit-save-failed" : "safety-deposit-returned");
            }
            if (IsCurrent(viewer))
                UpdateUI(uid, component, viewer.Player);
        }
    }

    private void OnWithdraw(EntityUid uid, SafetyDepositConsoleComponent component, SafetyDepositWithdrawMessage args)
    {
        if (TryViewer(uid, component, args.Actor, out var viewer))
        {
            _recoveryOffers.Remove((uid, args.Actor));
            _ = WithdrawBoxAsync(viewer, args.BoxId, false);
        }
    }

    private void OnRecover(EntityUid uid, SafetyDepositConsoleComponent component, SafetyDepositRecoverMessage args)
    {
        var key = (uid, args.Actor);
        if (!TryViewer(uid, component, args.Actor, out var viewer) ||
            !_recoveryOffers.TryGetValue(key, out var offer) || offer.Viewer != viewer ||
            offer.BoxId != args.BoxId || offer.Token != args.Token || _pendingBoxes.Contains(args.BoxId))
            return;

        _recoveryOffers.Remove(key);
        _ = WithdrawBoxAsync(viewer, args.BoxId, false, offer);
    }

    private void OnReclaim(EntityUid uid, SafetyDepositConsoleComponent component, SafetyDepositReclaimMessage args)
    {
        if (TryViewer(uid, component, args.Actor, out var viewer))
            _ = WithdrawBoxAsync(viewer, args.BoxId, true);
    }

    private async Task WithdrawBoxAsync(Viewer viewer, Guid boxId, bool reclaim, RecoveryOffer? recovery = null)
    {
        if (!_pendingBoxes.Add(boxId))
            return; // already being processed

        EntityUid? staged = null;
        var issued = false;
        var id = reclaim ? Guid.NewGuid() : boxId;
        var outcome = "rejected";
        var fallback = Transform(viewer.Console).Coordinates;
        var overflow = new List<EntityUid>();
        var overflowCount = 0;
        var skipped = 0;
        try
        {
            // Get box from database
            var box = await _dbManager.GetSafetyDepositBox(boxId);
            if (!IsCurrent(viewer))
                return;
            if (box == null || box.OwnerUserId != viewer.Session.UserId.UserId || box.CharacterIndex != viewer.CharacterIndex)
            {
                Notify(viewer, "safety-deposit-not-owner");
                return;
            }

            // Verify box is actually lost (withdrawn in previous round with no items)
            var lost = box.LastWithdrawn.HasValue && box.LastWithdrawnRoundId.HasValue &&
                       box.LastWithdrawnRoundId != viewer.RoundId && box.Items.Count == 0;
            if (reclaim ? !lost : box.LastWithdrawn != null)
            {
                Notify(viewer, reclaim ? "safety-deposit-not-lost" : "safety-deposit-in-world");
                return;
            }

            if (recovery != null && !recovery.ItemIds.SetEquals(box.Items.Select(item => item.Id)))
            {
                Notify(viewer, "safety-deposit-unavailable");
                return;
            }

            staged = Spawn(box.ProtoId);
            // Use current character name instead of stored name in case they changed it
            SetOwner(staged.Value, viewer, id, Name(viewer.Player));
            // Restore nickname if one was saved
            if (!string.IsNullOrEmpty(box.Nickname))
                _label.Label(staged.Value, box.Nickname);

            if (!RestoreItems(staged.Value, box, recovery != null, overflow, out skipped))
            {
                outcome = "restore failed";
                if (!reclaim && recovery == null && IsCurrent(viewer) && HasComp<StorageComponent>(staged.Value))
                {
                    var offer = new RecoveryOffer(viewer, boxId, Guid.NewGuid(), box.Items.Select(item => item.Id).ToHashSet());
                    _recoveryOffers[(viewer.Console, viewer.Player)] = offer;
                    _uiSystem.ServerSendUiMessage(viewer.Console, SafetyDepositConsoleUiKey.Key,
                        new SafetyDepositRecoveryOfferedMessage(boxId, offer.Token), viewer.Player);
                }
                Notify(viewer, "safety-deposit-restore-failed");
                return;
            }

            overflowCount = overflow.Count;
            foreach (var item in overflow)
                Freeze(item);
            Freeze(staged.Value);
            if (!CanDeliverWithdrawal(viewer, staged.Value, overflow) ||
                !await _dbManager.TryWithdrawSafetyDepositBox(box, viewer.RoundId, reclaim ? id : null))
            {
                Notify(viewer, "safety-deposit-unavailable");
                return;
            }

            if (!CanDeliverWithdrawal(viewer, staged.Value, overflow))
            {
                outcome = await RestoreInterruptedWithdrawal(box, id, viewer.RoundId)
                    ? "returned to storage" : "storage changed during rollback";
                Notify(viewer, "safety-deposit-unavailable");
                return;
            }

            issued = true;
            Deliver(staged.Value, viewer.Player);
            if (recovery == null)
            {
                outcome = "issued";
                Notify(viewer, reclaim ? "safety-deposit-reclaimed" : "safety-deposit-retrieved", true);
            }
            else
            {
                outcome = "recovered";
                DropOverflow(overflow, _transform.GetMoverCoordinates(viewer.Player));
                overflow.Clear();
                Notify(viewer, "safety-deposit-recovered", true, ("dropped", overflowCount), ("skipped", skipped));
            }
        }
        catch (Exception ex)
        {
            outcome = "transfer failed";
            Log.Error($"Safety deposit withdrawal failed for {boxId}: {ex}");
            Notify(viewer, "safety-deposit-unavailable");
        }
        finally
        {
            _pendingBoxes.Remove(boxId);
            if (!issued)
            {
                Del(staged);
                foreach (var item in overflow)
                    Del(item);
            }
            else
            {
                if (overflow.Count > 0)
                {
                    var at = IsLive(viewer.Console) && Transform(viewer.Console).MapUid != null
                        ? _transform.GetMoverCoordinates(viewer.Console)
                        : fallback;
                    DropOverflow(overflow, at);
                }

                if (staged is { } box && IsLive(box) && !Transform(box).ParentUid.IsValid())
                    ReturnBox(viewer, box, fallback);
            }

            var action = reclaim ? "reclaim" : recovery != null ? "recovery" : "withdrawal";
            var details = issued && recovery != null ? $" ({overflowCount} overflow, {skipped} unloadable)" : string.Empty;
            _adminLogger.Add(LogType.Action, issued && skipped > 0 ? LogImpact.High : LogImpact.Medium,
                $"{viewer.Session:actor} safety deposit {action} {boxId} as {id}: {outcome}{details}");
            if (IsCurrent(viewer))
                UpdateUI(viewer.Console, viewer.Component, viewer.Player);
        }
    }

    private async Task<bool> RestoreInterruptedWithdrawal(WayfarerSafetyDepositBox snapshot, Guid id, int roundId)
    {
        var data = snapshot.Items.Select(item => item.EntityData).ToList();
        var delay = 1;
        while (true)
        {
            try
            {
                if (await _dbManager.DepositSafetyDepositBoxItems(id, snapshot.OwnerUserId, snapshot.CharacterIndex,
                        snapshot.ProtoId, roundId, data, snapshot.Nickname))
                    return true;

                var current = await _dbManager.GetSafetyDepositBox(id);
                if (current != null && current.Id == snapshot.Id && current.LastWithdrawn == null &&
                    current.Items.Select(item => item.EntityData).Order().SequenceEqual(data.Order()))
                    return true;

                Log.Error($"Safety deposit box {id} changed during rollback. Refusing to overwrite it.");
                return false;
            }
            catch (Exception ex)
            {
                Log.Error($"Couldn't restore safety deposit box {id}. Retrying in {delay}s: {ex}");
                await Robust.Shared.Timing.Timer.Delay(TimeSpan.FromSeconds(delay));
                delay = Math.Min(delay * 2, 60);
            }
        }
    }

    private bool CanDeliverWithdrawal(Viewer viewer, EntityUid box, List<EntityUid> overflow)
    {
        return IsCurrent(viewer) && IsLive(box) && Transform(viewer.Player).MapUid != null && overflow.TrueForAll(IsLive);
    }

    private void DropOverflow(List<EntityUid> overflow, EntityCoordinates at)
    {
        foreach (var item in overflow)
        {
            if (!IsLive(item) || Transform(item).ParentUid.IsValid())
                continue;

            if (!IsLive(at.EntityId) || Transform(at.EntityId).MapUid == null)
            {
                Log.Error($"No drop location for recovered safety deposit item {ToPrettyString(item)}.");
                continue;
            }

            _transform.SetCoordinates(item, at);
            _transform.SetLocalRotation(item, Angle.Zero);
        }
    }

    private void SetOwner(EntityUid box, Viewer viewer, Guid id, string name)
    {
        var info = Comp<SafetyDepositBoxComponent>(box);
        info.BoxId = id;
        info.OwnerId = viewer.Session.UserId.UserId;
        info.CharacterIndex = viewer.CharacterIndex;
        info.OwnerName = name;
        Dirty(box, info);
    }

    private void Freeze(EntityUid uid)
    {
        _uiSystem.CloseUis(uid);
        _metadata.SetEntityPaused(uid, true);
        var children = Transform(uid).ChildEnumerator;
        while (children.MoveNext(out var child))
            Freeze(child);
    }

    private void Deliver(EntityUid box, EntityUid player)
    {
        _transform.SetCoordinates(box, Transform(player).Coordinates);
        // Try to put it in player's hands or place it near them
        if (!_hands.TryPickupAnyHand(player, box))
            _transform.SetLocalRotation(box, Angle.Zero);
    }

    private void ReturnBox(Viewer viewer, EntityUid box, EntityCoordinates fallback)
    {
        if (IsLive(viewer.Console) && TryComp<SafetyDepositConsoleComponent>(viewer.Console, out var console))
        {
            if (console.BoxSlot.Item == null && _itemSlots.TryInsert(viewer.Console, console.BoxSlot, box, null))
                return;
            fallback = Transform(viewer.Console).Coordinates;
        }

        if (IsCurrent(viewer))
            Deliver(box, viewer.Player);
        else if (IsLive(fallback.EntityId))
            _transform.SetCoordinates(box, fallback);
        else
            Log.Error($"No return location for safety deposit box {ToPrettyString(box)}.");
    }
}
