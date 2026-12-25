using System;
using System.Numerics;
using Content.Server.Physics.Controllers;
using Content.Server.Shuttles.Components;
using Content.Shared.Movement.Systems;
using Content.Shared.Shuttles.Components;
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
        public Action? AfterMovement;

        public override void Initialize()
        {
            SubscribeLocalEvent<MapGridComponent, GetShuttleInputsEvent>(OnInput);
            SubscribeLocalEvent<PhysicsUpdateBeforeSolveEvent>(OnBeforeSolve, after: [typeof(MoverController)]);
        }

        private void OnBeforeSolve(ref PhysicsUpdateBeforeSolveEvent args)
        {
            AfterMovement?.Invoke();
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
    public async Task RelayTargetJoinsOnSecondStep()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        var server = pair.Server;
        var controller = server.System<MoverController>();
        var input = server.System<InputSystem>();
        var steps = 0;
        var processed = false;
        await server.WaitPost(() =>
        {
            var rate = server.CfgMan.GetCVar(CVars.NetTickrate);
            server.CfgMan.SetCVar(CVars.TargetMinimumTickrate, 2 * rate);
            server.CfgMan.SetCVar("movement.tick_inputs", true);
            var driver = server.EntMan.SpawnAttachedTo("MobHuman", map.GridCoords);
            var target = server.EntMan.SpawnAttachedTo("OrganAnimalBrain", map.GridCoords);
            input.AfterMovement = () =>
            {
                if (++steps == 1)
                    controller.SetRelay(driver, target);
                else
                    processed = controller.UsedMobMovement.ContainsKey(target) && !controller.UsedMobMovement.ContainsKey(driver);
            };
        });
        await server.WaitRunTicks(1);
        await server.WaitAssertion(() =>
        {
            input.AfterMovement = null;
            Assert.That(steps, Is.EqualTo(2));
            Assert.That(processed, Is.True);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task PartialPilotInputIsIndependentOfSubsteps()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        var server = pair.Server;
        var grid = map.Grid.Owner;
        var physics = server.System<SharedPhysicsSystem>();
        var controller = server.System<MoverController>();
        var shuttle = server.EntMan.GetComponent<ShuttleComponent>(grid);
        var body = server.EntMan.GetComponent<PhysicsComponent>(grid);
        var rate = server.CfgMan.GetCVar(CVars.NetTickrate);
        var period = (float) server.Timing.TickPeriod.TotalSeconds;
        PilotComponent pilot = null!;
        await server.WaitPost(() =>
        {
            var uid = server.EntMan.SpawnAttachedTo(null, map.GridCoords);
            pilot = server.EntMan.AddComponent<PilotComponent>(uid);
            controller.AddPilot(grid, uid);
            shuttle.DampingModifier = 0;
            physics.SetAngularDamping(grid, body, 0);
            shuttle.BaseGyroscopeMultiplier = 1f;
            shuttle.AngularThrust = 3f / body.InvI;
        });

        foreach (var reuse in new[] { false, true })
        foreach (var steps in new[] { 2, 3 })
        {
            await server.WaitPost(() =>
            {
                server.CfgMan.SetCVar(CVars.TargetMinimumTickrate, rate * steps);
                server.CfgMan.SetCVar("movement.tick_inputs", reuse);
                physics.SetAngularVelocity(grid, 0, body: body);
                pilot.LastInputTick = server.Timing.CurTick;
                pilot.LastInputSubTick = 49151;
                pilot.HeldButtons = ShuttleButtons.RotateLeft;
                pilot.CurTickRotationMovement = 0;
                pilot.CurTickBraking = 0;
            });
            await server.WaitRunTicks(1);
            await server.WaitAssertion(() =>
            {
                Assert.That(body.AngularVelocity, Is.EqualTo(3 * period * 0.25f).Within(0.0001f));
                physics.SetAngularVelocity(grid, 1, body: body);
                pilot.LastInputTick = server.Timing.CurTick;
                pilot.LastInputSubTick = 49151;
                pilot.HeldButtons = ShuttleButtons.Brake;
                pilot.CurTickRotationMovement = 0;
                pilot.CurTickBraking = 0;
            });
            await server.WaitRunTicks(1);
            await server.WaitAssertion(() =>
            {
                var braking = 3 * period * 0.25f * ShuttleComponent.BrakeCoefficient;
                Assert.That(body.AngularVelocity, Is.EqualTo(1 - braking).Within(0.0001f));
                pilot.LastInputTick = server.Timing.CurTick;
                pilot.LastInputSubTick = 32768;
                pilot.HeldButtons = ShuttleButtons.None;
                pilot.CurTickRotationMovement = -0.125f;
                pilot.CurTickBraking = 0;
                Assert.That(controller.GetPilotVelocityInput(pilot).Rotation, Is.EqualTo(-0.125f));
                pilot.HeldButtons = ShuttleButtons.RotateRight | ShuttleButtons.StrafeLeft | ShuttleButtons.Brake;
                var held = controller.GetPilotVelocityInput(pilot);
                Assert.That(held.Rotation, Is.EqualTo(0.375f).Within(0.0001f));
                Assert.That(controller.GetPilotVelocityInput(pilot), Is.EqualTo(held));
            });
        }
        await pair.CleanReturnAsync();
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
