using Content.Server._Mono.MonoCoins;
using Content.Server._Mono.SafetyDepositBox; // Mono
using Content.Server.Administration.Logs;
using Content.Server.Database;
using Content.Server.GameTicking;
using Content.Server.Hands.Systems;
using Content.Server.Popups;
using Content.Server.Preferences.Managers;
using Content.Server._NF.Bank;
using Content.Shared._Mono.SafetyDepositBox; // Mono
using Content.Shared._WF.SafetyDepositBox.BUI;
using Content.Shared._WF.SafetyDepositBox.Components;
using Content.Shared._WF.SafetyDepositBox.Events;
using Content.Shared.Stacks; // Mono
using Content.Shared.Storage.EntitySystems;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Labels.Components;
using Content.Shared.Labels.EntitySystems;
using Robust.Server.GameObjects;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Containers;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;
using Robust.Shared.EntitySerialization.Systems;

namespace Content.Server._WF.SafetyDepositBox;

// Mono
public sealed partial class SafetyDepositBoxSystem : EntitySystem
{
    [Dependency] private IPrototypeManager _prototypeManager = default!;
    [Dependency] private SharedAudioSystem _audio = default!;
    [Dependency] private PopupSystem _popup = default!;
    [Dependency] private BankSystem _bankSystem = default!;
    [Dependency] private UserInterfaceSystem _uiSystem = default!;
    [Dependency] private IAdminLogManager _adminLogger = default!;
    [Dependency] private HandsSystem _hands = default!;
    [Dependency] private TransformSystem _transform = default!;
    [Dependency] private IServerDbManager _dbManager = default!;
    [Dependency] private SharedStorageSystem _storage = default!;
    [Dependency] private ItemSlotsSystem _itemSlots = default!;
    [Dependency] private SharedLabelSystem _label = default!; // Wicce: LabelSystem -> SharedLabelSystem
    [Dependency] private IServerPreferencesManager _prefsManager = default!;
    [Dependency] private GameTicker _gameTicker = default!;
    [Dependency] private IComponentFactory _componentFactory = default!;
    [Dependency] private MapLoaderSystem _loader = default!;
    [Dependency] private MonoCoinsManager _coinBase = default!; // I had to.

    private HashSet<Guid> _pendingBoxes = new();
    private Dictionary<(EntityUid Console, EntityUid Player), uint> _requests = new();
    private uint _nextRequest;

    private record struct Viewer(EntityUid Console, SafetyDepositConsoleComponent Component, EntityUid Player,
        ICommonSession Session, int CharacterIndex, int RoundId);

    public override void Initialize()
    {
        base.Initialize();

        // Mono Start
        SubscribeLocalEvent<SafetyDepositBoxComponent, ContainerIsInsertingAttemptEvent>(OnInsertAttempt);
        SubscribeLocalEvent<SafetyDepositFilterComponent, SharedStackSystem.StackMergeAttempt>(OnStackMerge);
        // Mono End
        SubscribeLocalEvent<SafetyDepositConsoleComponent, ComponentInit>(OnConsoleInit);
        SubscribeLocalEvent<SafetyDepositConsoleComponent, BoundUIOpenedEvent>(OnUIOpen);
        SubscribeLocalEvent<SafetyDepositConsoleComponent, BoundUIClosedEvent>(OnUIClose);
        SubscribeLocalEvent<SafetyDepositConsoleComponent, SafetyDepositPurchaseMessage>(OnPurchase);
        SubscribeLocalEvent<SafetyDepositConsoleComponent, SafetyDepositDepositMessage>(OnDeposit);
        SubscribeLocalEvent<SafetyDepositConsoleComponent, SafetyDepositWithdrawMessage>(OnWithdraw);
        SubscribeLocalEvent<SafetyDepositConsoleComponent, SafetyDepositRecoverMessage>(OnRecover); // Mono
        SubscribeLocalEvent<SafetyDepositConsoleComponent, SafetyDepositReclaimMessage>(OnReclaim);
        SubscribeLocalEvent<SafetyDepositConsoleComponent, EntInsertedIntoContainerMessage>(OnSlotChanged);
        SubscribeLocalEvent<SafetyDepositConsoleComponent, EntRemovedFromContainerMessage>(OnSlotChanged);
    }

    private void OnConsoleInit(EntityUid uid, SafetyDepositConsoleComponent component, ComponentInit args)
    {
        _itemSlots.AddItemSlot(uid, SafetyDepositConsoleComponent.BoxSlotId, component.BoxSlot);
    }

    private void OnUIOpen(EntityUid uid, SafetyDepositConsoleComponent component, BoundUIOpenedEvent args)
    {
        if (args.UiKey is SafetyDepositConsoleUiKey.Key)
            UpdateUI(uid, component, args.Actor);
    }

    private void OnUIClose(EntityUid uid, SafetyDepositConsoleComponent component, BoundUIClosedEvent args)
    {
        // Mono Start
        if (args.UiKey is not SafetyDepositConsoleUiKey.Key)
            return;

        _requests.Remove((uid, args.Actor));
        _recoveryOffers.Remove((uid, args.Actor));
        // Mono End
    }

    private bool IsLive(EntityUid uid) => !TerminatingOrDeleted(uid) && !EntityManager.IsQueuedForDeletion(uid);

    private bool TryViewer(EntityUid console, SafetyDepositConsoleComponent component, EntityUid player, out Viewer viewer)
    {
        viewer = default;
        if (!IsLive(console) || !IsLive(player) || !TryComp<ActorComponent>(player, out var actor) ||
            actor.PlayerSession.AttachedEntity != player || !_uiSystem.IsUiOpen(console, SafetyDepositConsoleUiKey.Key, player) ||
            !_prefsManager.TryGetCachedPreferences(actor.PlayerSession.UserId, out var prefs))
            return false;

        viewer = new Viewer(console, component, player, actor.PlayerSession, prefs.SelectedCharacterIndex, _gameTicker.RoundId);
        return true;
    }

    private bool IsCurrent(Viewer viewer)
    {
        return TryComp<SafetyDepositConsoleComponent>(viewer.Console, out var component) &&
               TryViewer(viewer.Console, component, viewer.Player, out var current) && current == viewer;
    }

    private async void UpdateUI(EntityUid consoleUid, SafetyDepositConsoleComponent component, EntityUid player)
    {
        if (!TryViewer(consoleUid, component, player, out var viewer))
            return;

        var key = (consoleUid, player);
        var request = _requests[key] = ++_nextRequest;
        try
        {
            // Get all boxes owned by this character from database
            var ownedBoxes = await _dbManager.GetPlayerSafetyDepositBoxes(viewer.Session.UserId.UserId, viewer.CharacterIndex);
            if (!_requests.TryGetValue(key, out var latest) || latest != request || !IsCurrent(viewer))
                return;

            var boxInfoList = new List<SafetyDepositBoxInfo>(ownedBoxes.Count);
            foreach (var box in ownedBoxes)
            {
                boxInfoList.Add(new SafetyDepositBoxInfo(box.BoxId, box.OwnerName, box.LastWithdrawn == null,
                    box.Nickname, box.ProtoId, box.LastWithdrawn, box.LastWithdrawnRoundId));
            }

            var boxInSlot = component.BoxSlot.Item;
            SafetyDepositBoxInfo? boxInSlotInfo = null;
            if (boxInSlot is { } item && TryComp<SafetyDepositBoxComponent>(item, out var boxComp) &&
                boxComp.BoxId is { } boxId && TryPrototype(item, out var prototype))
            {
                // Get label if it exists
                var nickname = CompOrNull<LabelComponent>(item)?.CurrentLabel;
                boxInSlotInfo = new SafetyDepositBoxInfo(boxId, boxComp.OwnerName ?? string.Empty,
                    false, nickname, prototype.ID, null, null);
            }

            var state = new SafetyDepositConsoleState(
                boxInfoList,
                0, // No cash display needed anymore
                boxInSlot != null,
                boxInSlotInfo,
                GetBoxCost(component.SmallBoxProto),
                GetBoxCost(component.MediumBoxProto),
                GetBoxCost(component.LargeBoxProto),
                viewer.RoundId);
            _uiSystem.ServerSendUiMessage(consoleUid, SafetyDepositConsoleUiKey.Key, state, viewer.Player);
        }
        catch (Exception ex)
        {
            Log.Error($"Failed to refresh safety deposit console {consoleUid}: {ex}");
            if (_requests.GetValueOrDefault(key) == request)
                Notify(viewer, "safety-deposit-unavailable");
        }
        finally
        {
            if (_requests.GetValueOrDefault(key) == request)
                _requests.Remove(key);
        }
    }

    // got tired of doing this
    public int GetBoxCost(EntProtoId boxProto)
    {
        if (_prototypeManager.TryIndex(boxProto, out var proto) &&
            proto.TryComp<SafetyDepositBoxComponent>(out var boxComponent, _componentFactory))
            return boxComponent.Cost;
        else
            return 0;
    }

    private void OnSlotChanged(EntityUid uid, SafetyDepositConsoleComponent component, ContainerModifiedMessage args)
    {
        // Update UI for anyone who has this console's UI open
        foreach (var actor in _uiSystem.GetActors(uid, SafetyDepositConsoleUiKey.Key))
        {
            UpdateUI(uid, component, actor);
        }
    }

    private void Notify(Viewer viewer, string key, bool success = false, params (string, object)[] args)
    {
        if (!IsCurrent(viewer))
            return;

        _popup.PopupEntity(Loc.GetString(key, args), viewer.Player, viewer.Player);
        _audio.PlayPvs(success ? viewer.Component.ConfirmSound : viewer.Component.ErrorSound, viewer.Console);
    }
}
