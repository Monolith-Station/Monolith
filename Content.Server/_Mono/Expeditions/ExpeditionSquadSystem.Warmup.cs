using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Content.Server.Chat.Systems;
using Content.Server.NPC.HTN;
using Content.Server.NPC.Pathfinding;
using Content.Server.NPC.Systems;
using Content.Server.Weapons.Ranged.Systems;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Inventory;
using Content.Shared.Weapons.Ranged.Systems;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization;

namespace Content.Server._Mono.Expeditions;

public sealed partial class ExpeditionSquadSystem
{
    private bool _preparedRecruit = !RuntimeFeature.IsDynamicCodeCompiled;

    private async Task PrepareRecruit(EntProtoId recruit, Func<Task> suspend)
    {
        const BindingFlags flags = BindingFlags.DeclaredOnly | BindingFlags.Public | BindingFlags.Instance;
        foreach (var entry in _prototypes.Index(recruit).Components.Values)
        {
            if (entry.Component is not ISerializationGenerated generated)
                continue;

            var type = generated.GetType();
            foreach (var method in type.GetMethods(flags))
            {
                if (method.Name != nameof(ISerializationGenerated.Copy) || method.IsAbstract || method.ContainsGenericParameters ||
                    method.GetParameters() is not [{ ParameterType: var target }, ..])
                    continue;

                if (target == typeof(object).MakeByRefType() || target == type.MakeByRefType())
                    RuntimeHelpers.PrepareMethod(method.MethodHandle);
            }

            await suspend();
        }

        _preparedRecruit = true;
    }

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
                if (method.GetCustomAttribute<AsyncStateMachineAttribute>()?.StateMachineType is not { ContainsGenericParameters: false } state)
                    continue;

                var map = state.GetInterfaceMap(typeof(IAsyncStateMachine));
                for (var i = 0; i < map.InterfaceMethods.Length; i++)
                {
                    if (map.InterfaceMethods[i].Name == nameof(IAsyncStateMachine.MoveNext))
                        RuntimeHelpers.PrepareMethod(map.TargetMethods[i].MethodHandle);
                }
            }
        }
    }
}
