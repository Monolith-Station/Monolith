// Mono - Refactored into smaller subsystems
using System.Numerics;
// Mono Start
using Content.Server._Mono.Planets;
using Content.Shared._Mono.ArmoredVehicle;
// Mono End
using Content.Shared.Parallax.Biomes;
using Content.Shared.Parallax.Biomes.Markers;
using Robust.Shared.Player;
using Robust.Shared.Utility;
using ChunkIndicesEnumerator = Robust.Shared.Map.Enumerators.ChunkIndicesEnumerator;

namespace Content.Server.Parallax;

public sealed partial class BiomeSystem
{
    private void InitializePlayerTracker()
    {
        // PlayerTracker methods are now part of this partial class
    }

    /// <summary>
    /// Processes all players and viewers to determine which chunks need to be loaded.
    /// </summary>
    private void ProcessPlayerChunkRequests()
    {
        // Get chunks in range
        foreach (var pSession in Filter.GetAllPlayers(_playerManager))
        {
            if (_xformQuery.TryGetComponent(pSession.AttachedEntity, out var xform) &&
                _handledEntities.Add(pSession.AttachedEntity.Value) &&
                 _biomeQuery.TryGetComponent(xform.MapUid, out var biome) &&
                biome.Enabled &&
                CanLoad(pSession.AttachedEntity.Value))
            {
                var worldPos = _transform.GetWorldPosition(xform);
                AddChunksInRange(biome, worldPos);

                foreach (var layer in biome.MarkerLayers)
                {
                    var layerProto = ProtoManager.Index(layer);
                    AddMarkerChunksInRange(biome, worldPos, layerProto);
                }
            }

            foreach (var viewer in pSession.ViewSubscriptions)
            {
                if (!_handledEntities.Add(viewer) ||
                    !_xformQuery.TryGetComponent(viewer, out xform) ||
                    !_biomeQuery.TryGetComponent(xform.MapUid, out biome) ||
                    !biome.Enabled ||
                    !CanLoad(viewer))
                {
                    continue;
                }

                var worldPos = _transform.GetWorldPosition(xform);
                // Mono Start
                Dictionary<Vector2i, ulong>? buried = null;
                if (TryComp<PlanetMapComponent>(xform.MapUid, out var planet) && planet.Subsoil != null &&
                    MetaData(viewer).EntityPrototype?.ID == "CEZLevelEye")
                    buried = planet.Subsoil;

                AddChunksInRange(biome, worldPos, buried);
                // Mono End

                foreach (var layer in biome.MarkerLayers)
                {
                    var layerProto = ProtoManager.Index(layer);
                    AddMarkerChunksInRange(biome, worldPos, layerProto);
                }
            }
        }

        // Mono Start
        var vehicles = EntityQueryEnumerator<AmphibiousHullComponent, TransformComponent>();
        while (vehicles.MoveNext(out var uid, out _, out var xform))
        {
            if (_handledEntities.Contains(uid) ||
                !_biomeQuery.TryGetComponent(xform.MapUid, out var biome) || !biome.Enabled ||
                !TryComp<PlanetMapComponent>(xform.MapUid, out var planet) || planet.Shallows == null ||
                !_activeChunks.TryGetValue(biome, out var chunks))
                continue;

            _handledEntities.Add(uid);
            var position = _transform.GetWorldPosition(xform);
            var area = Box2.CenteredAround(position, new Vector2(ChunkSize * 2));
            var enumerator = new ChunkIndicesEnumerator(area, ChunkSize);
            while (enumerator.MoveNext(out var origin))
                chunks.Add(origin.Value * ChunkSize);
        }
        // Mono End
    }

    private bool CanLoad(EntityUid uid)
    {
        return !_ghostQuery.HasComp(uid) || _tags.HasTag(uid, AllowBiomeLoadingTag);
    }

    private void AddChunksInRange(BiomeComponent biome, Vector2 worldPos, Dictionary<Vector2i, ulong>? buried = null) // Mono
    {
        var enumerator = new ChunkIndicesEnumerator(_loadArea.Translated(worldPos), ChunkSize);

        while (enumerator.MoveNext(out var chunkOrigin))
        {
            // Mono Start
            var origin = chunkOrigin.Value * ChunkSize;
            if (buried?.GetValueOrDefault(origin) == ulong.MaxValue)
                continue;

            _activeChunks[biome].Add(origin);
            // Mono End
        }
    }

    private void AddMarkerChunksInRange(BiomeComponent biome, Vector2 worldPos, IBiomeMarkerLayer layer)
    {
        // Offset the load area so it's centralised.
        var loadArea = new Box2(0, 0, layer.Size, layer.Size);
        var halfLayer = new Vector2(layer.Size / 2f);

        var enumerator = new ChunkIndicesEnumerator(loadArea.Translated(worldPos - halfLayer), layer.Size);

        while (enumerator.MoveNext(out var chunkOrigin))
        {
            var lay = _markerChunks[biome].GetOrNew(layer.ID);
            lay.Add(chunkOrigin.Value * layer.Size);
        }
    }
}
