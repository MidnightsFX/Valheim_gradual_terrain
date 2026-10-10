using HarmonyLib;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace GradualTerrain.modules {
    internal static class GradualDigging {

        // Smoothing around a dig has to be written by whoever owns each terrain tile: TerrainComp.Save
        // does nothing on a machine that does not own the comp's ZDO, and the next Load from the owner's
        // data wipes whatever was written locally. In multiplayer the tiles around one dig are often owned
        // by different players, so smoothing done only on the digger's machine stuck on the tiles the
        // digger owned and vanished from the rest - and the two copies of every border vertex between
        // them no longer matched, which cracked the ground along the tile border.
        //
        // So the work follows ownership:
        //   1. Vanilla routes the dig to the owner of every tile it touches (RPC_ApplyOperation ->
        //      DoOperation). On the owner of the tile that CONTAINS the dig point - exactly one machine,
        //      see ContainsCenter - a DoOperation postfix queues the smoothing. That machine is the
        //      coordinator. Its copy of the centre already includes the dig, so the centre height it
        //      reads is authoritative (the digger's own copy is stale whenever someone else owns it).
        //   2. One frame later (see SmoothAfterOperation) the coordinator resolves every input the
        //      smoothing depends on: centre height, range, height limits, slopes, and the settled start
        //      value of every border vertex in range (SettleSeamVertices).
        //   3. Tiles it owns, and pristine tiles with no comp yet, it smooths itself, saves and pokes.
        //      Every other tile gets the same inputs in an RPC addressed to its owner, which smooths only
        //      that tile and saves it (RPC_SmoothTerrain).
        // Every owner runs the same SmoothHeightmap on the same inputs, so both copies of a shared border
        // vertex land on the same value whichever machines hold them.
        [HarmonyPatch(typeof(TerrainComp))]
        internal static class OwnerSmoothing {
            // Network Performance System's owner router recognises this name and re-addresses the RPC
            // to the tile's current owner when the sender's copy names an old one. Renaming it here
            // without renaming it there quietly drops that back to vanilla's lost-on-the-way behaviour.
            private const string SmoothRpc = "GradualTerrain_RPC_SmoothTerrain";

            // Bumped whenever the RPC payload changes. Patch versions are allowed to mix on a server
            // (VersionStrictness.Minor), and a payload read with the wrong layout would be garbage.
            private const int SmoothRpcVersion = 1;

            // Everything the smoothing of one tile depends on besides that tile's own deltas. Resolved
            // once by the coordinator and handed to every owner unchanged - config, biome limits and the
            // centre height can all differ between machines for a moment, the request cannot.
            internal sealed class SmoothRequest {
                public Vector3 Center;
                public float CenterHeight;     // world-absolute height of the dug point, after the dig
                public int Range;
                public float MinAdjust;
                public float MaxAdjust;
                public float MineSlope;
                public float HillSlope;
                public float AffectedRadius;   // for grass resets and the comp's last-op radius
            }

            // Initialize runs from TerrainComp.Awake and again from the Community Patch's late recovery of
            // a comp whose heightmap was not loaded yet (Awake bails before Initialize in that case), so
            // hooking it registers the RPC on every comp that can actually hold terrain edits.
            [HarmonyPostfix]
            [HarmonyPatch(nameof(TerrainComp.Initialize))]
            private static void RegisterSmoothRpc(TerrainComp __instance) {
                ZNetView nview = __instance.m_nview;
                if (nview == null) { return; }
                // Register throws on a name that is already taken, so clear it first in case anything
                // ever re-runs Initialize on the same comp.
                nview.Unregister(SmoothRpc);
                nview.Register<ZPackage>(SmoothRpc, (sender, pkg) => RPC_SmoothTerrain(__instance, sender, pkg));
            }

            // Runs on the owner of each tile the dig touched, right after vanilla applied and saved it.
            [HarmonyPostfix]
            [HarmonyPatch(nameof(TerrainComp.DoOperation))]
            private static void QueueSmoothing(TerrainComp __instance, Vector3 pos, TerrainOp.Settings modifier) {
                // Only react to raise/dig operations (mining/raising)
                if (modifier == null || !modifier.m_raise) { return; }
                // Setting adjustment range to 0 effectively disables digging modifications.
                if (ValConfig.AdjustmentRange.Value <= 0) { return; }
                if (!__instance.m_initialized || !__instance.IsOwner()) { return; }
                // The dig reaches every tile its radius overlaps and each of their owners gets here. Only
                // the owner of the tile under the dig point coordinates, so it happens once per dig.
                if (!ContainsCenter(__instance, pos)) { return; }

                __instance.StartCoroutine(SmoothAfterOperation(__instance, pos, modifier.GetRadius()));
            }

            // Wait a frame before smoothing. On the digger's machine TerrainOp.Awake is still sending the
            // dig to the other tiles when the first owned tile reaches DoOperation; starting next frame
            // means every local tile has been dug, and the dig RPCs to other owners leave before the
            // smoothing RPCs that follow them down the same ordered connection.
            private static IEnumerator SmoothAfterOperation(TerrainComp centerComp, Vector3 center, float opRadius) {
                yield return null;
                // The comp can unload, or change hands, in between. Its new owner never saw this dig's
                // smoothing queued, so the dig simply goes unsmoothed, as a dig in an unloaded area would.
                if (centerComp == null || !centerComp.m_initialized || !centerComp.IsOwner()) { yield break; }
                CoordinateSmoothing(centerComp, center, opRadius);
            }

            private static void CoordinateSmoothing(TerrainComp centerComp, Vector3 center, float opRadius) {
                int range = ValConfig.AdjustmentRange.Value;
                if (range <= 0) { return; }

                Heightmap centerHmap = centerComp.m_hmap;
                if (centerHmap == null || centerHmap.m_buildData == null) { return; }

                centerHmap.WorldToVertex(center, out int cent_x, out int cent_y);
                int rowLength = centerHmap.m_width + 1;
                int center_index = cent_y * rowLength + cent_x;
                if (center_index < 0 || center_index >= centerHmap.m_buildData.m_baseHeights.Count) {
                    Logger.LogWarning($"Got invalid index for centerpoint: pos: {center} idx: {center_index} x: {cent_x} y: {cent_y} rowlen: {rowLength}");
                    return;
                }

                // The whole operation uses the limit at the dig position - the same limit vanilla
                // clamped the dig to on every tile it reached (see HeightmapPatches prefix). Resolving the
                // limit per-tile makes adjacent tiles clamp the one crater to different biome limits,
                // which snaps the terrain to mismatched min/max where tiles meet - most visibly at the
                // corner where 4 heightmaps intersect.
                BiomeConfiguration.HeightLimits limits = BiomeConfiguration.GetHeightLimitsAt(center, centerHmap);

                SmoothRequest request = new SmoothRequest {
                    Center = center,
                    // World-absolute height of the dig point: this avoids modification reference issues and can be used to correctly modulate how significant the terrain can deviate.
                    // This comp is owned here and has just applied the dig, so this is the real post-dig height.
                    CenterHeight = centerHmap.m_buildData.m_baseHeights[center_index] + centerHmap.transform.position.y + centerComp.m_levelDelta[center_index],
                    Range = range,
                    MinAdjust = limits.Min,
                    MaxAdjust = limits.Max,
                    MineSlope = ValConfig.MaxAdjustmentMineSlope.Value,
                    HillSlope = ValConfig.MaxAdjustmentHillSlope.Value,
                    AffectedRadius = Mathf.Max(opRadius, range),
                };

                Logger.LogDebug($"Starting gradual terrain change from {center} at height {request.CenterHeight} with limits ->  max:{limits.Max} min:{limits.Min}, coordinated on tile {centerHmap.transform.position}");

                // Every loaded heightmap the operation can reach - including pristine neighbours that do not
                // own a TerrainComp yet (created on demand). This is what lets the change cross a zone seam
                // instead of stopping at the edge of the comp that was dug.
                List<Heightmap> reachable = new List<Heightmap>();
                Heightmap.FindHeightmap(center, range, reachable);
                reachable.RemoveAll(h => h.IsDistantLod || h.m_buildData == null);

                // Vanilla touches vertices out to the corner of a square of ceil(radius) vertices around the
                // vertex nearest the dig, so at most radius * sqrt(2) plus a vertex from the dig point.
                // 1.5 * radius plus two vertices covers that with room to spare.
                float freshRadius = opRadius * 1.5f + 2f * centerHmap.m_scale;
                Dictionary<long, float> settled = SettleSeamVertices(reachable, center, range, freshRadius);

                bool changedHere = false;
                foreach (Heightmap hmap in reachable) {
                    Dictionary<int, float> seamStarts = SeamStartsFor(hmap, center, range, settled);
                    TerrainComp comp = TerrainComp.FindTerrainCompiler(hmap.transform.position);

                    if (comp == null) {
                        // Pristine tile: nobody owns it because nothing exists to own. The coordinator
                        // creates the comp, and only if the smoothing actually has something to write
                        // (see SmoothHeightmap) - it is the one machine that runs for every dig, so one dig
                        // can never make two machines create rival comps for the same tile. A comp created
                        // here is owned here, so it is saved here like any other owned tile.
                        changedHere |= ApplySmoothing(hmap, null, request, seamStarts);
                        continue;
                    }
                    if (!comp.m_initialized || comp.m_nview == null || !comp.m_nview.IsValid()) { continue; }

                    // A comp nobody owns would drop the RPC on every machine; take it, as TerrainComp.Awake does.
                    if (!comp.m_nview.HasOwner()) { comp.m_nview.ClaimOwnership(); }

                    if (comp.m_nview.IsOwner()) {
                        changedHere |= ApplySmoothing(hmap, comp, request, seamStarts);
                    } else {
                        Logger.LogDebug($"Sending terrain smoothing for tile {hmap.transform.position} to its owner {comp.m_nview.GetZDO().GetOwner()}.");
                        comp.m_nview.InvokeRPC(SmoothRpc, WriteRequest(request, seamStarts));
                    }
                }

                if (changedHere && ClutterSystem.instance) {
                    ClutterSystem.instance.ResetGrass(center, request.AffectedRadius);
                }
            }

            // The owner's half: smooth this one tile with the coordinator's inputs and save it.
            private static void RPC_SmoothTerrain(TerrainComp comp, long sender, ZPackage pkg) {
                // Only the owner can save, and only the owner's data survives the next Load. If ownership
                // moved while the RPC was on its way this tile goes unsmoothed for this dig - the same
                // thing vanilla's own RPC_ApplyOperation does with a dig that arrives at a former owner.
                // On a server running Network Performance System both are re-addressed on the way to
                // the current owner, whenever the server can see one.
                if (!comp.m_initialized || !comp.IsOwner()) {
                    Logger.LogDebug($"Dropping terrain smoothing for {comp.transform.position}: not the owner here.");
                    return;
                }
                if (!ReadRequest(pkg, out SmoothRequest request, out Dictionary<int, float> seamStarts)) {
                    Logger.LogWarning($"Ignoring terrain smoothing for {comp.transform.position} from {sender}: it was sent by an incompatible version of GradualTerrain.");
                    return;
                }
                Heightmap hmap = comp.m_hmap;
                if (hmap == null || hmap.IsDistantLod || hmap.m_buildData == null) { return; }

                Logger.LogDebug($"Smoothing tile {hmap.transform.position} for a dig at {request.Center}, sent by {sender}.");
                if (ApplySmoothing(hmap, comp, request, seamStarts) && ClutterSystem.instance) {
                    ClutterSystem.instance.ResetGrass(request.Center, request.AffectedRadius);
                }
            }

            // Smooth one tile this machine owns - or a pristine one it creates on the way - and publish it.
            private static bool ApplySmoothing(Heightmap hmap, TerrainComp comp, SmoothRequest request, Dictionary<int, float> seamStarts) {
                TerrainComp written = SmoothHeightmap(hmap, comp, request, seamStarts);
                if (written == null) { return false; }
                // Other clients reset grass over the last operation's radius when they load the dig;
                // widen it so that covers the smoothed area too.
                written.m_lastOpRadius = request.AffectedRadius;
                written.Save();
                written.m_hmap.Poke();
                return true;
            }

            // Tile bounds are closed on every side in FindTerrainCompiler, so a dig point exactly on a border
            // is inside both tiles and which one it returns depends on each machine's instance order. Half-open
            // bounds put every point in exactly one tile, the same one on every machine, so exactly one
            // owner coordinates each dig.
            private static bool ContainsCenter(TerrainComp comp, Vector3 point) {
                float half = comp.m_size / 2f;
                Vector3 pos = comp.transform.position;
                return point.x >= pos.x - half && point.x < pos.x + half && point.z >= pos.z - half && point.z < pos.z + half;
            }

            private static ZPackage WriteRequest(SmoothRequest request, Dictionary<int, float> seamStarts) {
                ZPackage pkg = new ZPackage();
                pkg.Write(SmoothRpcVersion);
                pkg.Write(request.Center);
                pkg.Write(request.CenterHeight);
                pkg.Write(request.Range);
                pkg.Write(request.MinAdjust);
                pkg.Write(request.MaxAdjust);
                pkg.Write(request.MineSlope);
                pkg.Write(request.HillSlope);
                pkg.Write(request.AffectedRadius);
                pkg.Write(seamStarts.Count);
                foreach (KeyValuePair<int, float> entry in seamStarts) {
                    pkg.Write(entry.Key);
                    pkg.Write(entry.Value);
                }
                return pkg;
            }

            private static bool ReadRequest(ZPackage pkg, out SmoothRequest request, out Dictionary<int, float> seamStarts) {
                request = null;
                seamStarts = null;
                if (pkg.ReadInt() != SmoothRpcVersion) { return false; }

                request = new SmoothRequest {
                    Center = pkg.ReadVector3(),
                    CenterHeight = pkg.ReadSingle(),
                    Range = pkg.ReadInt(),
                    MinAdjust = pkg.ReadSingle(),
                    MaxAdjust = pkg.ReadSingle(),
                    MineSlope = pkg.ReadSingle(),
                    HillSlope = pkg.ReadSingle(),
                    AffectedRadius = pkg.ReadSingle(),
                };
                int count = pkg.ReadInt();
                seamStarts = new Dictionary<int, float>(count);
                for (int i = 0; i < count; i++) {
                    int index = pkg.ReadInt();
                    seamStarts[index] = pkg.ReadSingle();
                }
                return true;
            }

            // A vertex on the edge of a tile is stored once in every tile that shares it, and the copies
            // must hold the same height or the ground splits open along the seam. Copies can already
            // disagree - from digs clamped to each tile's own biome limit before that was fixed, or from
            // edits that never reached one side - so before smoothing, collect what every reachable tile
            // holds for its edge vertices in range and settle each one: copies that agree keep their
            // value, copies that differ meet halfway between the lowest and highest. Only edited copies
            // count, so a tile that was never edited there cannot undo an edit on the other side.
            // Keyed by world grid position, since the same vertex has a different index in each tile.
            //
            // Runs on the coordinator only, which reads other owners' tiles from its replica of their
            // data. Near the dig that replica is usually from before the dig - the owner is applying it
            // at the same time - and counting it would drag the seam halfway back up to the old ground.
            // So within freshRadius, a copy only counts if its tile has already applied this very
            // operation (vanilla records its point in m_lastOpPoint). A tile that has not yet will run
            // the same dig on its copy and reach the same value, and a tile the dig never reached is
            // brought into line with the one it did.
            internal static Dictionary<long, float> SettleSeamVertices(List<Heightmap> reachable, Vector3 center, int range, float freshRadius) {
                Dictionary<long, Vector2> spread = new Dictionary<long, Vector2>(); // x: lowest delta, y: highest
                foreach (Heightmap hmap in reachable) {
                    TerrainComp comp = TerrainComp.FindTerrainCompiler(hmap.transform.position);
                    if (comp == null || !comp.m_initialized) { continue; }
                    bool hasThisOperation = comp.m_lastOpPoint == center;

                    foreach (SeamVertex vertex in SeamVerticesInRange(hmap, center, range)) {
                        if (!comp.m_modifiedHeight[vertex.Index]) { continue; }
                        if (!hasThisOperation && vertex.Distance <= freshRadius) { continue; }

                        float delta = comp.m_levelDelta[vertex.Index];
                        spread[vertex.Key] = spread.TryGetValue(vertex.Key, out Vector2 seen)
                            ? new Vector2(Mathf.Min(seen.x, delta), Mathf.Max(seen.y, delta))
                            : new Vector2(delta, delta);
                    }
                }

                Dictionary<long, float> settled = new Dictionary<long, float>(spread.Count);
                foreach (KeyValuePair<long, Vector2> entry in spread) {
                    // Exact when the copies agree, so a healthy seam is never rewritten.
                    settled[entry.Key] = entry.Value.x == entry.Value.y ? entry.Value.x : (entry.Value.x + entry.Value.y) * 0.5f;
                }
                return settled;
            }

            // The settled start values for this tile's own edge vertices, by vertex index in this tile -
            // what the tile's owner needs, without having to know about the other tiles.
            private static Dictionary<int, float> SeamStartsFor(Heightmap hmap, Vector3 center, int range, Dictionary<long, float> settled) {
                Dictionary<int, float> starts = new Dictionary<int, float>();
                if (settled.Count == 0) { return starts; }
                foreach (SeamVertex vertex in SeamVerticesInRange(hmap, center, range)) {
                    if (settled.TryGetValue(vertex.Key, out float delta)) { starts[vertex.Index] = delta; }
                }
                return starts;
            }

            private struct SeamVertex {
                public int Index;       // this tile's copy
                public long Key;        // the vertex itself, the same in every tile that shares it
                public float Distance;  // from the operation centre
            }

            // The edge vertices of this tile inside the operation disc.
            private static IEnumerable<SeamVertex> SeamVerticesInRange(Heightmap hmap, Vector3 center, int range) {
                float scale = hmap.m_scale;
                int width = hmap.m_width;
                int rowLength = width + 1;
                int half = width / 2;
                Vector3 pos = hmap.transform.position;
                GetVertexWindow(hmap, center, range, out int x0, out int x1, out int y0, out int y1);

                for (int y = y0; y <= y1; y++) {
                    bool edgeRow = y == 0 || y == width;
                    for (int x = x0; x <= x1; x++) {
                        if (!edgeRow && x != 0 && x != width) { continue; }

                        float vertexWorldX = pos.x + (x - half) * scale;
                        float vertexWorldZ = pos.z + (y - half) * scale;
                        float dx = center.x - vertexWorldX;
                        float dz = center.z - vertexWorldZ;
                        float distance = Mathf.Sqrt(dx * dx + dz * dz);
                        if (distance > range) { continue; }

                        yield return new SeamVertex {
                            Index = y * rowLength + x,
                            Key = SeamKey(vertexWorldX, vertexWorldZ, scale),
                            Distance = distance,
                        };
                    }
                }
            }

            // Vertices are on a world-aligned grid, so this is the same for every tile's copy of a vertex.
            private static long SeamKey(float worldX, float worldZ, float scale) {
                long gx = Mathf.RoundToInt(worldX / scale);
                long gz = Mathf.RoundToInt(worldZ / scale);
                return (gx << 32) ^ (gz & 0xFFFFFFFFL);
            }

            // Clamp the iteration window to this heightmap's vertices which are in the modification area
            private static void GetVertexWindow(Heightmap hmap, Vector3 center, int range, out int x0, out int x1, out int y0, out int y1) {
                hmap.WorldToVertex(center, out int ccx, out int ccy);
                int rad = Mathf.CeilToInt(range / hmap.m_scale);
                x0 = Mathf.Max(0, ccx - rad);
                x1 = Mathf.Min(hmap.m_width, ccx + rad);
                y0 = Mathf.Max(0, ccy - rad);
                y1 = Mathf.Min(hmap.m_width, ccy + rad);
            }

            // Walk every vertex of this heightmap within range of the operation centre and pull it onto
            // the allowed slope around the centre height. Runs on the tile's owner, and apart from the
            // tile's own deltas every input comes from the request, so two owners smoothing the two copies
            // of a shared border vertex reach the same value with the same arithmetic.
            // comp is the tile's comp, or null for a pristine tile (created here on the first write).
            // Returns the comp written to, or null when nothing on this tile needed to move.
            internal static TerrainComp SmoothHeightmap(Heightmap hmap, TerrainComp comp, SmoothRequest request, Dictionary<int, float> seamStarts) {
                if (hmap.m_buildData == null) { return null; }
                List<float> baseHeights = hmap.m_buildData.m_baseHeights;

                float scale = hmap.m_scale;
                int width = hmap.m_width;
                int rowLength = width + 1;
                int half = width / 2;
                Vector3 pos = hmap.transform.position;
                Vector3 center = request.Center;
                float centerTotalHeight = request.CenterHeight;

                GetVertexWindow(hmap, center, request.Range, out int x0, out int x1, out int y0, out int y1);

                // Limit is resolved once for the whole operation from the dig position (see
                // CoordinateSmoothing) so the crater clamps consistently across every tile it spans.
                float minAdj = request.MinAdjust;
                float maxAdj = request.MaxAdjust;
                bool wrote = false;

                for (int y = y0; y <= y1; y++) {
                    for (int x = x0; x <= x1; x++) {
                        float vertexWorldX = pos.x + (x - half) * scale;
                        float vertexWorldZ = pos.z + (y - half) * scale;
                        float dx = center.x - vertexWorldX;
                        float dz = center.z - vertexWorldZ;
                        float distanceToCenter = Mathf.Sqrt(dx * dx + dz * dz);
                        if (distanceToCenter > request.Range) { continue; } // disc, not square

                        int index = y * rowLength + x;
                        float baseHeight = baseHeights[index];
                        float currentDelta = comp != null ? comp.m_levelDelta[index] : 0f;

                        // A seam vertex starts from the value its copies were settled on (see
                        // SettleSeamVertices), so every tile sharing it reaches the same answer below.
                        float startDelta = currentDelta;
                        bool onSeam = x == 0 || x == width || y == 0 || y == width;
                        if (onSeam && seamStarts.TryGetValue(index, out float settledDelta)) {
                            startDelta = settledDelta;
                        }
                        float currentTotalHeight = baseHeight + pos.y + startDelta;

                        // Allowed deviation grows linearly with distance
                        float allowedDown = distanceToCenter * request.MineSlope;
                        float allowedUp = distanceToCenter * request.HillSlope;

                        // This is for tamping existing entries down to allowed ranges
                        float newDelta;
                        if (currentTotalHeight > centerTotalHeight + allowedDown) {
                            // sticks up -> pull down onto slope. Absolute level delta so the regenerated height (base + delta) equals the target.
                            newDelta = Mathf.Clamp((centerTotalHeight + allowedDown - pos.y) - baseHeight, minAdj, maxAdj);
                        } else if (currentTotalHeight < centerTotalHeight - allowedUp) {
                            // sits low -> raise up onto slope
                            newDelta = Mathf.Clamp((centerTotalHeight - allowedUp - pos.y) - baseHeight, minAdj, maxAdj);
                        } else if (startDelta != currentDelta) {
                            // within the allowed envelope, but this copy of a seam vertex disagrees with the others - close the gap
                            newDelta = startDelta;
                        } else {
                            continue; // already within the allowed envelope
                        }

                        // If the clamp leaves the vertex exactly where it already is - e.g. it is
                        // already pinned at the +/- limit and the operation only wants to push it
                        // further past that limit - there is nothing to do. Skip it so we don't
                        // create a comp, re-flag the vertex, or trigger a needless save/regenerate.
                        //if (Mathf.Approximately(newDelta, currentDelta)) { continue; }

                        if (comp == null) {
                            // Don't create a comp while this zone's own objects (including its terrain
                            // comp) are still loading - otherwise we race the engine and instantiate a
                            // duplicate, which it reports as "Found another terrain compiler in this area,
                            // removing it". This happens for tiles near the edge of the loaded area as the
                            // player moves. If the zone isn't ready, just don't extend the crater into it.
                            if (ZoneSystem.instance == null || !ZoneSystem.instance.IsZoneLoaded(pos)) { return null; }
                            comp = hmap.GetAndCreateTerrainCompiler();
                            if (comp == null || !comp.m_initialized) { return null; }
                        }

                        comp.m_levelDelta[index] = newDelta;
                        comp.m_modifiedHeight[index] = true;
                        wrote = true;
                    }
                }
                return wrote ? comp : null;
            }
        }
    }
}
