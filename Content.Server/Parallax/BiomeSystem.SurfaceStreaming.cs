using System.Linq;
using System.Numerics;
using Content.Shared._Eclipse.Industrial;
using Content.Shared.Chemistry.Components;
using Content.Shared.Chemistry.Components.SolutionManager;
using Content.Shared._Lavaland.Procedural;
using Content.Shared.Decals;
using Content.Shared.Mobs.Components;
using Content.Shared.Parallax.Biomes;
using Content.Shared.Parallax.Biomes.Markers;
using Content.Shared.Stacks;
using Robust.Shared.EntitySerialization;
using Robust.Shared.EntitySerialization.Components;
using Robust.Shared.EntitySerialization.Systems;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics.Components;
using Robust.Shared.Serialization.Markdown.Mapping;
using Robust.Shared.Timing;
using Robust.Shared.Utility;
using ChunkIndicesEnumerator = Robust.Shared.Map.Enumerators.ChunkIndicesEnumerator;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace Content.Server.Parallax;

public sealed partial class BiomeSystem
{
    [Dependency] private readonly IGameTiming _surfaceTiming = default!;
    [Dependency] private readonly EntityLookupSystem _surfaceLookup = default!;
    [Dependency] private readonly IDependencyCollection _surfaceDependencies = default!;
    [Dependency] private readonly MapLoaderSystem _surfaceMapLoader = default!;

    public const int SurfaceChunkSize = PlanetSectors.ChunkSize;
    private const int SurfaceLoadsPerTick = 2;
    private const int SurfaceUnloadsPerTick = 1;
    private static readonly TimeSpan SurfaceWorkBudget = TimeSpan.FromMilliseconds(3);
    private static readonly TimeSpan SurfaceUnloadDelay = TimeSpan.FromSeconds(10);
    private static readonly Vector2i[] SurfaceBiomeOffsets = [Vector2i.Zero, new(0, ChunkSize), new(ChunkSize, 0), new(ChunkSize, ChunkSize)];

    private readonly Dictionary<BiomeComponent, SurfaceStream> _surfaceStreams = new();
    private readonly HashSet<EntityUid> _surfaceEntities = new();
    private readonly HashSet<EntityUid> _removableSurfaceEntities = new();
    private readonly HashSet<EntityUid> _dormantSurfaceEntities = new();
    private readonly Dictionary<Vector2i, string?> _surfaceMarkerPrototypes = new();
    private readonly List<(EntityUid Uid, MapGridComponent Grid, BiomeComponent Biome, SurfaceStream Surface)> _scheduledSurfaces = new();
    private int _nextSurface;

    private sealed class SurfaceStream
    {
        public readonly Dictionary<Vector2i, float> Wanted = new();
        public readonly Dictionary<Vector2i, TimeSpan> PreloadUntil = new();
        public readonly Dictionary<Vector2i, TimeSpan> Loaded = new();
        public readonly HashSet<Vector2i> Viewed = new();
        public readonly HashSet<Vector2i> AmbientReady = new();
        public readonly Dictionary<Vector2i, SurfaceSnapshot> Saved = new();
        public bool ApplyingTiles;
    }

    private sealed record SurfaceSnapshot(List<(Vector2i, Tile)> Tiles, List<Decal> Decals, SurfaceEntities? Entities);
    private sealed record SurfaceEntities(MappingDataNode Data, HashSet<int> Anchored);

    /// <summary>
    /// Enables bounded streaming on an unrotated map grid before its first biome update.
    /// </summary>
    public void EnableSurfaceStreaming(EntityUid mapUid)
    {
        if (TryComp<BiomeComponent>(mapUid, out var biome) && HasComp<MapGridComponent>(mapUid))
            _surfaceStreams.TryAdd(biome, new());
    }

    /// <summary>
    /// Prioritizes world-space chunks for an arrival and holds them through the requested time.
    /// </summary>
    public void RequestSurfacePreload(EntityUid mapUid, Box2 area, TimeSpan holdTime)
    {
        if (!TryComp<BiomeComponent>(mapUid, out var biome) || !_surfaceStreams.TryGetValue(biome, out var surface))
            return;

        var expiry = _surfaceTiming.CurTime + holdTime;
        var chunks = new ChunkIndicesEnumerator(area, SurfaceChunkSize);
        while (chunks.MoveNext(out var index))
        {
            var origin = index.Value * SurfaceChunkSize;
            if (surface.PreloadUntil.GetValueOrDefault(origin) < expiry)
                surface.PreloadUntil[origin] = expiry;
        }
    }

    /// <summary>
    /// Returns whether all arrival chunks were applied. Legacy maps retain their own loading behavior.
    /// </summary>
    public bool IsSurfacePreloaded(EntityUid mapUid, Box2 area)
    {
        if (!TryComp<BiomeComponent>(mapUid, out var biome) || !_surfaceStreams.TryGetValue(biome, out var surface))
            return true;

        var chunks = new ChunkIndicesEnumerator(area, SurfaceChunkSize);
        while (chunks.MoveNext(out var index))
        {
            if (!surface.Loaded.ContainsKey(index.Value * SurfaceChunkSize))
                return false;
        }

        return true;
    }

    public bool IsGeneratedSurfaceEntity(EntityUid mapUid, EntityUid candidate)
    {
        if (!TryComp<BiomeComponent>(mapUid, out var biome) || !_surfaceStreams.ContainsKey(biome) ||
            !_xformQuery.TryGetComponent(candidate, out var transform) || transform.ParentUid != mapUid)
            return false;

        var tile = transform.LocalPosition.Floored();
        var origin = SharedMapSystem.GetChunkIndices(tile, ChunkSize) * ChunkSize;
        return biome.LoadedEntities.TryGetValue(origin, out var entities) &&
            entities.TryGetValue(candidate, out var generatedTile) &&
            tile == generatedTile && CanRemoveSurfaceEntity(candidate, transform);
    }

    private void OnSurfaceBiomeShutdown(Entity<BiomeComponent> ent, ref ComponentShutdown args)
    {
        _surfaceStreams.Remove(ent.Comp);
    }

    private void OnSurfaceTileChanged(ref TileChangedEvent ev)
    {
        if (!TryComp<BiomeComponent>(ev.Entity, out var biome) ||
            !_surfaceStreams.TryGetValue(biome, out var surface) || surface.ApplyingTiles)
            return;

        foreach (var change in ev.Changes)
        {
            var origin = SharedMapSystem.GetChunkIndices(change.GridIndices, ChunkSize) * ChunkSize;
            biome.ModifiedTiles.GetOrNew(origin).Add(change.GridIndices);
        }
    }

    private void AddSurfaceViewer(SurfaceStream surface, Vector2 center)
    {
        var viewed = new ChunkIndicesEnumerator(_loadArea.Translated(center), SurfaceChunkSize);
        while (viewed.MoveNext(out var viewIndex))
            surface.Viewed.Add(viewIndex.Value * SurfaceChunkSize);

        var range = new Vector2(_loadRange + SurfaceChunkSize);
        var chunks = new ChunkIndicesEnumerator(new Box2(center - range, center + range), SurfaceChunkSize);
        var keepUntil = _surfaceTiming.CurTime + SurfaceUnloadDelay;
        while (chunks.MoveNext(out var index))
        {
            var origin = index.Value * SurfaceChunkSize;
            var distance = Vector2.DistanceSquared(center, origin + new Vector2(SurfaceChunkSize / 2f));
            AddSurfaceInterest(surface, origin, distance, keepUntil);
        }
    }

    private static void AddSurfaceInterest(SurfaceStream surface, Vector2i origin, float distance, TimeSpan keepUntil)
    {
        if (surface.Loaded.TryGetValue(origin, out var existing))
        {
            if (keepUntil > existing)
                surface.Loaded[origin] = keepUntil;
            return;
        }

        if (!surface.Wanted.TryGetValue(origin, out var priority) || distance < priority)
            surface.Wanted[origin] = distance;
    }

    private void UpdateScheduledSurfaces()
    {
        if (_scheduledSurfaces.Count == 0)
            return;

        var started = Stopwatch.GetTimestamp();
        _nextSurface %= _scheduledSurfaces.Count;
        for (var i = 0; i < _scheduledSurfaces.Count; i++)
        {
            var (uid, grid, biome, surface) = _scheduledSurfaces[_nextSurface];
            UpdateSurface(uid, grid, biome, surface, started);
            _nextSurface = (_nextSurface + 1) % _scheduledSurfaces.Count;
            if (Stopwatch.GetElapsedTime(started) >= SurfaceWorkBudget)
                break;
        }

        foreach (var scheduled in _scheduledSurfaces)
        {
            scheduled.Surface.Wanted.Clear();
            scheduled.Surface.Viewed.Clear();
        }

        _scheduledSurfaces.Clear();
    }

    private void UpdateSurface(EntityUid uid, MapGridComponent grid, BiomeComponent biome, SurfaceStream surface, long started)
    {
        var now = _surfaceTiming.CurTime;
        foreach (var (origin, expires) in surface.PreloadUntil)
        {
            if (expires <= now)
                surface.PreloadUntil.Remove(origin);
            else
                AddSurfaceInterest(surface, origin, -1, now + SurfaceUnloadDelay);
        }

        if (surface.Wanted.Count != 0)
        {
            var loaded = 0;
            foreach (var (origin, _) in surface.Wanted.OrderBy(chunk => chunk.Value))
            {
                if (LoadSurfaceChunk(uid, grid, biome, surface, origin))
                    surface.Loaded[origin] = now + SurfaceUnloadDelay;
                if (++loaded >= SurfaceLoadsPerTick || Stopwatch.GetElapsedTime(started) >= SurfaceWorkBudget)
                    break;
            }

        }

        if (Stopwatch.GetElapsedTime(started) < SurfaceWorkBudget)
        {
            foreach (var origin in surface.Viewed)
            {
                if (!surface.Loaded.ContainsKey(origin) || surface.AmbientReady.Contains(origin))
                    continue;

                PrepareSurfaceMarkers(uid, grid, biome, origin, includeAmbient: true);
                foreach (var offset in SurfaceBiomeOffsets)
                    LoadChunkMarkers(biome, uid, grid, origin + offset, biome.Seed);
                surface.AmbientReady.Add(origin);
                break;
            }
        }

        var unloaded = 0;
        foreach (var (origin, keepUntil) in surface.Loaded)
        {
            if (keepUntil > now)
                continue;

            if (TryUnloadSurfaceChunk(uid, grid, biome, surface, origin))
            {
                surface.Loaded.Remove(origin);
                surface.AmbientReady.Remove(origin);
            }
            else
                surface.Loaded[origin] = now + SurfaceUnloadDelay;

            if (++unloaded >= SurfaceUnloadsPerTick || Stopwatch.GetElapsedTime(started) >= SurfaceWorkBudget)
                break;
        }
    }

    private bool LoadSurfaceChunk(EntityUid uid, MapGridComponent grid, BiomeComponent biome, SurfaceStream surface, Vector2i origin)
    {
        // Marker placement and the saved biome format keep the original 8-tile coordinate system.
        // Commit all four units together before the 16-tile surface chunk counts as ready.
        surface.ApplyingTiles = true;
        try
        {
            if (surface.Saved.TryGetValue(origin, out var snapshot))
                _mapSystem.SetTiles(uid, grid, snapshot.Tiles);

            PrepareSurfaceMarkers(uid, grid, biome, origin, includeAmbient: false);
            foreach (var offset in SurfaceBiomeOffsets)
            {
                var part = origin + offset;
                LoadChunkMarkers(biome, uid, grid, part, biome.Seed, includeAmbient: false);
                if (biome.LoadedChunks.Add(part))
                    LoadChunk(biome, uid, grid, part, biome.Seed);
            }

            if (snapshot == null)
                return true;

            if (snapshot.Entities != null && !RestoreSurfaceEntities(uid, origin, snapshot.Entities))
                return false;
            foreach (var decal in snapshot.Decals)
                _decals.TryAddDecal(decal, new EntityCoordinates(uid, decal.Coordinates), out _);
            surface.Saved.Remove(origin);
            return true;
        }
        finally
        {
            surface.ApplyingTiles = false;
        }
    }

    private void PrepareSurfaceMarkers(EntityUid uid, MapGridComponent grid, BiomeComponent biome, Vector2i origin, bool includeAmbient)
    {
        _surfaceMarkerPrototypes.Clear();
        var bounds = new Box2i(origin, origin + SurfaceChunkSize);
        var layerIndex = 0;
        foreach (var marker in biome.MarkerLayers)
        {
            layerIndex++;
            var layer = ProtoManager.Index<BiomeMarkerLayerPrototype>(marker);
            if ((layer.EntityMask.Count == 0) != includeAmbient || !biome.LoadedMarkers.GetOrNew(marker.Id).Add(origin))
                continue;

            // Use the prototype's density but roll individual groups in the interested 16-tile
            // chunk. The previous generator could scan an entire 128- or 512-tile area at once.
            var interior = Math.Max(0, layer.Size - 2 * (int) (layer.Radius / 2f));
            var originalGroups = Math.Min(layer.MaxCount, MathF.Floor(interior * interior / (layer.Radius * layer.Radius)));
            var expected = originalGroups * bounds.Area / (layer.Size * layer.Size);
            var random = new Random(unchecked(biome.Seed ^ (origin.X * 73856093) ^ (origin.Y * 19349663) ^ (layerIndex * 83492791)));
            var count = (int) expected;
            if (random.NextDouble() < expected - count)
                count++;
            if (count == 0)
                continue;

            GetMarkerNodes(uid, biome, grid, layer, false, bounds, count, random, out var nodes,
                out _, prototypeCache: _surfaceMarkerPrototypes);

            foreach (var node in nodes.Keys)
            {
                var part = SharedMapSystem.GetChunkIndices(node, ChunkSize) * ChunkSize;
                biome.PendingMarkers.GetOrNew(part).GetOrNew(marker.Id).Add(node);
            }
        }
    }

    private bool TryUnloadSurfaceChunk(EntityUid uid, MapGridComponent grid, BiomeComponent biome, SurfaceStream surface, Vector2i origin)
    {
        var area = new Box2(origin, origin + new Vector2(SurfaceChunkSize));
        if (_mapManager.FindGridsIntersecting(Transform(uid).MapID, area, includeMap: false).Any())
            return false;
        _surfaceEntities.Clear();
        _removableSurfaceEntities.Clear();
        _dormantSurfaceEntities.Clear();
        // Keep real gameplay entities, their links and the tiles supporting them intact.
        _surfaceLookup.GetEntitiesIntersecting(uid, area, _surfaceEntities, LookupFlags.All & ~LookupFlags.Contained);
        foreach (var entity in _surfaceEntities)
        {
            if (!_xformQuery.TryGetComponent(entity, out var transform) || transform.ParentUid != uid)
                continue;

            var tile = transform.LocalPosition.Floored();
            var part = SharedMapSystem.GetChunkIndices(tile, ChunkSize) * ChunkSize;
            if (biome.LoadedEntities.TryGetValue(part, out var entities) &&
                entities.TryGetValue(entity, out var generatedTile) && tile == generatedTile &&
                CanRemoveSurfaceEntity(entity, transform))
            {
                _removableSurfaceEntities.Add(entity);
                continue;
            }

            if (SharedMapSystem.GetChunkIndices(tile, SurfaceChunkSize) * SurfaceChunkSize != origin ||
                !CanStoreSurfaceEntity(entity, transform))
                return false;

            _dormantSurfaceEntities.Add(entity);
        }

        if (!TryStoreSurfaceEntities(out var savedEntities))
            return false;
        surface.ApplyingTiles = true;
        try
        {
            // Removing a floor also removes decals on it. Capture custom decals before clearing
            // any terrain; generated decals are handled by the regular biome unload path.
            var savedDecals = new List<Decal>();
            foreach (var (id, decal) in _decals.GetDecalsIntersecting(uid, area))
            {
                var indices = decal.Coordinates.Floored();
                if (SharedMapSystem.GetChunkIndices(indices, SurfaceChunkSize) * SurfaceChunkSize != origin)
                    continue;

                var part = SharedMapSystem.GetChunkIndices(indices, ChunkSize) * ChunkSize;
                if (biome.LoadedDecals.TryGetValue(part, out var generated) && generated.ContainsKey(id))
                    continue;

                if (_decals.RemoveDecal(uid, id))
                    savedDecals.Add(decal);
            }

            foreach (var entity in _dormantSurfaceEntities)
            {
                var tile = Transform(entity).LocalPosition.Floored();
                var part = SharedMapSystem.GetChunkIndices(tile, ChunkSize) * ChunkSize;
                biome.ModifiedTiles.GetOrNew(part).Add(tile);
                Del(entity);
            }

            foreach (var offset in SurfaceBiomeOffsets)
            {
                var part = origin + offset;
                if (biome.LoadedChunks.Remove(part))
                    UnloadChunk(biome, uid, grid, part, biome.Seed, _tiles, _removableSurfaceEntities);
            }

            var savedTiles = new List<(Vector2i, Tile)>();
            foreach (var offset in SurfaceBiomeOffsets)
            {
                if (!biome.ModifiedTiles.TryGetValue(origin + offset, out var modified))
                    continue;

                foreach (var indices in modified)
                {
                    if (!_mapSystem.TryGetTile(grid, indices, out var tile) || tile.IsEmpty ||
                        _mapSystem.GetAnchoredEntitiesEnumerator(uid, grid, indices).MoveNext(out _))
                        continue;

                    savedTiles.Add((indices, tile));
                    _tiles.Add((indices, Tile.Empty));
                }
            }

            if (savedTiles.Count != 0 || savedDecals.Count != 0 || savedEntities != null)
                surface.Saved[origin] = new SurfaceSnapshot(savedTiles, savedDecals, savedEntities);

            _mapSystem.SetTiles(uid, grid, _tiles);
            _tiles.Clear();
            return true;
        }
        finally
        {
            surface.ApplyingTiles = false;
        }
    }

    private bool CanRemoveSurfaceEntity(EntityUid uid, TransformComponent transform)
    {
        return transform.Anchored && transform.ChildCount == 0 && !HasComp<MobStateComponent>(uid) &&
            transform.LocalRotation == Angle.Zero && EntityManager.IsDefault(uid);
    }

    private bool CanStoreSurfaceEntity(EntityUid uid, TransformComponent transform)
    {
        if (!TryComp<MetaDataComponent>(uid, out var metadata) ||
            metadata.EntityPrototype is not { MapSavable: true } prototype)
            return false;

        if (transform.Anchored)
        {
            // These have no connected machinery. Keep unfamiliar or connected structures live.
            return transform.ChildCount == 0 &&
                (HasComp<IndustrialResourceDepositComponent>(uid) || prototype.ID is "WallSolid" or "WallWood" ||
                    (prototype.ID.StartsWith("WallRock", StringComparison.Ordinal) &&
                        !prototype.ID.EndsWith("Gibtonite", StringComparison.Ordinal)));
        }

        if (!HasComp<StackComponent>(uid) ||
            (TryComp<PhysicsComponent>(uid, out var physics) &&
                (physics.LinearVelocity != Vector2.Zero || physics.AngularVelocity != 0)))
            return false;

        // Some solid resources keep their grinding reagents in hidden solution entities.
        var children = transform.ChildEnumerator;
        while (children.MoveNext(out var child))
        {
            if (!IsSurfaceSolution(uid, child))
                return false;
        }

        return true;
    }

    private bool IsSurfaceSolution(EntityUid root, EntityUid child)
    {
        return TryComp<ContainedSolutionComponent>(child, out var relation) && relation.Container == root &&
            HasComp<SolutionComponent>(child) && Transform(child).ChildCount == 0;
    }

    private bool TryStoreSurfaceEntities(out SurfaceEntities? saved)
    {
        saved = null;
        if (_dormantSurfaceEntities.Count == 0)
            return true;

        var serializer = new EntitySerializer(_surfaceDependencies, SerializationOptions.Default with
        {
            MissingEntityBehaviour = MissingEntityBehaviour.PartialInclude,
            LogAutoInclude = null
        });
        serializer.OnIsSerializeable += RejectExternalSurfaceEntities;
        try
        {
            serializer.SerializeEntityRecursive(_dormantSurfaceEntities);
            var anchored = new HashSet<int>();
            foreach (var entity in _dormantSurfaceEntities)
            {
                if (Transform(entity).Anchored)
                    anchored.Add(serializer.YamlUidMap[entity]);
            }

            saved = new SurfaceEntities(serializer.Write(), anchored);
            return true;
        }
        catch (Exception exception)
        {
            // A linked object must remain in the world rather than lose an external reference.
            Log.Debug($"Keeping linked surface entities resident: {exception.Message}");
            return false;
        }
    }

    private void RejectExternalSurfaceEntities(Entity<MetaDataComponent> entity, ref bool serializable)
    {
        if (!serializable || _dormantSurfaceEntities.Contains(entity))
            return;

        serializable = _xformQuery.TryGetComponent(entity, out var transform) &&
            _dormantSurfaceEntities.Contains(transform.ParentUid) && IsSurfaceSolution(transform.ParentUid, entity);
    }

    private bool RestoreSurfaceEntities(EntityUid uid, Vector2i origin, SurfaceEntities saved)
    {
        LoadResult? result = null;
        try
        {
            var options = new MapLoadOptions
            {
                MergeMap = Transform(uid).MapID,
                DeserializationOptions = DeserializationOptions.Default with { StoreYamlUids = true }
            };
            if (!_surfaceMapLoader.TryLoadGeneric(saved.Data, $"surface {uid} chunk {origin}", out result, options))
                return false;

            // Merging orphaned roots to an existing map unanchors them before initialization.
            foreach (var entity in result.Entities)
            {
                if (!TryComp<YamlUidComponent>(entity, out var yaml))
                    continue;

                if (saved.Anchored.Contains(yaml.Uid) && !_transform.AnchorEntity(entity))
                    throw new InvalidOperationException($"Could not re-anchor restored entity {entity}.");
                RemComp<YamlUidComponent>(entity);
            }

            return true;
        }
        catch (Exception exception)
        {
            if (result != null)
            {
                foreach (var entity in result.Entities)
                    Del(entity);
            }
            Log.Error($"Failed to restore surface {uid} chunk {origin}: {exception}");
            return false;
        }
    }

}
