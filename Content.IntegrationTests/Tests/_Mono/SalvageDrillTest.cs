using Content.Server._Mono.Drill;
using Content.Server._Mono.Drill.Types;
using Content.Server.Construction.Components;
using Content.Shared.Construction.Components;
using Content.Shared.Lathe.Prototypes;
using Content.Shared.Research.Prototypes;
using Content.Shared.Whitelist;
using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._Mono;

public sealed class SalvageDrillTest
{
    private static EntProtoId SalvageDrill = "MachineShipDrillSalvage";
    private static EntProtoId<MachineBoardComponent> SalvageDrillBoard = "SalvageShipDrillMachineCircuitboard";
    private static ProtoId<LatheRecipePrototype> SalvageDrillRecipe = "SalvageShipDrillMachineCircuitboard";
    private static ProtoId<TechnologyPrototype> MassExcavation = "MassExcavation";
    private static ProtoId<LatheRecipePackPrototype> CargoBoards = "CargoBoards";

    [Test]
    public async Task SalvageDrillHasResearchableConstructionBoard()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;

        await server.WaitAssertion(() =>
        {
            var factory = server.ResolveDependency<IComponentFactory>();
            var prototypes = server.ProtoMan;
            var drill = prototypes.Index(SalvageDrill);
            var board = prototypes.Index(SalvageDrillBoard);
            var recipe = prototypes.Index(SalvageDrillRecipe);

            Assert.That(drill.TryComp<MachineComponent>(out var machine, factory), Is.True);
            Assert.That(machine!.Board, Is.EqualTo(SalvageDrillBoard));
            Assert.That(board.TryComp<MachineBoardComponent>(out var machineBoard, factory), Is.True);
            Assert.That(machineBoard!.Prototype, Is.EqualTo(SalvageDrill));
            Assert.That(recipe.Result, Is.EqualTo((EntProtoId) SalvageDrillBoard));
            Assert.That(prototypes.Index(MassExcavation).RecipeUnlocks, Does.Contain(SalvageDrillRecipe));
            Assert.That(prototypes.Index(CargoBoards).Recipes, Does.Contain(SalvageDrillRecipe));
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task SalvageDrillOnlyAllowsMarkedGrids()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();

        await server.WaitAssertion(() =>
        {
            var factory = server.ResolveDependency<IComponentFactory>();
            var whitelistSystem = server.System<EntityWhitelistSystem>();
            var prototype = server.ProtoMan.Index(SalvageDrill);
            Assert.That(prototype.TryComp<ShipDrillComponent>(out var drill, factory), Is.True);
            Assert.That(drill!.DrillType, Is.TypeOf<DeconstructionDrillType>());
            Assert.That(drill.GridWhitelist, Is.Not.Null);

            foreach (var id in new[]
                     {
                         "AsteroidDebrisSmall", "ScrapDebrisSmall", "NFAsteroidDebrisSmall",
                         "NFAsteroidScrapDebrisSmall", "NFWreckDebrisSmall", "NFWreckDebrisBrassSmall",
                     })
            {
                var target = server.ProtoMan.Index<EntityPrototype>(id);
                Assert.That(whitelistSystem.CheckPrototype(target, null, drill.GridWhitelist), Is.True, id);
            }

            Assert.That(whitelistSystem.IsWhitelistFail(drill.GridWhitelist, map.Grid.Owner), Is.True);
        });

        await pair.CleanReturnAsync();
    }
}
