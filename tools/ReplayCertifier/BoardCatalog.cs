using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using MonsterPathPredictor.Core;

namespace MonsterPathPredictor.ReplayCertifier
{
    /// <summary>
    /// Loads official PVE board graphs with exact raw unsorted neighbor priority (Red > Blue > None).
    /// Supports both multi-map JSON catalogs and standalone single-map JSON files (e.g., Library 82016).
    /// </summary>
    public sealed class BoardCatalog
    {
        public const int LandTypeBorn = 1;
        public const int LandTypeFillingStation = 2;

        private readonly Dictionary<int, List<(int SceneId, BoardGraph Graph, Dictionary<int, int> LandTypes)>> _byMap = new();
        private readonly Dictionary<int, string> _names = new();

        public int MapCount => _byMap.Count;

        public string GetMapName(int mapId) => _names.TryGetValue(mapId, out var n) ? n : mapId.ToString();

        public bool TryGetGraph(int mapId, int mapIndex, out BoardGraph graph)
        {
            graph = null;
            if (!_byMap.TryGetValue(mapId, out var scenes) || scenes.Count == 0) return false;
            if (mapIndex < 0 || mapIndex >= scenes.Count) return false;
            graph = scenes[mapIndex].Graph;
            return true;
        }

        public bool TryGetLandTypes(int mapId, int mapIndex, out IReadOnlyDictionary<int, int> landTypes)
        {
            landTypes = null;
            if (!_byMap.TryGetValue(mapId, out var scenes) || scenes.Count == 0) return false;
            if (mapIndex < 0 || mapIndex >= scenes.Count) return false;
            var lt = scenes[mapIndex].LandTypes;
            if (lt == null || lt.Count == 0) return false;
            landTypes = lt;
            return true;
        }

        public int LoadJsonFile(string jsonPath)
        {
            if (string.IsNullOrWhiteSpace(jsonPath) || !File.Exists(jsonPath))
                throw new FileNotFoundException($"Map definition file not found: {jsonPath}", jsonPath);

            using var doc = JsonDocument.Parse(File.ReadAllText(jsonPath));
            var root = doc.RootElement;
            int loadedCount = 0;

            if (root.TryGetProperty("maps", out var mapsEl) && mapsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var mapEl in mapsEl.EnumerateArray())
                {
                    int mapId = mapEl.GetProperty("id").GetInt32();
                    string name = mapEl.GetProperty("name").GetString() ?? mapId.ToString();
                    _names[mapId] = name;

                    var scenes = new List<(int SceneId, BoardGraph Graph, Dictionary<int, int> LandTypes)>();
                    foreach (var prop in mapEl.GetProperty("layouts").EnumerateObject())
                    {
                        if (!int.TryParse(prop.Name, out int sceneId)) continue;
                        var graph = ParseNodes(prop.Value.GetProperty("nodes"), mapId, sceneId, jsonPath, out var landTypes);
                        if (!graph.IsCompletePlayableBoard())
                            throw new InvalidDataException($"Map {mapId} layout {sceneId} in \"{jsonPath}\" must contain at least 2 active nodes and 1 active edge.");
                        scenes.Add((sceneId, graph, landTypes));
                    }
                    scenes.Sort((a, b) => a.SceneId.CompareTo(b.SceneId));
                    if (scenes.Count > 0)
                    {
                        _byMap[mapId] = scenes;
                        loadedCount++;
                    }
                }
                return loadedCount;
            }

            if (root.TryGetProperty("id", out var idEl) && root.TryGetProperty("nodes", out var nodesEl))
            {
                int mapId = idEl.GetInt32();
                string name = root.TryGetProperty("name", out var nEl) ? (nEl.GetString() ?? mapId.ToString()) : mapId.ToString();
                int sceneId = root.TryGetProperty("scene", out var sEl) ? sEl.GetInt32() : 0;
                var graph = ParseNodes(nodesEl, mapId, sceneId, jsonPath, out var landTypes);
                if (!graph.IsCompletePlayableBoard())
                    throw new InvalidDataException($"Map {mapId} layout {sceneId} in \"{jsonPath}\" must contain at least 2 active nodes and 1 active edge.");
                _names[mapId] = name;
                _byMap[mapId] = new List<(int, BoardGraph, Dictionary<int, int>)> { (sceneId, graph, landTypes) };
                return 1;
            }

            return 0;
        }

        private static BoardGraph ParseNodes(JsonElement nodesEl, int mapId, int sceneId, string jsonPath, out Dictionary<int, int> landTypes)
        {
            var nodes = new List<LandNodeSnapshot>();
            var seenIds = new HashSet<int>();
            landTypes = new Dictionary<int, int>();
            foreach (var nEl in nodesEl.EnumerateArray())
            {
                int id = nEl.GetProperty("id").GetInt32();
                if (id < 0)
                {
                    throw new InvalidDataException(
                        $"Map {mapId} layout {sceneId} in \"{jsonPath}\" contains negative node id {id}.");
                }
                if (!seenIds.Add(id))
                {
                    throw new InvalidDataException(
                        $"Map {mapId} layout {sceneId} in \"{jsonPath}\" contains duplicate node id {id}.");
                }
                if (nEl.TryGetProperty("land_type", out var ltEl) && ltEl.ValueKind == JsonValueKind.Number && ltEl.TryGetInt32(out int ltVal))
                {
                    landTypes[id] = ltVal;
                }
                var nbs = nEl.GetProperty("neighbors").EnumerateArray().Select(x => x.GetInt32()).ToArray();
                nodes.Add(new LandNodeSnapshot(id, nbs));
            }

            for (int i = 0; i < nodes.Count; i++)
            {
                var node = nodes[i];
                var nbs = node.NeighborIds;
                if (nbs == null) continue;
                for (int j = 0; j < nbs.Length; j++)
                {
                    int targetId = nbs[j];
                    if (targetId < 0 || !seenIds.Contains(targetId))
                    {
                        throw new InvalidDataException(
                            $"Map {mapId} layout {sceneId} in \"{jsonPath}\" tile {node.Id} references invalid/missing neighbor {targetId}.");
                    }
                }
            }

            return new BoardGraph(nodes);
        }
    }
}
