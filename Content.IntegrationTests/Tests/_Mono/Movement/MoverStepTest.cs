using System;
using System.Numerics;
using Content.Server.Physics.Controllers;
using Content.Server.Shuttles.Components;
using Robust.Shared;
using Robust.Shared.GameObjects;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Systems;

namespace Content.IntegrationTests.Tests._Mono.Movement;

public sealed class MoverStepTest
{
    public sealed class InputSystem : EntitySystem
    {
        public EntityUid Grid;
        public ShuttleInput Input;
        public int Calls;
        public float Duration;
        public bool Reactive;

        public override void Initialize()
        {
            SubscribeLocalEvent<MapGridComponent, GetShuttleInputsEvent>(OnInput);
        }

        private void OnInput(EntityUid uid, MapGridComponent component, ref GetShuttleInputsEvent ev)
        {
            if (uid != Grid)
                return;

            Calls++;
            Duration += ev.FrameTime;
            ev.GotInput = true;
            ev.TickInputSource = Reactive ? null : component;
            ev.Input = Reactive && Calls > 1 ? new ShuttleInput(Vector2.Zero, 0, 1) : Input;
        }
    }

    [Test]
    public async Task ShuttleInputAndBraking()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        var server = pair.Server;
        var grid = map.Grid.Owner;
        var physics = server.System<SharedPhysicsSystem>();
        var input = server.System<InputSystem>();
        var shuttle = server.EntMan.GetComponent<ShuttleComponent>(grid);
        var body = server.EntMan.GetComponent<PhysicsComponent>(grid);
        var rate = server.CfgMan.GetCVar(CVars.NetTickrate);
        var period = (float) server.Timing.TickPeriod.TotalSeconds;

        await server.WaitAssertion(() =>
        {
            shuttle.DampingModifier = 0f;
            physics.SetLinearDamping(grid, body, 0);
            physics.SetAngularDamping(grid, body, 0);
            Assert.That(body.InvI, Is.Positive);
            shuttle.BaseGyroscopeMultiplier = 1f;
            shuttle.BaseThrusterMultiplier = 1f;
            shuttle.BaseMaxLinearVelocity = 1000f;
            Array.Fill(shuttle.LinearThrust, body.Mass * 6f);
            shuttle.AngularThrust = 3f / body.InvI;
            input.Grid = grid;
            server.System<MoverController>().AddPilot(grid, grid);
        });

        foreach (var (steps, reuse) in new[] { (2, false), (2, true), (3, true), (1, true) })
        {
            await server.WaitPost(() =>
            {
                server.CfgMan.SetCVar(CVars.TargetMinimumTickrate, rate * steps);
                server.CfgMan.SetCVar("movement.tick_inputs", reuse);
                input.Calls = 0;
                input.Duration = 0f;
                input.Input = new ShuttleInput(Vector2.UnitX, -1, 0);
            });
            await server.WaitRunTicks(1);
            await server.WaitAssertion(() =>
            {
                Assert.That(input.Calls, Is.EqualTo(reuse ? 1 : steps));
                Assert.That(input.Duration, Is.EqualTo(reuse ? period / steps : period).Within(0.00001f));
                Assert.That(body.LinearVelocity.Length(), Is.EqualTo(6 * period).Within(0.0001f));
                Assert.That(body.AngularVelocity, Is.EqualTo(3 * period).Within(0.0001f));
                input.Input = new ShuttleInput(Vector2.Zero, 0, 1);
            });
            await server.WaitRunTicks(1);
            await server.WaitAssertion(() =>
            {
                Assert.That(body.LinearVelocity.Length(), Is.LessThan(0.0001f));
                Assert.That(body.AngularVelocity, Is.EqualTo(0f).Within(0.0001f));
            });
        }

        await server.WaitPost(() =>
        {
            server.CfgMan.SetCVar(CVars.TargetMinimumTickrate, rate * 2);
            input.Calls = 0;
            input.Reactive = true;
            input.Input = new ShuttleInput(Vector2.UnitX, 0, 0);
        });
        await server.WaitRunTicks(1);
        await server.WaitAssertion(() =>
        {
            Assert.That(input.Calls, Is.EqualTo(2));
            Assert.That(body.LinearVelocity.Length(), Is.LessThan(0.0001f));
            input.Grid = default;
            input.Reactive = false;
        });
        await pair.CleanReturnAsync();
    }
}
