using System.Numerics;
using Content.Server.Power.EntitySystems;
using Content.Server.Shuttles.Components;
using Content.Shared.Chat;
using Content.Shared.Popups;
using Content.Shared.Salvage.Expeditions;
using Content.Shared.Shuttles.Components;
using Content.Shared.Shuttles.Systems;
using Content.Shared.Station.Components;
using Robust.Shared.Map.Components;
using Robust.Shared.Player;

namespace Content.Server.Salvage;

public sealed partial class SalvageSystem
{
    private void OnDistrictDistress(EntityUid uid, SalvageExpeditionConsoleComponent console, DistrictDistressMessage args)
    {
        var actor = args.Actor;
        var xform = Transform(uid);
        if (args.UiKey is not SalvageConsoleUiKey.Expedition || xform.MapUid is not { } map || map != _district ||
            xform.GridUid is not { } ship || !TryComp<MapGridComponent>(ship, out var grid) ||
            !TryComp<SharedDistrictComponent>(map, out var district) || !district.Arrivals.Contains(ship) ||
            DistrictOffer(uid, out var home) is not { Returning: true } trip || args.Trip != trip ||
            !DistressRadioReady(uid, ship) || !_mobState.IsAlive(actor) || Transform(actor).GridUid != ship ||
            !_districtInteraction.InRangeAndAccessible(actor, uid))
            return;

        var now = _timing.CurTime;
        if (now < district.NextDistress.GetValueOrDefault(ship))
        {
            _popupSystem.PopupEntity(Loc.GetString("expedition-district-distress-cooldown"), uid, actor, PopupType.MediumCaution);
            return;
        }

        var ships = new HashSet<EntityUid>();
        var consoles = EntityQueryEnumerator<SalvageExpeditionConsoleComponent, TransformComponent>();
        while (consoles.MoveNext(out var other, out _, out var transform))
        {
            if (transform.GridUid is not { } receiver || receiver == ship || ships.Contains(receiver) ||
                transform.MapUid != map && (transform.MapUid != home || now >= district.BoardingEnds) ||
                !DistressRadioReady(other, receiver) || !TryComp<ShuttleComponent>(receiver, out var shuttle))
                continue;

            if (transform.MapUid == home && (!shuttle.Enabled || DistrictOffer(other, out _) is not { Returning: false } ||
                _station.GetOwningStation(other) is not { } station || !TryComp<StationDataComponent>(station, out var owner) ||
                _station.GetLargestGrid((station, owner)) != receiver))
                continue;

            ships.Add(receiver);
        }

        var recipients = Filter.Empty();
        var crew = EntityQueryEnumerator<ActorComponent, TransformComponent>();
        while (crew.MoveNext(out var member, out var user, out var transform))
        {
            if (transform.GridUid is { } receiver && ships.Contains(receiver) && _mobState.IsAlive(member))
                recipients.AddPlayer(user.PlayerSession);
        }

        if (recipients.Count == 0)
        {
            _popupSystem.PopupEntity(Loc.GetString("expedition-district-distress-no-recipients"), uid, actor, PopupType.MediumCaution);
            return;
        }

        var offset = Vector2.Transform(grid.LocalAABB.Center, _transform.GetWorldMatrix(ship)) - district.Center;
        var centerRadius = district.Radius * 0.25f;
        var bearing = offset.LengthSquared() <= centerRadius * centerRadius
            ? "center"
            : MathF.Abs(offset.X) >= MathF.Abs(offset.Y)
                ? (offset.X >= 0f ? "east" : "west")
                : (offset.Y >= 0f ? "north" : "south");
        var text = Loc.GetString("expedition-district-distress-alert", ("bearing", bearing));
        _chat.ChatMessageToManyFiltered(recipients, ChatChannel.Radio, text, text, EntityUid.Invalid, false, false, null);
        district.NextDistress[ship] = now + district.Settings.DistressCooldown;
        Log.Info($"{ToPrettyString(actor)} sent a district distress call from {ToPrettyString(ship)}.");
        _popupSystem.PopupEntity(Loc.GetString("expedition-district-distress-sent"), uid, actor);
    }

    private bool DistressRadioReady(EntityUid console, EntityUid ship)
    {
        return this.IsPowered(console, EntityManager) && !TerminatingOrDeleted(ship) &&
            !EntityManager.IsQueuedForDeletion(ship) && !_districtFlights.ContainsKey(ship) &&
            (!TryComp<FTLComponent>(ship, out var ftl) || ftl.State == FTLState.Cooldown);
    }
}
