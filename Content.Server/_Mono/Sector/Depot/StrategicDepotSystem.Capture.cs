using Content.Shared._Mono.Company;
using Content.Shared._Mono.Sector.Components;
using Content.Shared._Mono.Sector.Datums;
using Content.Shared._Mono.Sector.Drydock;
using Content.Shared._Mono.Sector.Prototypes;
using Content.Shared._Mono.Sector.UI;
using Content.Shared.ActionBlocker;
using Content.Shared.Interaction;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;

namespace Content.Server._Mono.Sector.Depot;

public sealed partial class StrategicDepotSystem
{
    [Dependency] private ActionBlockerSystem _blocker = default!;
    [Dependency] private SharedInteractionSystem _interaction = default!;
    [Dependency] private IRobustRandom _random = default!;
    [Dependency] private SectorSystem _sector = default!;

    public bool CanOperateControl(EntityUid terminal, EntityUid actor, EntityUid grid)
    {
        var xform = Transform(terminal);
        return HasComp<ActorComponent>(actor) && HasComp<StrategicControlTerminalComponent>(terminal) &&
               xform.GridUid == grid && EquipmentInService(terminal, xform) && _ui.IsUiOpen(terminal, StrategicControlUiKey.Key, actor) &&
               _maintenance.HasPower(terminal) && _blocker.CanInteract(actor, terminal) &&
               _interaction.InRangeUnobstructed(actor, terminal);
    }

    public bool TryStartClaim(Entity<StrategicControlTerminalComponent> terminal, EntityUid actor,
        EntityUid grid, StrategicOutpostComponent outpost, ProtoId<CompanyPrototype> company)
    {
        if (outpost.ClaimStart != null || outpost.Owner == company || !CanOperateControl(terminal, actor, grid))
            return false;

        AccrueControl(outpost);
        outpost.Capture = new StrategicCapture
        {
            Operator = actor,
            Terminal = terminal.Owner,
            Duration = terminal.Comp.CaptureDuration(outpost),
        };
        outpost.ClaimingCompany = company;
        outpost.ClaimStart = _timing.CurTime;
        outpost.ClaimProgress = 0f;
        outpost.Control = SectorControl.Contested;
        Dirty(grid, outpost);
        return true;
    }

    public void CancelClaim(EntityUid grid, StrategicOutpostComponent outpost)
    {
        ResetClaim(outpost, outpost.Owner);
        Dirty(grid, outpost);
    }

    public void StartRelinquish(EntityUid grid, StrategicOutpostComponent outpost)
    {
        AccrueControl(outpost);
        outpost.Relinquishing = true;
        outpost.ClaimStart = _timing.CurTime;
        outpost.ClaimProgress = 1f;
        Dirty(grid, outpost);
    }

    public bool TrySolveInterlock(EntityUid grid, StrategicOutpostComponent outpost, EntityUid terminal, StrategicControlInterlockMessage message)
    {
        if (outpost.Capture is not { Challenge: { } challenge } capture || capture.Terminal != terminal ||
            capture.Operator != message.Actor || challenge.Id != message.ChallengeId || _timing.CurTime >= capture.Deadline ||
            !challenge.TryPlay(message.Moves, out var result) || !result.Solved || !CanOperateControl(terminal, message.Actor, grid) ||
            !TryGetActorCompany(message.Actor, out var company) || company != outpost.ClaimingCompany)
            return false;

        capture.Cleared++;
        capture.Challenge = null;
        outpost.ClaimStart = _timing.CurTime - capture.Duration * outpost.ClaimProgress;
        Dirty(grid, outpost);
        return true;
    }

    internal void CompleteControlChange(EntityUid grid, StrategicOutpostComponent outpost,
        ProtoId<CompanyPrototype>? owner, bool transfer = false)
    {
        var previous = outpost.Owner;
        ResetClaim(outpost, owner);
        _sector.RecordControlChange(grid, previous, outpost.Owner, transfer);
        if (!transfer && previous is { } displaced && outpost.Owner != null && previous != outpost.Owner)
            EntityManager.System<Persistence.SectorPoiPersistenceSystem>().Captured(grid, displaced.Id);
    }

    private void TickClaim(EntityUid grid, StrategicOutpostComponent outpost)
    {
        if (outpost.ClaimStart is not { } start)
            return;

        var elapsed = _timing.CurTime - start;
        if (outpost.Relinquishing)
        {
            outpost.ClaimProgress = 1f - Math.Clamp((float)elapsed.TotalSeconds / Math.Max(0.01f, outpost.ClaimDuration), 0f, 1f);
            if (outpost.ClaimProgress <= 0f)
                CompleteControlChange(grid, outpost, null);
            Dirty(grid, outpost);
            return;
        }

        if (outpost.Capture is not { } capture || !CanOperateControl(capture.Terminal, capture.Operator, grid) ||
            !TryGetActorCompany(capture.Operator, out var company) || company != outpost.ClaimingCompany || company == outpost.Owner)
        {
            CancelClaim(grid, outpost);
            return;
        }

        if (capture.Challenge != null)
        {
            if (_timing.CurTime >= capture.Deadline)
            {
                _popup.PopupEntity(Loc.GetString("strategic-control-timeout"), capture.Terminal, capture.Operator);
                CancelClaim(grid, outpost);
            }
            return;
        }

        var layers = outpost.Owner == null ? 0 : outpost.Defenses.Count;
        var limit = (capture.Cleared + 1f) / (layers + 1f);
        outpost.ClaimProgress = Math.Clamp((float)(elapsed / capture.Duration), 0f, limit);
        if (outpost.ClaimProgress >= limit && capture.Cleared < layers)
        {
            var config = _protos.Index<StrategicSecurityPrototype>(StrategicSecurityPrototype.Outpost);
            var kind = outpost.Defenses[capture.Cleared];
            if (!config.Defenses.TryGetValue(kind, out var defense))
            {
                capture.Cleared++;
                return;
            }
            capture.Challenge = GenerateChallenge(kind, config);
            capture.ChallengeSent = false;
            capture.Deadline = _timing.CurTime + TimeSpan.FromSeconds(defense.Seconds);
        }
        else if (outpost.ClaimProgress >= 1f)
        {
            if (outpost.Owner != null && TryComp(grid, out DrydockComponent? drydock))
            {
                var removed = drydock.StoredHulls.RemoveAll(h => !h.Personal && h.Security == DrydockSecurity.SelfDestruct);
                if (removed > 0)
                {
                    Log.Info($"Drydock self-destructs: {removed} at {ToPrettyString(grid)} on capture by {company} from {outpost.Owner}.");
                    _popup.PopupEntity(Loc.GetString("strategic-control-scuttled", ("count", removed)), capture.Terminal, capture.Operator);
                }
            }
            outpost.Defenses.Clear();
            CompleteControlChange(grid, outpost, company);
        }
        Dirty(grid, outpost);
    }
}
