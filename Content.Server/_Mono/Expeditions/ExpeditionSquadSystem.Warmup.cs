using System.Reflection;
using System.Runtime.CompilerServices;
using Content.Server.Chat.Systems;
using Content.Server.NPC.HTN;
using Content.Server.NPC.Pathfinding;
using Content.Server.NPC.Systems;
using Content.Server.Weapons.Ranged.Systems;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Inventory;
using Content.Shared.Weapons.Ranged.Systems;

namespace Content.Server._Mono.Expeditions;

public sealed partial class ExpeditionSquadSystem
{
    private static void PrepareCombat()
    {
        if (!RuntimeFeature.IsDynamicCodeCompiled)
            return;

        Type[] systems =
        [
            typeof(HTNSystem), typeof(HTNPlanJob), typeof(NPCUtilitySystem), typeof(NPCSteeringSystem),
            typeof(PathfindingSystem), typeof(NPCCombatSystem), typeof(ExpeditionSquadSystem),
            typeof(ExpeditionPatrolOperator), typeof(ExpeditionWeaponOperator), typeof(ExpeditionReportOperator),
            typeof(ExpeditionGrenadeOperator), typeof(ExpeditionEscapeOperator), typeof(ExpeditionTreatOperator),
            typeof(ExpeditionRecoverOperator), typeof(ExpeditionRescueOperator), typeof(ChatSystem),
            typeof(SharedHandsSystem), typeof(InventorySystem), typeof(GunSystem), typeof(SharedGunSystem),
        ];

        const BindingFlags flags = BindingFlags.DeclaredOnly | BindingFlags.Public | BindingFlags.NonPublic |
                                   BindingFlags.Instance | BindingFlags.Static;
        foreach (var type in systems)
        {
            foreach (var method in type.GetMethods(flags))
            {
                if (method.IsAbstract || method.IsSpecialName || method.ContainsGenericParameters)
                    continue;

                RuntimeHelpers.PrepareMethod(method.MethodHandle);
                if (method.GetCustomAttribute<AsyncStateMachineAttribute>()?.StateMachineType is { ContainsGenericParameters: false } state &&
                    state.GetMethod(nameof(IAsyncStateMachine.MoveNext), flags) is { } move)
                    RuntimeHelpers.PrepareMethod(move.MethodHandle);
            }
        }
    }
}
