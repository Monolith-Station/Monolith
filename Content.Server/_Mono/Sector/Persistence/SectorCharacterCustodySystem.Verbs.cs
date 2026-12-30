using System.Linq;
using System.Threading.Tasks;
using Content.Server._NF.CryoSleep;
using Content.Server.EUI;
using Content.Shared._Mono.CCVar;
using Content.Shared._Mono.Company;
using Content.Shared.ActionBlocker;
using Content.Shared.Buckle;
using Content.Shared.Buckle.Components;
using Content.Shared.Interaction;
using Content.Shared.Mobs.Systems;
using Content.Shared.Movement.Pulling.Systems;
using Content.Shared.Preferences;
using Robust.Shared.Containers;
using Robust.Shared.Player;

namespace Content.Server._Mono.Sector.Persistence;

public sealed partial class SectorCharacterCustodySystem
{
    [Dependency] private ActionBlockerSystem _blocker = default!;
    [Dependency] private SharedBuckleSystem _buckle = default!;
    [Dependency] private SharedInteractionSystem _interaction = default!;
    [Dependency] private SharedContainerSystem _containers = default!;
    [Dependency] private MobStateSystem _mobs = default!;
    [Dependency] private PullingSystem _pulling = default!;
    [Dependency] private CryoSleepSystem _cryo = default!;
    [Dependency] private EuiManager _eui = default!;

    private bool Eligible(Entity<StoredBerthComponent> berth, EntityUid body, ICommonSession session, ActiveCharacter character,
        bool inPod = false)
    {
        return CheckSleep(berth, body, session, character, inPod) == null;
    }

    private string? CheckSleep(Entity<StoredBerthComponent> berth, EntityUid body, ICommonSession session,
        ActiveCharacter character, bool inPod)
    {
        if (!_config.GetCVar(MonoCVars.SectorCharacterStorage))
            return "strategic-sleep-block-disabled";
        if (!HasCustodyIdentity(session))
            return "strategic-sleep-block-login";
        if (!_ticker.LobbyEnabled)
            return "strategic-sleep-block-lobby";
        if (!Connected(session) || session.AttachedEntity != body || session.UserId != character.Account ||
            !_active.TryGetValue(body, out var current) || current != character ||
            !_prefs.TryGetCachedPreferences(session.UserId, out var prefs) ||
            prefs.Characters.Values.OfType<HumanoidCharacterProfile>().FirstOrDefault(p => p.CharacterKey == character.Key) is not { } profile)
            return "strategic-sleep-block-character";
        if (string.IsNullOrEmpty(character.Company) || character.Company == "None" || profile.Company != character.ProfileCompany ||
            SleepCompany(profile.Company, character.Job) != character.Company ||
            TryComp<CompanyComponent>(body, out var company) && company.CompanyName.Id != character.Company)
            return "strategic-sleep-block-company";
        if (profile.Items.Any(i => !i.Sticky))
            return "strategic-sleep-block-items";
        if (_poiPersistence.BerthSleepBlock(berth.Owner, character.Company, out _) is { } siteBlock)
            return siteBlock;
        if (_pulling.IsPulling(body) || _pulling.IsPulled(body))
            return "strategic-sleep-block-pull";
        if (!_mobs.IsAlive(body) || !_blocker.CanInteract(body, berth.Owner))
            return "strategic-sleep-block-berth";

        return IsInSleepPosition(berth, body, inPod) ? null : "strategic-sleep-block-berth";
    }

    private bool IsInSleepPosition(Entity<StoredBerthComponent> berth, EntityUid body, bool inPod)
    {
        var seat = CompOrNull<BuckleComponent>(body)?.BuckledTo;
        if (inPod)
            return berth.Comp.Kind == "pod" && seat == null &&
                TryComp<CryoSleepComponent>(berth.Owner, out var occupied) && occupied.BodyContainer.ContainedEntity == body;

        if (_containers.IsEntityInContainer(body))
            return false;
        if (berth.Comp.Kind == "bed")
            return seat == berth.Owner && Transform(body).ParentUid == berth.Owner;

        return berth.Comp.Kind == "pod" && seat == null && _interaction.InRangeUnobstructed(body, berth.Owner) &&
            TryComp<CryoSleepComponent>(berth.Owner, out var pod) && pod.BodyContainer.ContainedEntity == null;
    }

    private void OnBedStrapped(Entity<StoredBerthComponent> berth, ref StrappedEvent args)
    {
        var body = args.Buckle.Owner;
        if (berth.Comp.Kind == "bed" && TryComp<ActorComponent>(body, out var actor) &&
            Connected(actor.PlayerSession) && StorageEnabled && !IsBodyReserved(body))
            _eui.OpenEui(new CryoSleepEui(body, berth.Owner, _cryo, this, bed: true), actor.PlayerSession);
    }

    internal bool StorageEnabled => _config.GetCVar(MonoCVars.SectorCharacterStorage);

    internal bool ShowSleepStatus(EntityUid berth) => StorageEnabled || _poiPersistence.IsAtStorageOutpost(berth);

    internal Task<string?> GetPopupSleepBlock(EntityUid berth, EntityUid body, ICommonSession session, bool bed)
    {
        var block = CheckPopup(berth, body, session, bed);
        return block == null ? _poiPersistence.CheckBerthOccupancy(berth) : Task.FromResult<string?>(block);
    }

    private string? CheckPopup(EntityUid berth, EntityUid body, ICommonSession session, bool bed)
    {
        if (!_config.GetCVar(MonoCVars.SectorCharacterStorage))
            return "strategic-sleep-block-disabled";
        if (!TryComp<StoredBerthComponent>(berth, out var comp) || comp.Kind != (bed ? "bed" : "pod"))
            return "strategic-sleep-block-outpost";
        if (!HasCustodyIdentity(session))
            return "strategic-sleep-block-login";
        if (!_active.TryGetValue(body, out var character) ||
            !_mind.TryGetMind(body, out _, out var mind) || mind.UserId != session.UserId ||
            mind.OwnedEntity != body || mind.VisitingEntity != null)
            return "strategic-sleep-block-character";
        if (Locked(character.Account, character.Key))
            return "strategic-sleep-block-stored";

        return CheckSleep((berth, comp), body, session, character, inPod: !bed);
    }

    internal void StoreFromPopup(EntityUid berth, EntityUid body, ICommonSession session, bool bed)
    {
        if (CheckPopup(berth, body, session, bed) is { } block)
        {
            if (!bed && session.AttachedEntity == body && _cryo.ContainsBody(berth, body))
                _cryo.EjectBody(berth, body: body);
            Notify(session, block);
            return;
        }

        if (!bed && !_cryo.EjectBody(berth, body: body) ||
            !TryComp<StoredBerthComponent>(berth, out var comp) || !_active.TryGetValue(body, out var character))
        {
            Notify(session, "strategic-sleep-failed");
            return;
        }

        _ = Store((berth, comp), body, session, character);
    }
}
