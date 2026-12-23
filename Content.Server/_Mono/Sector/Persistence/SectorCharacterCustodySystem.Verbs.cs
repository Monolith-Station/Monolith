using System.Linq;
using Content.Server._NF.CryoSleep;
using Content.Shared.ActionBlocker;
using Content.Shared.Buckle;
using Content.Shared.Buckle.Components;
using Content.Shared.Interaction;
using Content.Shared.Mobs.Systems;
using Content.Shared.Preferences;
using Content.Shared.Verbs;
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

    private bool Eligible(Entity<StoredBerthComponent> berth, EntityUid body, ICommonSession session, ActiveCharacter character)
    {
        if (!Connected(session) || session.AttachedEntity != body || session.UserId != character.Account ||
            !_active.TryGetValue(body, out var current) || current != character ||
            !_prefs.TryGetCachedPreferences(session.UserId, out var prefs) ||
            !prefs.Characters.Values.OfType<HumanoidCharacterProfile>().Any(p => p.CharacterKey == character.Key &&
                p.Company == character.Company && !p.Items.Any(i => !i.Sticky)) ||
            !_mobs.IsAlive(body) || !_blocker.CanInteract(body, berth.Owner) || _containers.IsEntityInContainer(body) ||
            !_poiPersistence.CanUseBerth(berth.Owner, character.Company, out _) ||
            !_interaction.InRangeUnobstructed(body, berth.Owner) || !_ticker.LobbyEnabled)
            return false;

        var seat = CompOrNull<BuckleComponent>(body)?.BuckledTo;
        return berth.Comp.Kind == "bed" ? seat == berth.Owner : berth.Comp.Kind == "pod" && seat == null &&
            TryComp<CryoSleepComponent>(berth.Owner, out var pod) && pod.BodyContainer.ContainedEntity == null;
    }

    private void OnGetBerthVerbs(Entity<StoredBerthComponent> berth, ref GetVerbsEvent<AlternativeVerb> args)
    {
        var body = args.User;
        if (!args.CanAccess || !args.CanInteract || !_active.TryGetValue(body, out var character) ||
            Locked(character.Account, character.Key) || !TryComp<ActorComponent>(body, out var actor) ||
            !Eligible(berth, body, actor.PlayerSession, character))
            return;

        var session = actor.PlayerSession;
        args.Verbs.Add(new AlternativeVerb
        {
            Text = Loc.GetString("strategic-sleep"),
            Message = Loc.GetString(berth.Comp.Kind == "bed" ? "strategic-sleep-bed" : "strategic-sleep-pod"),
            ConfirmationPopup = true,
            Act = () => _ = Store(berth, body, session, character),
        });
    }
}
