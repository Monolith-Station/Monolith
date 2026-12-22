using Content.Shared._Goob.Footprints; // Mono
using Content.Shared.Chemistry.Components;
using Content.Shared.Chemistry.Reagent;
using Content.Shared.FixedPoint;
using Content.Shared.Fluids.Components;

namespace Content.Server.Fluids.EntitySystems;

public sealed partial class PuddleSystem
{
    private static readonly TimeSpan EvaporationCooldown = TimeSpan.FromSeconds(1);

    private void OnEvaporationMapInit(Entity<EvaporationComponent> entity, ref MapInitEvent args)
    {
        entity.Comp.NextTick = _timing.CurTime + EvaporationCooldown;
    }

    internal void UpdateEvaporation(EntityUid uid, Solution solution) // Mono
    {
        if (HasComp<EvaporationComponent>(uid))
        {
            return;
        }

        if (solution.GetTotalPrototypeQuantity(GetEvaporatingReagents(solution)) > FixedPoint2.Zero)
        {
            var evaporation = AddComp<EvaporationComponent>(uid);
            evaporation.NextTick = _timing.CurTime + EvaporationCooldown;
            return;
        }

        RemComp<EvaporationComponent>(uid);
    }

    // Mono
    private void TickEvaporation()
    {
        var query = EntityQueryEnumerator<EvaporationComponent>();
        var xformQuery = GetEntityQuery<TransformComponent>();
        var curTime = _timing.CurTime;
        while (query.MoveNext(out var uid, out var evaporation))
        {
            if (evaporation.NextTick > curTime)
                continue;

            evaporation.NextTick += EvaporationCooldown;

            Entity<SolutionComponent>? source;
            Solution? puddleSolution;
            if (_puddleQuery.TryComp(uid, out var puddle))
            {
                if (!_solutionContainerSystem.ResolveSolution(uid, puddle.SolutionName, ref puddle.Solution, out puddleSolution))
                    continue;
                source = puddle.Solution;
            }
            else if (!HasComp<FootprintComponent>(uid) ||
                     !_solutionContainerSystem.TryGetSolution(uid, FootprintComponent.SolutionName, out source, out puddleSolution))
                continue;

            var speeds = GetEvaporationSpeeds(puddleSolution);
            if (puddle == null && speeds.Count == 0)
            {
                RemCompDeferred<EvaporationComponent>(uid);
                continue;
            }

            foreach ((string evaporatingReagent, FixedPoint2 evaporatingSpeed) in speeds)
            {
                var reagentTick = evaporation.EvaporationAmount * EvaporationCooldown.TotalSeconds * evaporatingSpeed;
                puddleSolution.SplitSolutionWithOnly(reagentTick, evaporatingReagent);
            }

            // Despawn if we're done
            if (puddleSolution.Volume == FixedPoint2.Zero)
            {
                // Spawn a *sparkle*
                Spawn("PuddleSparkle", xformQuery.GetComponent(uid).Coordinates);
                QueueDel(uid);
            }

            _solutionContainerSystem.UpdateChemicals(source.Value);
        }
    }
}
