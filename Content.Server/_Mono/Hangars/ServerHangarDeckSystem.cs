using Content.Shared._Mono.CCVar;
using Content.Shared._Mono.Hangars;
using Robust.Server.Physics;
using Robust.Shared.Configuration;
using Robust.Shared.Map.Components;

namespace Content.Server._Mono.Hangars;

public sealed partial class ServerHangarDeckSystem : HangarDeckSystem
{
    [Dependency] private GridContactSystem _contacts = default!;
    [Dependency] private IConfigurationManager _config = default!;

    private bool _native;

    public override void Initialize()
    {
        base.Initialize();
        _native = _config.GetCVar(MonoCVars.NativeHangarContacts);
        SubscribeLocalEvent<PostGridSplitEvent>(OnSplit);
    }

    protected override bool EnableContacts(EntityUid grid) => _native && _contacts.Enable(grid, BuildMask);
    protected override void DisableContacts(EntityUid grid) => _contacts.Disable(grid);
    protected override void InvalidateContactTile(EntityUid grid, Vector2i tile) => _contacts.InvalidateTile(grid, tile);

    private void OnSplit(ref PostGridSplitEvent args)
    {
        if (HasComp<HangarDeckComponent>(args.OldGrid) && TryComp<MapGridComponent>(args.Grid, out var grid))
            EnsureDeck(args.Grid, grid);
    }

    private void BuildMask(EntityUid uid, Vector2i chunk, int size, Span<bool> solid)
    {
        if (!_tiles.TryGetDefinition(DeckTileId, out var deck) || !TryComp<MapGridComponent>(uid, out var grid))
            return;

        var origin = chunk * size;
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                var bit = y * size + x;
                if (!solid[bit])
                    continue;

                var cell = origin + new Vector2i(x, y);
                if (_maps.GetTileRef((uid, grid), cell).Tile.TypeId == deck.TileId && !HasSolidAnchor((uid, grid), cell))
                    solid[bit] = false;
            }
        }
    }
}
