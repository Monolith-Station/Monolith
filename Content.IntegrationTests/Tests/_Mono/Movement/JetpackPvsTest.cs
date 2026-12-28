using System.Linq;
using System.Numerics;
using Content.Client.Effects;
using Content.Shared.Inventory;
using Content.Shared.Movement.Components;
using Content.Shared.Movement.Systems;
using Robust.Shared;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Systems;

namespace Content.IntegrationTests.Tests._Mono.Movement;

public sealed class JetpackPvsTest
{
    [TestCase(false)]
    [TestCase(true)]
    public async Task ActiveJetpackEmitsOnPvsReentry(bool knownWearer)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true });
        var (server, client) = pair;
        var map = await pair.CreateTestMap();
        var session = server.PlayerMan.GetSessionById(client.User!.Value);
        var far = new EntityCoordinates(map.MapUid, 150, 0);
        var near = new EntityCoordinates(map.MapUid, 10, 0);
        var em = server.EntMan;
        var cm = client.EntMan;
        var transforms = server.System<SharedTransformSystem>();
        var jetpacks = server.System<SharedJetpackSystem>();
        var observer = EntityUid.Invalid;
        var pilot = EntityUid.Invalid;
        var pack = EntityUid.Invalid;

        void SetEnabled(bool enabled) => jetpacks.SetEnabled(pack, em.GetComponent<JetpackComponent>(pack), enabled);
        bool HasExhaust() => cm.EntityQuery<EffectVisualsComponent, MetaDataComponent, TransformComponent>()
            .Any(e => e.Item2.EntityPrototype?.ID == "JetpackEffect" && e.Item3.MapUid == map.CMapUid);

        await server.WaitPost(() =>
        {
            server.CfgMan.SetCVar(CVars.NetPVS, true);
            observer = em.SpawnAttachedTo(null, far);
            server.PlayerMan.SetAttachedEntity(session, observer);
        });
        await pair.RunTicksSync(10);
        await server.WaitAssertion(() =>
        {
            pilot = em.SpawnAttachedTo("MobHuman", near);
            pack = em.SpawnAttachedTo("JetpackBlueFilled", near);
            Assert.That(server.System<InventorySystem>().TryEquip(pilot, pack, "back"));
        });
        if (knownWearer)
        {
            await server.WaitPost(() => transforms.SetCoordinates(observer, near));
            await pair.RunSeconds(0.9f);
            Assert.That(cm.HasComponent<ActiveJetpackComponent>(pair.ToClientUid(pack)), Is.False);
            await server.WaitPost(() => transforms.SetCoordinates(observer, far));
            await pair.RunSeconds(0.9f);
            var flags = cm.GetComponent<MetaDataComponent>(pair.ToClientUid(pilot)).Flags;
            Assert.That(flags & MetaDataFlags.Detached, Is.EqualTo(MetaDataFlags.Detached));
        }
        await server.WaitAssertion(() =>
        {
            SetEnabled(true);
            Assert.That(em.HasComponent<ActiveJetpackComponent>(pack));
            server.System<SharedPhysicsSystem>().SetLinearVelocity(pilot, new Vector2(4, 0));
        });
        await pair.RunTicksSync(10);
        Assert.That(cm.TryGetEntity(em.GetNetEntity(pack), out _), Is.EqualTo(knownWearer));
        Assert.That(HasExhaust(), Is.False);

        await server.WaitPost(() => transforms.SetCoordinates(observer, near));
        await pair.RunSeconds(0.9f);
        var cPilot = pair.ToClientUid(pilot);
        var cPack = pair.ToClientUid(pack);
        Assert.That(HasExhaust(), Is.True);

        await server.WaitPost(() => transforms.SetCoordinates(observer, far));
        await pair.RunSeconds(2.5f);
        Assert.That(cm.GetComponent<MetaDataComponent>(cPilot).Flags & MetaDataFlags.Detached, Is.EqualTo(MetaDataFlags.Detached));
        Assert.That(HasExhaust(), Is.False);

        await server.WaitPost(() => transforms.SetCoordinates(observer, near));
        await pair.RunSeconds(0.9f);
        Assert.That(em.HasComponent<ActiveJetpackComponent>(pack));
        Assert.That(cm.GetComponent<PhysicsComponent>(cPilot).LinearVelocity.LengthSquared(), Is.GreaterThan(1f));
        Assert.That(HasExhaust(), Is.True);
        Assert.That(cm.HasComponent<ActiveJetpackComponent>(cPack));
        Assert.That(cm.GetComponent<JetpackComponent>(cPack).JetpackUser, Is.EqualTo(cPilot));
        Assert.That(cm.GetComponent<JetpackUserComponent>(cPilot).Jetpack, Is.EqualTo(cPack));

        await server.WaitPost(() => SetEnabled(false));
        await pair.RunSeconds(2.5f);
        Assert.That(cm.HasComponent<ActiveJetpackComponent>(cPack), Is.False);
        Assert.That(HasExhaust(), Is.False);

        await server.WaitPost(() =>
        {
            server.PlayerMan.SetAttachedEntity(session, null);
            server.CfgMan.SetCVar(CVars.NetPVS, false);
        });
        await pair.CleanReturnAsync();
    }
}
