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

        if (GetEvaporatingVolume(solution) > FixedPoint2.Zero) // Mono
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

            // Mono Start
            var amount = evaporation.EvaporationAmount * EvaporationCooldown.TotalSeconds;
            if (puddleSolution.Contents.Count == 1)
            {
                var speed = _prototypeManager.Index<ReagentPrototype>(puddleSolution.Contents[0].Reagent.Prototype).EvaporationSpeed;
                if (speed > FixedPoint2.Zero)
                    puddleSolution.RemoveSolution(amount * speed);
                else if (puddle == null)
                {
                    RemCompDeferred<EvaporationComponent>(uid);
                    continue;
                }
            }
            else
            {
                var speeds = GetEvaporationSpeeds(puddleSolution);
                if (puddle == null && speeds.Count == 0)
                {
                    RemCompDeferred<EvaporationComponent>(uid);
                    continue;
                }

                foreach (var (reagent, speed) in speeds)
                    puddleSolution.SplitSolutionWithOnly(amount * speed, reagent);
            }
            // Mono End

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
