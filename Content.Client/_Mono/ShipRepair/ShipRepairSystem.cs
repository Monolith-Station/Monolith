using Content.Shared._Mono.ShipRepair;
using Content.Shared._Mono.ShipRepair.Components;
using Content.Shared.Hands.EntitySystems;
using Robust.Client.GameObjects;
using Robust.Client.Player;
using Robust.Shared.Map;
using Robust.Shared.Serialization.Manager;

namespace Content.Client._Mono.ShipRepair;

public sealed partial class ShipRepairSystem : SharedShipRepairSystem
{
    [Dependency] private IPlayerManager _player = default!;
    [Dependency] private ISerializationManager _serialization = default!;
    [Dependency] private ITileDefinitionManager _tileDefs = default!;
    [Dependency] private MetaDataSystem _metaData = default!;
    [Dependency] private SharedHandsSystem _hands = default!;
    [Dependency] private SpriteSystem _sprite = default!;

    // so Update() is less evil
    private EntityQuery<ShipRepairDataComponent> _dataQuery;
    private EntityQuery<ShipRepairToolComponent> _toolQuery;

    public override void Initialize()
    {
        base.Initialize();

        _dataQuery = GetEntityQuery<ShipRepairDataComponent>();
        _toolQuery = GetEntityQuery<ShipRepairToolComponent>();
        InitGhosts();
    }
}
