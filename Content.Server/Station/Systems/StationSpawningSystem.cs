using Content.Server.Access.Systems;
using Content.Server.Humanoid;
using Content.Server.IdentityManagement;
using Content.Server.Mind.Commands;
using Content.Server.PDA;
using Content.Server.Station.Components;
using Content.Shared.Access.Components;
using Content.Shared.Access.Systems;
using Content.Shared.CCVar;
using Content.Shared.Clothing;
using Content.Shared.DetailExaminable;
using Content.Shared.Humanoid;
using Content.Shared.Humanoid.Prototypes;
using Content.Shared.PDA;
using Content.Shared.Preferences;
using Content.Shared.Preferences.Loadouts;
using Content.Shared.Random;
using Content.Shared.Random.Helpers;
using Content.Shared.Roles;
using Content.Shared.Station;
using JetBrains.Annotations;
using Robust.Shared.Configuration;
using Robust.Shared.Map;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;
using Robust.Shared.Utility;
using Content.Server.Spawners.Components;
using Content.Shared._NF.Bank.Components; // DeltaV
using Content.Server._Mono.MonoCoins; // Mono
using Content.Server._Mono.Persistence; // Mono
using Content.Server._NF.Bank; // Frontier
using Content.Server.Preferences.Managers; // Frontier
using System.Linq;
using Content.Shared.NameIdentifier; // Frontier
using Content.Server._EinsteinEngines.Silicon.IPC;
using Content.Shared.Radio.Components; // Goobstation

namespace Content.Server.Station.Systems;

/// <summary>
/// Manages spawning into the game, tracking available spawn points.
/// Also provides helpers for spawning in the player's mob.
/// </summary>
[PublicAPI]
public sealed partial class StationSpawningSystem : SharedStationSpawningSystem
{
    [Dependency] private SharedAccessSystem _accessSystem = default!;
    [Dependency] private ActorSystem _actors = default!;
    [Dependency] private IdCardSystem _cardSystem = default!;
    [Dependency] private IConfigurationManager _configurationManager = default!;
    [Dependency] private HumanoidAppearanceSystem _humanoidSystem = default!;
    [Dependency] private IdentitySystem _identity = default!;
    [Dependency] private MetaDataSystem _metaSystem = default!;
    [Dependency] private SharedTransformSystem _spawnTransform = default!; // Mono
    [Dependency] private PdaSystem _pdaSystem = default!;
    [Dependency] private IPrototypeManager _prototypeManager = default!;
    [Dependency] private IRobustRandom _random = default!;
    [Dependency] private IDependencyCollection _dependencyCollection = default!; // Frontier
    [Dependency] private IServerPreferencesManager _preferences = default!; // Frontier
    [Dependency] private InternalEncryptionKeySpawner _internalEncryption = default!; // Goobstation

    [Dependency] private BankSystem _bank = default!; // Frontier
    [Dependency] private MonoCoinsManager _coins = default!; // Mono
    [Dependency] private PersistentProfileSystem _persistence = default!; // Mono
    private bool _randomizeCharacters;

    /// <inheritdoc/>
    public override void Initialize()
    {
        base.Initialize();
        Subs.CVar(_configurationManager, CCVars.ICRandomCharacters, e => _randomizeCharacters = e, true);
    }

    /// <summary>
    /// Mono - Attempts to spawn a player character onto the given station.
    /// </summary>
    /// <param name="station">Station to spawn onto.</param>
    /// <param name="job">The job to assign, if any.</param>
    /// <param name="profile">The character profile to use, if any.</param>
    /// <param name="stationSpawning">Resolve pattern, the station spawning component for the station.</param>
    /// <param name="spawnPointType">Delta-V: Set desired spawn point type.</param>
    /// <param name="session">Frontier: The session associated with the character, if any.</param>
    /// <returns>The resulting player character, if any.</returns>
    /// <exception cref="ArgumentException">Thrown when the given station is not a station.</exception>
    /// <remarks>
    /// This only spawns the character, and does none of the mind-related setup you'd need for it to be playable.
    /// </remarks>
    public EntityUid? SpawnPlayerCharacterOnStation(EntityUid? station, ProtoId<JobPrototype>? job, HumanoidCharacterProfile? profile, StationSpawningComponent? stationSpawning = null, SpawnPointType spawnPointType = SpawnPointType.Unset, ICommonSession? session = null, // Frontier: add session
        RoundStartLoadout? roundStart = null)
    {
        if (station != null && !Resolve(station.Value, ref stationSpawning))
            throw new ArgumentException("Tried to use a non-station entity as a station!", nameof(station));

        // Delta-V: Set desired spawn point type.
        // Frontier: add session
        var ev = new PlayerSpawningEvent(job, profile, station, spawnPointType, session) { RoundStart = roundStart };

        RaiseLocalEvent(ev);
        DebugTools.Assert(ev.SpawnResult is { Valid: true } or null);

        return ev.SpawnResult;
    }

    //TODO: Figure out if everything in the player spawning region belongs somewhere else.
    #region Player spawning helpers

    /// <summary>
    /// Mono - Spawns in a player's mob according to their job and character information at the given coordinates.
    /// Used by systems that need to handle spawning players.
    /// </summary>
    /// <param name="coordinates">Coordinates to spawn the character at.</param>
    /// <param name="job">Job to assign to the character, if any.</param>
    /// <param name="profile">Appearance profile to use for the character.</param>
    /// <param name="station">The station this player is being spawned on.</param>
    /// <param name="entity">The entity to use, if one already exists.</param>
    /// <param name="session">Frontier: The session associated with the entity, if one exists.</param>
    /// <returns>The spawned entity</returns>
    public EntityUid SpawnPlayerMob(
        EntityCoordinates coordinates,
        ProtoId<JobPrototype>? job,
        HumanoidCharacterProfile? profile,
        EntityUid? station,
        EntityUid? entity = null,
        ICommonSession? session = null, // Frontier
        RoundStartLoadout? roundStart = null)
    {
        _prototypeManager.TryIndex(job ?? string.Empty, out var prototype);
        RoleLoadout? loadout = null;

        // Need to get the loadout up-front to handle names if we use an entity spawn override.
        var jobLoadout = LoadoutSystem.GetJobPrototype(prototype?.ID);

        if (_prototypeManager.TryIndex(jobLoadout, out RoleLoadoutPrototype? roleProto))
        {
            profile?.Loadouts.TryGetValue(jobLoadout, out loadout);

            loadout = loadout?.Role == jobLoadout ? loadout.Clone() : null;
            // Set to default if not present
            if (loadout == null)
            {
                loadout = new RoleLoadout(jobLoadout);
                loadout.SetDefault(profile, session, _prototypeManager);
            }
            if (profile != null && (prototype?.JobEntity != null || !_randomizeCharacters))
                loadout.EnsureValid(profile, session, _dependencyCollection);
        }

        // If we're not spawning a humanoid, we're gonna exit early without doing all the humanoid stuff.
        if (prototype?.JobEntity != null)
        {
            DebugTools.Assert(entity is null);
            var jobEntity = EntityManager.SpawnEntity(prototype.JobEntity, coordinates);
            // Mono Start
            if (roundStart is { SinglePayment: true })
                roundStart.Mob = jobEntity;
            // Mono End
            MakeSentientCommand.MakeSentient(jobEntity, EntityManager);

            // Make sure custom names get handled, what is gameticker control flow whoopy.
            if (loadout != null)
            {
                EquipRoleName(jobEntity, loadout, roleProto!);
            }

            DoJobSpecials(job, jobEntity);
            _identity.QueueIdentityUpdate(jobEntity);
            return jobEntity;
        }

        string speciesId;
        if (_randomizeCharacters)
        {
            var weightId = _configurationManager.GetCVar(CCVars.ICRandomSpeciesWeights);
            var weights = _prototypeManager.Index<WeightedRandomSpeciesPrototype>(weightId);
            speciesId = weights.Pick(_random);
        }
        else if (profile != null)
        {
            speciesId = profile.Species;
        }
        else
        {
            speciesId = SharedHumanoidAppearanceSystem.DefaultSpecies;
        }

        if (!_prototypeManager.TryIndex<SpeciesPrototype>(speciesId, out var species))
            throw new ArgumentException($"Invalid species prototype was used: {speciesId}");

        entity ??= Spawn(species.Prototype, coordinates);
        // Mono Start
        if (roundStart is { SinglePayment: true })
            roundStart.Mob = entity;
        // Mono End

        if (_randomizeCharacters)
        {
            profile = HumanoidCharacterProfile.RandomWithSpecies(speciesId);
            loadout?.EnsureValid(profile, session, _dependencyCollection);
        }

        var budget = 0;
        var slot = -1;
        var allowPurchases = false;
        var groups = loadout?.SelectedLoadouts.OrderBy(x => roleProto!.Groups.FindIndex(e => e == x.Key)).ToArray();
        // Note: since this is stored per character, we don't have a cached
        //       reference for randomly generated characters.
        if (groups != null && session != null && profile != null &&
            _preferences.TryGetCachedPreferences(session.UserId, out var prefs) && prefs.TryIndexOfCharacter(profile, out slot))
        {
            var savings = Math.Clamp(_coins.GetMonoCoinsBalance(session.UserId) ?? 0L, 0L, int.MaxValue);
            var available = (int) Math.Min(int.MaxValue, profile.BankBalance + savings);
            int GearCost()
            {
                var total = 0;
                foreach (var group in groups)
                {
                    foreach (var item in group.Value)
                    {
                        if (_prototypeManager.TryIndex(item.Prototype, out var selection) &&
                            selection.Price > 0 && selection.Price <= available - total)
                            total += selection.Price;
                    }
                }
                return total;
            }

            var cost = GearCost();
            if (roundStart != null && loadout != null && (cost > 0 || loadout.InventoryLayout.Any(p => p.Purchased && !p.Uplink)))
            {
                var mob = entity.Value;
                var started = false;
                roundStart.Mob = mob;
                roundStart.Equip = async (canFinish, finish) =>
                {
                    if (started || !canFinish())
                        return;
                    started = true;
                    var pending = new List<(PackedItem Item, Func<EntityUid?> Place)>();
                    bool Valid()
                    {
                        if (!canFinish() || TerminatingOrDeleted(mob) || EntityManager.IsQueuedForDeletion(mob) ||
                            GearCost() != cost || !_prototypeManager.TryIndex(job ?? string.Empty, out JobPrototype? live) || live != prototype)
                            return false;
                        var check = loadout.Clone();
                        check.EnsureValid(profile, session, _dependencyCollection);
                        if (!check.Equals(loadout))
                            return false;
                        if (pending.Count == 0)
                            return true;

                        var offers = LoadoutShopPrototype.GetOffers(live, check, profile, session, _dependencyCollection);
                        return pending.All(p => offers.Prices.GetValueOrDefault(p.Item.Prototype.ID) == p.Item.Price);
                    }

                    // Mono Start
                    if (roundStart.SinglePayment)
                    {
                        var origin = Transform(mob).Coordinates;
                        if (!origin.IsValid(EntityManager))
                            return;
                        var stagedId = EquipSpawn(mob, profile, session, prototype, loadout, groups, cost, slot, true, pending,
                            reservedCost: cost);
                        var total = cost;
                        foreach (var item in pending)
                        {
                            if (item.Place() == null)
                                return;
                            total += item.Item.Price;
                        }

                        _spawnTransform.DetachEntity(mob, Transform(mob));
                        _metaSystem.SetEntityPaused(mob, true);
                        bool Ready() => Valid() && origin.IsValid(EntityManager) &&
                            !EntityManager.IsQueuedForDeletion(origin.EntityId);
                        if (total == 0 ? !Ready() : !await _bank.TryPayLoadoutAsync(session, prefs, profile, total, Ready))
                            return;

                        _spawnTransform.SetCoordinates(mob, origin);
                        _metaSystem.SetEntityPaused(mob, false);
                        FinishSpawn(mob, job, profile, station, session, prototype, loadout, slot, stagedId);
                        finish();
                        ReleasePresetDrops(mob);
                        return;
                    }
                    // Mono End
                    var paid = cost == 0 || await _bank.TryPayLoadoutAsync(session, prefs, profile, cost, Valid);
                    if (!canFinish())
                        return;
                    var id = EquipSpawn(mob, profile, session, prototype, loadout, groups, paid ? cost : 0, slot, paid, pending);
                    if (pending.Count > 0 && _preferences.GetPreferencesOrNull(session.UserId) is { } current &&
                        current.SelectedCharacterIndex == slot && current.SelectedCharacter is HumanoidCharacterProfile charged)
                        await PayInventoryAsync(session, current, charged, pending, Valid);
                    if (!canFinish())
                        return;
                    FinishSpawn(mob, job, profile, station, session, prototype, loadout, slot, id);
                    ReleasePresetDrops(mob);
                    finish();
                };
                return mob;
            }

            if (cost > 0 && _bank.TryBankWithdraw(session, prefs, profile, cost, out _, true))
                budget = cost;
            allowPurchases = cost == 0 || budget == cost;
        }

        var presetId = EquipSpawn(entity, profile, session, prototype, loadout, groups, budget, slot, allowPurchases);
        FinishSpawn(entity, job, profile, station, session, prototype, loadout, slot, presetId);
        return entity.Value;
    }

    // Mono
    private EntityUid? EquipSpawn(EntityUid? entity, HumanoidCharacterProfile? profile,
        ICommonSession? session, JobPrototype? prototype, RoleLoadout? loadout,
        KeyValuePair<ProtoId<LoadoutGroupPrototype>, List<Loadout>>[]? groups, int bankBalance, int slot, bool allowPurchases,
        List<(PackedItem Item, Func<EntityUid?> Place)>? pending = null, int reservedCost = 0) // Mono
    {
        if (entity == null)
            return null;

        EntityUid? presetId = null;
        if (loadout != null && groups != null)
        {
            /// Frontier: overwriting EquipRoleLoadout
            //EquipRoleLoadout(entity.Value, loadout, roleProto!);
            // Mono
            var inventory = prototype is { SetPreference: true } && loadout.Role == LoadoutSystem.GetJobPrototype(prototype.ID) &&
                            (loadout.InventoryLayout.Count is > 0 and <= LoadoutInventory.MaxPlacements ||
                             loadout.HasSupplyBoxes(_prototypeManager)) &&
                            InventorySystem.TryGetSlots(entity.Value, out var slots)
                ? new LoadoutInventory(_dependencyCollection, slots) : null;

            // Order loadout selections by the order they appear on the prototype.
            foreach (var group in groups)
            {
                List<ProtoId<LoadoutPrototype>> equippedItems = new(); //Frontier - track purchased items (list: few items)
                foreach (var items in group.Value)
                {
                    if (!_prototypeManager.TryIndex(items.Prototype, out var loadoutProto))
                    {
                        Log.Error($"Unable to find loadout prototype for {items.Prototype}");
                        continue;
                    }

                    // Handle any extra data here.

                    //Frontier - we handle bank stuff so we are wrapping each item spawn inside our own cached check.
                    //If the user's preferences haven't been loaded, only give them free items or fallbacks.
                    //This way, we will spawn every item we can afford in the order that they were originally sorted.
                    if (loadoutProto.Price <= bankBalance)
                    {
                        bankBalance -= int.Max(0, loadoutProto.Price); // Treat negatives as zero.
                        EquipOrPack(entity.Value, loadoutProto, inventory);
                        equippedItems.Add(loadoutProto.ID);

                        // Add support for IPC encryption keys from loadout headsets
                        if (HasComp<EncryptionKeyHolderComponent>(entity.Value))
                        {
                            _internalEncryption.TryInsertEncryptionKey(entity.Value, loadoutProto); // Removed EntityManager
                        }
                    }
                }

                // If a character cannot afford their current job loadout, ensure they have fallback items for mandatory categories.
                if (_prototypeManager.TryIndex(group.Key, out var groupPrototype) &&
                    equippedItems.Count < groupPrototype.MinLimit)
                {
                    foreach (var fallback in groupPrototype.Fallbacks)
                    {
                        // Do not duplicate items in loadout
                        if (equippedItems.Contains(fallback))
                        {
                            continue;
                        }

                        if (!_prototypeManager.TryIndex(fallback, out var loadoutProto))
                        {
                            Log.Error($"Unable to find loadout prototype for fallback {fallback}");
                            continue;
                        }

                        // Validate effects against the current character.
                        if (loadoutProto.Price > 0 || !loadout.IsValid(profile!, session, fallback, _dependencyCollection, out _))
                        {
                            continue;
                        }

                        EquipOrPack(entity.Value, loadoutProto, inventory); // Mono
                        equippedItems.Add(fallback);

                        // Add support for IPC encryption keys from loadout headsets
                        if (HasComp<EncryptionKeyHolderComponent>(entity.Value))
                        {
                            _internalEncryption.TryInsertEncryptionKey(entity.Value, loadoutProto); // Removed EntityManager
                        }

                        // Minimum number of items equipped, no need to load more prototypes.
                        if (equippedItems.Count >= groupPrototype.MinLimit)
                            break;
                    }
                }
            }

            // Frontier: do not re-equip roleLoadout, make sure we equip job startingGear,
            // and deduct loadout costs from a bank account if we have one.
            if (prototype?.StartingGear is not null)
            {
                if (inventory != null && _prototypeManager.TryIndex(prototype.StartingGear, out var jobGear)) // Mono
                    inventory.AddJobGear(jobGear);
                else
                    EquipStartingGear(entity.Value, prototype.StartingGear, raiseEvent: false);

                // Add support for IPC encryption keys from job starting gear headsets
                if (HasComp<EncryptionKeyHolderComponent>(entity.Value) &&
                    _prototypeManager.TryIndex(prototype.StartingGear, out var startingGearProto))
                {
                    _internalEncryption.TryInsertEncryptionKey(entity.Value, startingGearProto);
                }
            }

            EnsureComp<BankAccountComponent>(entity.Value);

            if (inventory != null)
            {
                var currentPrefs = allowPurchases && session != null && slot >= 0 && loadout.InventoryLayout.Any(p => p.Purchased)
                    ? _preferences.GetPreferencesOrNull(session.UserId) : null;
                var charged = currentPrefs?.Characters.GetValueOrDefault(slot) as HumanoidCharacterProfile;
                var offers = charged == null ? null
                    : LoadoutShopPrototype.GetOffers(prototype!, loadout, charged, session, _dependencyCollection);
                AddAvailableHands(entity.Value, inventory); // Mono
                inventory.Arrange(loadout.InventoryLayout, offers);
                var savings = charged == null ? 0L : Math.Clamp(_coins.GetMonoCoinsBalance(session!.UserId) ?? 0L, 0L, int.MaxValue);
                var available = Math.Max(0, Math.Clamp((charged?.BankBalance ?? 0) + savings, 0L, int.MaxValue) - reservedCost); // Mono
                var remaining = available;
                var purchases = EquipInventory(entity.Value, prototype!, inventory, available, ref remaining, out presetId, pending);
                if (pending != null)
                    return presetId;
                var extra = available - remaining;
                // also spend long-term currency on this
                if (extra > 0 && !_bank.TryBankWithdraw(session!, currentPrefs!, charged!, (int) extra, out _, true) && purchases != null)
                {
                    foreach (var purchase in purchases)
                        Del(purchase);
                }
            }
            /// End Frontier: overwriting EquipRoleLoadout
        }
        return presetId;
    }

    // Mono
    private void FinishSpawn(EntityUid? entity, ProtoId<JobPrototype>? job, HumanoidCharacterProfile? profile,
        EntityUid? station, ICommonSession? session, JobPrototype? prototype, RoleLoadout? loadout, int slot, EntityUid? presetId)
    {
        if (entity == null)
            return;

        // Mono start
        var persistentProfile = slot >= 0 && session != null
            ? _preferences.GetPreferencesOrNull(session.UserId)?.Characters.GetValueOrDefault(slot) as HumanoidCharacterProfile
            : profile;
        if (persistentProfile != null)
            _persistence.LoadPersistentData(entity.Value, persistentProfile, session);
        // Mono end

        var gearEquippedEv = new StartingGearEquippedEvent(entity.Value);
        RaiseLocalEvent(entity.Value, ref gearEquippedEv);

        if (profile != null)
        {
            // Frontier: allow pseudonyms
            var name = loadout != null && !string.IsNullOrEmpty(loadout.EntityName) ? loadout.EntityName : profile.Name;
            // Janky hack for borgs
            if (TryComp<NameIdentifierComponent>(entity.Value, out var identifier))
            {
                // Append our name identifier (why have a pseudonym for a role that has a complete name identifier group?)
                name = $"{name} {identifier.FullIdentifier}";
            }
            // End Frontier
            if (prototype != null)
                SetPdaAndIdCardData(entity.Value, name, prototype, station, presetId); // Frontier: profile.Name<name

            _humanoidSystem.LoadProfile(entity.Value, profile);
            _metaSystem.SetEntityName(entity.Value, name); // Frontier: profile.Name<name
            if (profile.FlavorText != "" && _configurationManager.GetCVar(CCVars.FlavorText))
            {
                AddComp<DetailExaminableComponent>(entity.Value).Content = profile.FlavorText;
            }
        }

        DoJobSpecials(job, entity.Value);
        _identity.QueueIdentityUpdate(entity.Value);
    }

    private void DoJobSpecials(ProtoId<JobPrototype>? job, EntityUid entity)
    {
        if (!_prototypeManager.TryIndex(job ?? string.Empty, out JobPrototype? prototype))
            return;

        foreach (var jobSpecial in prototype.Special)
        {
            jobSpecial.AfterEquip(entity);
        }
    }

    /// <summary>
    /// Mono - Sets the ID card and PDA name, job, and access data.
    /// </summary>
    /// <param name="entity">Entity to load out.</param>
    /// <param name="characterName">Character name to use for the ID.</param>
    /// <param name="jobPrototype">Job prototype to use for the PDA and ID.</param>
    /// <param name="station">The station this player is being spawned on.</param>
    public void SetPdaAndIdCardData(EntityUid entity, string characterName, JobPrototype jobPrototype, EntityUid? station,
        EntityUid? presetId = null)
    {
        var idUid = presetId;
        if (idUid == null && !InventorySystem.TryGetSlotEntity(entity, "id", out idUid))
            return;

        var cardId = idUid.Value;
        if (TryComp<PdaComponent>(idUid, out var pdaComponent) && pdaComponent.ContainedId != null)
            cardId = pdaComponent.ContainedId.Value;

        if (!TryComp<IdCardComponent>(cardId, out var card))
            return;

        _cardSystem.TryChangeFullName(cardId, characterName, card);
        _cardSystem.TryChangeJobTitle(cardId, jobPrototype.LocalizedName, card);

        if (_prototypeManager.TryIndex(jobPrototype.Icon, out var jobIcon))
            _cardSystem.TryChangeJobIcon(cardId, jobIcon, card);

        var extendedAccess = false;
        if (station != null)
        {
            var data = Comp<StationJobsComponent>(station.Value);
            extendedAccess = data.ExtendedAccess;
        }

        _accessSystem.SetAccessToJob(cardId, jobPrototype, extendedAccess);

        if (pdaComponent != null)
            _pdaSystem.SetOwner(idUid.Value, pdaComponent, entity, characterName);
    }


    #endregion Player spawning helpers
}

/// <summary>
/// Ordered broadcast event fired on any spawner eligible to attempt to spawn a player.
/// This event's success is measured by if SpawnResult is not null.
/// You should not make this event's success rely on random chance.
/// This event is designed to use ordered handling. You probably want SpawnPointSystem to be the last handler.
/// </summary>
[PublicAPI]
public sealed class PlayerSpawningEvent : EntityEventArgs
{
    /// <summary>
    /// The entity spawned, if any. You should set this if you succeed at spawning the character, and leave it alone if it's not null.
    /// </summary>
    public EntityUid? SpawnResult;
    // Mono
    internal RoundStartLoadout? RoundStart;
    /// <summary>
    /// The job to use, if any.
    /// </summary>
    public readonly ProtoId<JobPrototype>? Job;
    /// <summary>
    /// The profile to use, if any.
    /// </summary>
    public readonly HumanoidCharacterProfile? HumanoidCharacterProfile;
    /// <summary>
    /// The target station, if any.
    /// </summary>
    public readonly EntityUid? Station;
    /// <summary>
    /// Delta-V: Desired SpawnPointType, if any.
    /// </summary>
    public readonly SpawnPointType DesiredSpawnPointType;
    /// <summary>
    /// Frontier: The session associated with the entity, if any.
    /// </summary>
    public readonly ICommonSession? Session;

    public PlayerSpawningEvent(ProtoId<JobPrototype>? job, HumanoidCharacterProfile? humanoidCharacterProfile, EntityUid? station, SpawnPointType spawnPointType = SpawnPointType.Unset, ICommonSession? session = null) // Frontier: added session
    {
        Job = job;
        HumanoidCharacterProfile = humanoidCharacterProfile;
        Station = station;
        DesiredSpawnPointType = spawnPointType;
        Session = session; // Frontier
    }
}
