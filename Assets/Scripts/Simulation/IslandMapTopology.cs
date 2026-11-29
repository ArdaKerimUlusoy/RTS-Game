using System;
using System.Collections.Generic;

namespace RTS.Simulation
{
    public enum EdgeType
    {
        StandardOpen = 0,
        MountainPass = 1,   // Closes during WinterFreeze (Avalanche / Cig)
        BridgeChoke = 2,    // High Stone Bridge choke; stays above Flood water
        ShallowFord = 3,    // Bridge-less River Chokepoint! Walkable in Temperate, Ambush-trap in Drought, Ice in Winter, DROWNS in Flood!
        FrozenBackdoor = 4  // Passable ONLY during WinterFreeze (frozen lake diagonal raid route)
    }

    [Serializable]
    public class MapEdge
    {
        public int FromZone;
        public int ToZone;
        public EdgeType Type;

        public MapEdge(int fromZone, int toZone, EdgeType type)
        {
            FromZone = fromZone;
            ToZone = toZone;
            Type = type;
        }
    }

    [Serializable]
    public class MapZoneDef
    {
        public int Id;
        public string Name;
        public ZoneElevation Elevation;
        public float WorldX;
        public float WorldZ;
        public int FrontageWidth;
        public bool IsCenterContestBelt;
        public bool IsOasisCandidate;
        public bool IsCoalCandidate;
        public bool IsShallowFordChoke;
        public bool IsRichShoreZone;

        public MapZoneDef(
            int id,
            string name,
            ZoneElevation elevation,
            float worldX,
            float worldZ,
            int frontageWidth,
            bool isCenterContest = false,
            bool isOasis = false,
            bool isCoal = false,
            bool isShallowFord = false,
            bool isRichShore = false)
        {
            Id = id;
            Name = name;
            Elevation = elevation;
            WorldX = worldX;
            WorldZ = worldZ;
            FrontageWidth = frontageWidth;
            IsCenterContestBelt = isCenterContest;
            IsOasisCandidate = isOasis;
            IsCoalCandidate = isCoal;
            IsShallowFordChoke = isShallowFord;
            IsRichShoreZone = isRichShore;
        }
    }

    [Serializable]
    public class ResourceNodeState
    {
        public int NodeId;
        public int ZoneId;
        public ResourceType Type;
        public float BaseYieldMultiplier;
        public float LocalOffsetX;
        public float LocalOffsetZ;
        public int OwnerPlayerId = -1;
        public bool HasOutpost;
        public float CaptureProgress;
        public int CapturingPlayerId = -1;
        public bool IsContestSpecialNode;
        public bool IsShoreBoomNode; // High-yield Shipwreck / Coastal Fishery exclusive to Outer Shores!
    }

    /// <summary>
    /// Expanded 520m x 460m 17-Zone Deep Island Topology:
    /// - 4 Rich Outer Shore Peninsulas (1.65x Shipwreck & Fishery boom, doomed at Flood Wave 1!)
    /// - 4 Mid-Valley Basins (Oasis / Coal contest + 2x Flood Retreat)
    /// - 2 Bridge-less Shallow River Fords (Temperate river crossings that become Drought ambush traps & drown in Flood!)
    /// - 4 Fortified High Plateaus behind Steep Mountain Ridges & Mountain Passes
    /// - 2 High Stone Choke Bridges (Safe dry crossings during Floods)
    /// - 1 Towering Central Crown Citadel Island
    /// </summary>
    public class IslandMapTopology
    {
        public readonly List<MapZoneDef> Zones = new List<MapZoneDef>();
        public readonly List<MapEdge> Edges = new List<MapEdge>();

        public IslandMapTopology()
        {
            BuildExpandedIslandGeometry();
        }

        private void BuildExpandedIslandGeometry()
        {
            // 0..3: Outer Shore Peninsulas (Elevation 0 - HUGE 1.65x early Shipwreck/Fishery reward, drowns at Flood 1!)
            Zones.Add(new MapZoneDef(0, "OuterShore_NW", ZoneElevation.OuterCoast, -192f, 138f, 11, isRichShore: true));
            Zones.Add(new MapZoneDef(1, "OuterShore_SW", ZoneElevation.OuterCoast, -192f, -138f, 11, isRichShore: true));
            Zones.Add(new MapZoneDef(2, "OuterShore_NE", ZoneElevation.OuterCoast, 192f, 138f, 11, isRichShore: true));
            Zones.Add(new MapZoneDef(3, "OuterShore_SE", ZoneElevation.OuterCoast, 192f, -138f, 11, isRichShore: true));

            // 4..7: Mid Lowland Valleys (Elevation 1 - Vaha / Komur basins, 2x Fertility on Flood Retreat)
            Zones.Add(new MapZoneDef(4, "Valley_NW", ZoneElevation.LowlandValley, -98f, 62f, 11, isCenterContest: true, isOasis: true));
            Zones.Add(new MapZoneDef(5, "Valley_SW", ZoneElevation.LowlandValley, -98f, -62f, 11, isCenterContest: true, isCoal: true));
            Zones.Add(new MapZoneDef(6, "Valley_NE", ZoneElevation.LowlandValley, 98f, 62f, 11, isCenterContest: true, isCoal: true));
            Zones.Add(new MapZoneDef(7, "Valley_SE", ZoneElevation.LowlandValley, 98f, -62f, 11, isCenterContest: true, isOasis: true));

            // 8..9: Bridge-less Shallow River Fords (Elevation 1, Choke Width = 5! Walkable in Temperate, Cliff Ambush in Drought, DROWNS in Flood!)
            Zones.Add(new MapZoneDef(8, "NorthShallowFord", ZoneElevation.LowlandValley, 0f, 88f, 5, isCenterContest: true, isOasis: true, isShallowFord: true));
            Zones.Add(new MapZoneDef(9, "SouthShallowFord", ZoneElevation.LowlandValley, 0f, -88f, 5, isCenterContest: true, isOasis: true, isShallowFord: true));

            // 10..13: High Plateaus (Elevation 2 - Safe Highland Strongholds behind Steep Mountain Ridges)
            Zones.Add(new MapZoneDef(10, "HighPlateau_NW", ZoneElevation.HighPlateau, -96f, 152f, 8));
            Zones.Add(new MapZoneDef(11, "HighPlateau_SW", ZoneElevation.HighPlateau, -96f, -152f, 8));
            Zones.Add(new MapZoneDef(12, "HighPlateau_NE", ZoneElevation.HighPlateau, 96f, 152f, 8));
            Zones.Add(new MapZoneDef(13, "HighPlateau_SE", ZoneElevation.HighPlateau, 96f, -152f, 8));

            // 14..15: High Stone Choke Bridges (Elevation 2, Choke Width = 4! Dry crossings above Floods!)
            Zones.Add(new MapZoneDef(14, "NorthStoneBridge", ZoneElevation.HighPlateau, 0f, 158f, 4, isCenterContest: true));
            Zones.Add(new MapZoneDef(15, "SouthStoneBridge", ZoneElevation.HighPlateau, 0f, -158f, 4, isCenterContest: true));

            // 16: Central Crown Citadel Island (Elevation 3 - Final Island Peak, Merkez Vaha / Buz Adacigi)
            Zones.Add(new MapZoneDef(16, "CentralCrown_Citadel", ZoneElevation.CentralCrown, 0f, 0f, 7, isCenterContest: true, isOasis: true, isCoal: true));

            // --- EDGES ---
            // Shore to Valley & Shore Coastal Ramps to Plateau
            AddBidirectional(0, 4, EdgeType.StandardOpen);
            AddBidirectional(0, 10, EdgeType.StandardOpen);
            AddBidirectional(1, 5, EdgeType.StandardOpen);
            AddBidirectional(1, 11, EdgeType.StandardOpen);
            AddBidirectional(2, 6, EdgeType.StandardOpen);
            AddBidirectional(2, 12, EdgeType.StandardOpen);
            AddBidirectional(3, 7, EdgeType.StandardOpen);
            AddBidirectional(3, 13, EdgeType.StandardOpen);

            // Same-side North-South Valley Corridors
            AddBidirectional(4, 5, EdgeType.StandardOpen);
            AddBidirectional(6, 7, EdgeType.StandardOpen);

            // Carved Mountain Passes between Valleys and High Plateaus (SEAL SHUT via Avalanches in Winter!)
            AddBidirectional(4, 10, EdgeType.MountainPass);
            AddBidirectional(5, 11, EdgeType.MountainPass);
            AddBidirectional(6, 12, EdgeType.MountainPass);
            AddBidirectional(7, 13, EdgeType.MountainPass);

            // Bridge-less Shallow River Fords (Cross East<->West in Temperate without climbing to Bridges; DROWN in Flood!)
            AddBidirectional(4, 8, EdgeType.ShallowFord);
            AddBidirectional(6, 8, EdgeType.ShallowFord);
            AddBidirectional(5, 9, EdgeType.ShallowFord);
            AddBidirectional(7, 9, EdgeType.ShallowFord);
            AddBidirectional(8, 16, EdgeType.ShallowFord);
            AddBidirectional(9, 16, EdgeType.ShallowFord);

            // Central River Fords from Valleys to Central Crown
            AddBidirectional(4, 16, EdgeType.ShallowFord);
            AddBidirectional(5, 16, EdgeType.ShallowFord);
            AddBidirectional(6, 16, EdgeType.ShallowFord);
            AddBidirectional(7, 16, EdgeType.ShallowFord);

            // High Stone Choke Bridges & Crown Causeways (Stay DRY during Floods!)
            AddBidirectional(10, 14, EdgeType.BridgeChoke);
            AddBidirectional(12, 14, EdgeType.BridgeChoke);
            AddBidirectional(11, 15, EdgeType.BridgeChoke);
            AddBidirectional(13, 15, EdgeType.BridgeChoke);
            AddBidirectional(14, 16, EdgeType.BridgeChoke);
            AddBidirectional(15, 16, EdgeType.BridgeChoke);

            // Winter Frozen Lake Diagonal Backdoors (Raider Ice Highways!)
            AddBidirectional(4, 12, EdgeType.FrozenBackdoor);
            AddBidirectional(6, 10, EdgeType.FrozenBackdoor);
            AddBidirectional(5, 13, EdgeType.FrozenBackdoor);
            AddBidirectional(7, 11, EdgeType.FrozenBackdoor);
        }

        private void AddBidirectional(int a, int b, EdgeType type)
        {
            Edges.Add(new MapEdge(a, b, type));
            Edges.Add(new MapEdge(b, a, type));
        }

        public bool IsZoneSubmerged(int zoneId, ClimatePhase currentPhase, int permanentWaterTier)
        {
            ZoneElevation elev = Zones[zoneId].Elevation;
            if ((int)elev < permanentWaterTier)
                return true;

            if (currentPhase == ClimatePhase.Flood)
            {
                int surgeWaterLevel = Math.Max(2, permanentWaterTier + 1);
                if (elev == ZoneElevation.CentralCrown || zoneId == 14 || zoneId == 15)
                    return false; // Central Crown & High Stone Bridges stay above surge!
                if ((int)elev < surgeWaterLevel)
                    return true;
            }

            return false;
        }

        public bool IsEdgePassable(MapEdge edge, ClimatePhase currentPhase, int permanentWaterTier, out float speedMultiplier)
        {
            speedMultiplier = 1.0f;
            if (IsZoneSubmerged(edge.FromZone, currentPhase, permanentWaterTier) ||
                IsZoneSubmerged(edge.ToZone, currentPhase, permanentWaterTier))
            {
                return false;
            }

            switch (edge.Type)
            {
                case EdgeType.MountainPass:
                    return currentPhase != ClimatePhase.WinterFreeze;

                case EdgeType.FrozenBackdoor:
                    if (currentPhase == ClimatePhase.WinterFreeze)
                    {
                        speedMultiplier = 1.30f;
                        return true;
                    }
                    return false;

                case EdgeType.ShallowFord:
                    if (currentPhase == ClimatePhase.Flood)
                        return false; // Shallow Fords drown completely in Flood!
                    if (currentPhase == ClimatePhase.Drought)
                    {
                        speedMultiplier = 1.40f; // Parched riverbed sprint (but exposed to cliff ambush!)
                        return true;
                    }
                    if (currentPhase == ClimatePhase.WinterFreeze)
                    {
                        speedMultiplier = 1.25f; // Solid ice crossing
                        return true;
                    }
                    speedMultiplier = 0.85f; // Temperate shallow wading crossing!
                    return true;

                case EdgeType.BridgeChoke:
                    speedMultiplier = 0.92f;
                    return true;

                default:
                    return true;
            }
        }

        public List<ResourceNodeState> GenerateSeededResources(int seed)
        {
            Random rng = new Random(seed);
            List<ResourceNodeState> nodes = new List<ResourceNodeState>();
            int nextId = 0;

            foreach (MapZoneDef z in Zones)
            {
                if (z.IsRichShoreZone)
                {
                    // HIGH RISK / HIGH EARLY REWARD SHORES!
                    // Rich 1.60x Coastal Fishery + 1.50x Driftwood + Guaranteed 1.75x Shipwreck Gold Cache!
                    AddNode(nodes, ref nextId, z.Id, ResourceType.Food, RandRange(rng, 1.50f, 1.72f), rng, 20f, isSpecial: false, isShoreBoom: true);
                    AddNode(nodes, ref nextId, z.Id, ResourceType.Timber, RandRange(rng, 1.40f, 1.62f), rng, 20f, isSpecial: false, isShoreBoom: true);
                    AddNode(nodes, ref nextId, z.Id, ResourceType.GoldCoal, RandRange(rng, 1.55f, 1.80f), rng, 20f, isSpecial: false, isShoreBoom: true);
                }
                else if (z.Id >= 10 && z.Id <= 13) // High Plateaus
                {
                    // Safe Highland Start: steady, modest 0.95x..1.10x yields (never floods until endgame!)
                    AddNode(nodes, ref nextId, z.Id, ResourceType.Food, RandRange(rng, 0.92f, 1.08f), rng, 18f, false, false);
                    AddNode(nodes, ref nextId, z.Id, ResourceType.Timber, RandRange(rng, 0.95f, 1.12f), rng, 18f, false, false);
                    AddNode(nodes, ref nextId, z.Id, ResourceType.GoldCoal, RandRange(rng, 0.95f, 1.14f), rng, 18f, false, false);
                }
                else if (z.Id >= 4 && z.Id <= 7) // Mid Valleys
                {
                    AddNode(nodes, ref nextId, z.Id, ResourceType.Food, RandRange(rng, 1.15f, 1.35f), rng, 20f, isSpecial: z.IsOasisCandidate, false);
                    AddNode(nodes, ref nextId, z.Id, ResourceType.GoldCoal, RandRange(rng, 1.15f, 1.35f), rng, 20f, isSpecial: z.IsCoalCandidate, false);
                    AddNode(nodes, ref nextId, z.Id, ResourceType.Timber, RandRange(rng, 1.00f, 1.20f), rng, 20f, false, false);
                }
                else if (z.IsShallowFordChoke) // Bridge-less Shallow River Fords (Zones 8 & 9)
                {
                    // Lucrative Alluvial Gold & River Fish right in the dangerous ford chokepoint!
                    AddNode(nodes, ref nextId, z.Id, ResourceType.Food, RandRange(rng, 1.25f, 1.45f), rng, 10f, isSpecial: true, false);
                    AddNode(nodes, ref nextId, z.Id, ResourceType.GoldCoal, RandRange(rng, 1.25f, 1.45f), rng, 10f, isSpecial: true, false);
                }
                else if (z.Id == 14 || z.Id == 15) // North & South Stone Bridges
                {
                    AddNode(nodes, ref nextId, z.Id, ResourceType.GoldCoal, RandRange(rng, 1.15f, 1.30f), rng, 9f, isSpecial: true, false);
                }
                else if (z.Id == 16) // Central Crown Citadel
                {
                    AddNode(nodes, ref nextId, z.Id, ResourceType.Food, RandRange(rng, 1.40f, 1.65f), rng, 14f, isSpecial: true, false);
                    AddNode(nodes, ref nextId, z.Id, ResourceType.GoldCoal, RandRange(rng, 1.40f, 1.65f), rng, 14f, isSpecial: true, false);
                    AddNode(nodes, ref nextId, z.Id, ResourceType.Timber, RandRange(rng, 1.20f, 1.40f), rng, 14f, isSpecial: true, false);
                }
            }

            return nodes;
        }

        private void AddNode(List<ResourceNodeState> list, ref int nextId, int zoneId, ResourceType type, float mult, Random rng, float spread, bool isSpecial, bool isShoreBoom)
        {
            float angle = (float)(rng.NextDouble() * Math.PI * 2.0);
            float radius = 8f + (float)(rng.NextDouble() * spread);
            list.Add(new ResourceNodeState
            {
                NodeId = nextId++,
                ZoneId = zoneId,
                Type = type,
                BaseYieldMultiplier = mult,
                LocalOffsetX = (float)Math.Cos(angle) * radius,
                LocalOffsetZ = (float)Math.Sin(angle) * radius,
                IsContestSpecialNode = isSpecial,
                IsShoreBoomNode = isShoreBoom
            });
        }

        private static float RandRange(Random rng, float min, float max)
        {
            return min + (float)rng.NextDouble() * (max - min);
        }

        public int FindNextHop(int fromZone, int targetZone, ClimatePhase phase, int waterTier, out float hopSpeedMult)
        {
            hopSpeedMult = 1.0f;
            if (fromZone == targetZone)
                return fromZone;

            int zoneCount = Zones.Count;
            float[] bestCost = new float[zoneCount];
            int[] firstStep = new int[zoneCount];
            float[] firstStepSpeed = new float[zoneCount];
            bool[] visited = new bool[zoneCount];

            for (int i = 0; i < zoneCount; i++)
            {
                bestCost[i] = float.MaxValue;
                firstStep[i] = -1;
                firstStepSpeed[i] = 1f;
            }

            bestCost[fromZone] = 0f;

            for (int iter = 0; iter < zoneCount; iter++)
            {
                int u = -1;
                float best = float.MaxValue;
                for (int i = 0; i < zoneCount; i++)
                {
                    if (!visited[i] && bestCost[i] < best)
                    {
                        best = bestCost[i];
                        u = i;
                    }
                }

                if (u == -1 || u == targetZone)
                    break;
                visited[u] = true;

                foreach (MapEdge e in Edges)
                {
                    if (e.FromZone != u)
                        continue;

                    if (!IsEdgePassable(e, phase, waterTier, out float spd))
                        continue;

                    float edgeCost = 1.0f / Math.Max(0.25f, spd);
                    float cand = bestCost[u] + edgeCost;
                    if (cand < bestCost[e.ToZone])
                    {
                        bestCost[e.ToZone] = cand;
                        firstStep[e.ToZone] = (u == fromZone) ? e.ToZone : firstStep[u];
                        firstStepSpeed[e.ToZone] = (u == fromZone) ? spd : firstStepSpeed[u];
                    }
                }
            }

            if (firstStep[targetZone] != -1)
            {
                hopSpeedMult = firstStepSpeed[targetZone];
                return firstStep[targetZone];
            }

            return fromZone;
        }
    }
}
