using Content.Server._FarHorizons.Power.Generation.FissionGenerator;
using Content.Server._Mono.AmmoLoader;
using Content.Server._Mono.Sensors;
using Content.Server._Mono.Shuttles;
using Content.Server.Power.Generator;
using Content.Server.Shuttles.Systems;
using Content.Server.Storage.EntitySystems;

namespace Content.Server._KS14.Packet;

public sealed partial class PacketSystem
{
    [Dependency] internal TurbineSystem TurbineSystem = default!;
    [Dependency] internal ShuttleConsoleAutopilotSystem AutopilotSystem = default!;
    [Dependency] internal GeneratorSystem GeneratorSystem = default!;
    [Dependency] internal ShuttleSystem ShuttleSystem = default!;
    [Dependency] internal AmmoLoaderSystem AmmoLoaderSystem = default!;
    [Dependency] internal StorageSystem StorageSystem = default!;
    [Dependency] internal ShipSensorsSystem ShipSensorsSystem = default!;
}
