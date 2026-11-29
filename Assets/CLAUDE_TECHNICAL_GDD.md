# İklimin Şekillendirdiği Dünya — Technical GDD & Project Handoff (`CLAUDE_TECHNICAL_GDD.md`)

> **Purpose of this document:** Complete Game Design Document (GDD), Technical Architecture Reference, and Current Status Handoff for AI coding agents (Claude, etc.) and developers working inside `e:\Unity Projects\RTS-Game`.

---

## 1. High-Level Vision & Core Pillars

**İklimin Şekillendirdiği Dünya** is a **4-Player Open-Map Multiplayer Dynamic RTS** (Final Project) built in **Unity 6.3 (`6000.3.9f1`)** using **Netcode for GameObjects (NGO `2.1.1`)**.

### Core Design Pillars
1. **Open Terrain, Fixed Island Topology + Seeded Inner Resources (*Tek Harita, Dört Geometri*):**
   - Unlike *Northgard*'s locked parcel borders, movement and base placement are completely open like *Age of Empires*.
   - The **island's main topography (`520m x 460m`) is fixed and handcrafted** for balanced choke points and elevation tactics, while **resource node positions and yield multipliers (`0.9x–1.8x`) inside each zone are seeded/randomized** every match so scouting matters.
2. **Nomadic Base-Building & Progressive Rising Island Floods:**
   - Every faction is **nomadic**: **Town Halls**, **Nomad Yurts**, and **War Camps** can pack into wheeled **Caravans** (`Deployed ↔ Packing ↔ Mobile ↔ Unpacking`) and relocate across the island.
   - Each **Flood** crisis raises the island's baseline sea level permanently step-by-step (`Tier 0 → Tier 1 → Tier 2 → Tier 3`), progressively eating the outer shores, then the valleys/shallow fords, and pushing all 4 players toward the **Central Crown Citadel** for the ~20-minute climax.
3. **Dynamic World Geometry (*Senaryo C*), `N-1` Scarcity (*Senaryo A*), & Risk/Reward (*Senaryo B*):**
   - Paced across a **~20-minute match** with **Temperate** maneuver windows between major **Climate Crises** (**Kuraklık / Drought**, **Kış ve Don / Winter & Freeze**, **Sel / Rising Flood**, and **Sel Çekilmesi / 2x Fertile Valley Retreat**).
   - Signaled **45 seconds in advance** via a **Northgard-style Top Season Timeline Bar** + diegetic world shifts.
   - During crises, safe home production drops while `N-1` (`2–3` for 4 players) high-yield center contest zones boom to `2.0x`.
   - Mid-phase **Airdrop-style Sub-Events** (**Muffalo Migration**, **Frozen Caravan**, **High-Tide Driftwood**) pull armies out of bases to contest moving herds and supply caches.
4. **Workerless 3-Resource Economy & 6-Building Roster:**
   - Zero worker micro-management: units capture map resource nodes (`Kalkanlı / Vanguard` captures `1.6x` faster), and placing a **Resource Outpost** generates resources automatically.
5. **Infantry Line Tactics & Anti-Snowball Meta:**
   - Combat is **not** a pure stat-blob check: **Frontage width** at choke points (Stone Bridges, Shallow Fords, Mountain Passes), **Vanguard Shieldwalls**, **Ranger High-Ground Volleys**, **Raider Flanks**, and **exponential Army Upkeep brackets** keep matches competitive (`35.5%` Minute-6 leader win rate, `44.9%` underdog comeback rate).

---

## 2. Complete Game Systems Specification

### 2.1 Map Geography (`520m x 460m`, 17 Tactical Zones)
| Zone Group | Elevation | Gameplay Role & Climate Behavior |
| :--- | :--- | :--- |
| **Outer Shore Peninsulas** (`Zones 0–3`: NW, SW, NE, SE) | `Y = 1.0m` (`OuterCoast`) | **High Risk / High Early Boom:** Spawns exclusive `1.50x–1.80x` **Shipwreck Gold Caches**, **Coastal Fisheries**, and **Driftwood Coves**. Gives an explosive Minute 1–6 boom, **but permanently drowns at Flood Wave 1 (`Sea Tier 1 = 1.48m`)**, forcing caravan evacuation. |
| **Bridge-less Shallow River Fords** (`Zones 8–9`: North & South Fords) | `Y = 1.65m` (`LowlandValley` / Ford) | **Dynamic Chokepoint (`Width = 5`):** No bridge! Walkable river crossing in **Temperate** (`0.85x` wade speed + rich alluvial gold/fish). Turns into a `1.35x` fast sprint in **Drought** *but* suffers **`+35%` Cliff Ambush Damage** from overlooking Plateau Rangers. Freezes into an ice highway in **Winter**. **Completely submerges & drowns armies in Floods!** |
| **Mid-Lowland Valleys** (`Zones 4–7`: NW, SW, NE, SE) | `Y = 3.2m` (`LowlandValley`) | **Main `N-1` Contest Belt:** Houses **Oases** (`2x` in Drought) and **Coal Pits** (`2x` in Winter). Floods during surges, grants **`2.0x` Fertility Rush** during `FloodRetreat2x`, and permanently drowns at `Sea Tier 2` (`4.20m`). |
| **High Plateaus** (`Zones 10–13`: NW, SW, NE, SE) | `Y = 8.4m` (`HighPlateau`) | **Safe Highland Strongholds:** Surrounded by impassable `15–16m` steep Mountain Ridge walls. Accessible from Valleys only via **4 Carved Mountain Passes** (which **seal shut via Avalanches** in Winter!). Grants Rangers High-Ground range & damage. |
| **High Stone Choke Bridges** (`Zones 14–15`: North & South) | `Y = 8.55m` (`HighPlateau`) | **Flood Chokepoints (`Width = 4`):** Narrow arched stone bridges with split T-junction guardrails leading onto elevated Causeways. Stay dry during Flood Waves 1 & 2. |
| **Central Crown Citadel** (`Zone 16`: Center `(0,0)`) | `Y = 11.2m` (`CentralCrown`) | **Final Showdown Peak:** Connected by shallow lake fords (Temperate/Drought/Winter) and elevated North/South Stone Causeways (Flood). Never submerges, even in the final `Sea Tier 3` (`9.20m`) Great Flood. |

### 2.2 Climate Cycle (~20-Minute Match Pacing) & Sub-Events
- **Pacing:** `45s` `00 ScoutSetup` → alternating `92s` **Temperate** maneuver windows and `105s` **Major Crisis Waves** (`Drought` → `WinterFreeze` → `Flood` + `50s` `FloodRetreat2x`), targeting **`~20 minutes` (`1200s`)** per match.
- **Northgard Early Warning (`45s`):** Flashes on the top timeline bar 45 seconds before any non-Temperate crisis, allowing proactive **Outpost Salvage (`50%` refund)** and **Nomad Caravan Evacuation**.
- **Explicit Flood Submersion Rules ("When the Flood Eats You"):**
  - **Units in Floodwater (`IsFloodMired`):** Immediately suffer **`-55%` Move Speed**, **cannot attack (`0` DPS)**, take **`28 HP/s` drowning damage**, flash `<< DROWNING! >>`, and scramble toward `FindNearestDryHighground`.
  - **Static Buildings in Floodwater (`Outpost`, `Hearth`, `Watchtower`):** Shut down (`0x` yield) and sink/collapse (`85 HP/s`, `0%` refund if unsalvaged).
  - **Nomadic Buildings in Floodwater (`TownHall`, `NomadYurt`, `WarCamp`):** Take **`38 HP/s` hull damage** and emergency force-pack into a **`-40%` speed Waterlogged Caravan** (`<< FLOODED CARAVAN! >>`).
- **Sub-Events:**
  1. **Muffalo Migration:** Neutral herd spawns in a Valley and physically marches toward Central Crown; uncontested army presence harvests **burst Food + Gold + `35–40s` Upkeep Relief (`0.55x` upkeep)**.
  2. **Frozen Caravan (Winter):** Spawns on the frozen central lake/crown; grants **burst Gold/Coal + Timber**.
  3. **High-Tide Driftwood (Flood):** Washes onto North or South Stone Bridge; grants **burst Timber + Gold + `45s` faster Caravan Pack/Move speed (`1.25x`)**.

### 2.3 Economy (3 Resources) & 6-Building Roster
- **Resources:**
  1. **Food (`Erzak`):** Army upkeep + Vanguard/Ranger recruitment. Starved in Drought (`0.25x` inland farms, `0.70x` shore fisheries, `2.0x` Oases).
  2. **Timber (`Odun`):** All building construction + backup Hearth fuel (`0.65x` in Drought as forests thin).
  3. **Gold / Coal (`Altın / Kömür`):** Raider recruitment, Line Upgrades, and Winter Hearth fuel (`2.0x` at Coal Pits in Winter).
- **6 Buildings:**
  1. **Town Hall (`Ana Kamp`):** `2500 HP`, Nomadic Caravan, `+8` base Supply, primary unit crafting queue, home defense/repair aura.
  2. **Nomad Yurt (`Çadır / Ev`):** `35 Timber`, Nomadic Caravan bundle, `+5` Supply Cap (up to `36` max) + `-2.5%` local upkeep relief.
  3. **Resource Outpost (`Kaynak Kampı`):** `40 Timber / 10 Gold`, static auto-harvester built on captured `NetworkResourceNode`s; salvageable for `50%` refund before Floods.
  4. **War Camp (`Savaş Kampı`):** `20F / 65T / 25G`, max `2` per player, Nomadic Caravan, `+1` parallel unit queue + unlocks **Line Upgrades** (`80G / 35F / 35T`: *Shieldwall Brace*, *High-Ground Volley*, *Torch Raid*).
  5. **Hearth (`Ocak`):** `45T / 20G`, static warmth aura (`22m`); burns Coal/Timber in Winter to **negate the `-50%` Winter production freeze** and heals friendly units (`4.5 HP/s`).
  6. **Watchtower (`Gözcü Kulesi`):** `45T / 10G`, static defensive arrow tower (`17` bolt damage) for Stone Bridges and frozen flanks.

### 2.4 Units, Infantry Lines & Anti-Snowball Levers
- **Units:**
  - **Scout Rider (`Keşifçi`):** 1 spawned at match start per team (`15.5` speed, pennant flag + pulsing radar ring) for recon and node scouting.
  - **Kalkanlı (`Vanguard`):** `55F / 25T / 15G`, `1.0` Supply, `165 HP`, `1.6x` fastest capture. Forms **Shieldwall** when near friendly Vanguards (`24%–38%` frontal damage reduction), counters Raiders (`2.15x`), screens backline Rangers.
  - **Okçu (`Ranger`):** `40F / 30T / 20G`, `1.0` Supply, `86 HP`, ranged curved-arrow volleys. Gains **`+4.5m` range & `+32%` damage on High Ground**, melts Vanguards (`1.65x`), dies quickly (`2.25x`) to Raiders if unscreened.
  - **Akıncı (`Raider`):** `35F / 15T / 42G`, `1.25` Supply, `104 HP`, fast flanker. Shreds unscreened Rangers (`2.25x`) and deals **`2.15x` bonus damage to Buildings** (extra **`1.55x`** if hitting a Packing/Mobile Caravan!).
- **`InfantryFormationHelper`:** Group move orders automatically form **Row 1: Vanguards**, **Row 2: Rangers (`4.6m` behind)**, and **Left/Right Flank Wings: Raiders**.
- **Anti-Snowball Mechanics:**
  - **Tiered Upkeep:** `0–10 Supply = 1.0x`, `11–18 Supply = 1.82x`, `>18 Supply = 2.90x` (amplified in Winter without Hearth/Coal).
  - **Starvation (Non-Lethal):** At `0` Food, units suffer **`-22%` speed & `-22%` damage** rather than dying instantly, giving trailing players a counter-attack window.
  - **Leader `N-1` Tax & Coalition Focus:** Holding `2+` center contest nodes as match leader incurs maintenance overhead and increases AI anti-leader raid/contest priority.
  - **Underdog Nomad Resilience:** Players in 3rd/4th place get `0.70x` upkeep, `1.45x` faster Caravan pack/move speed, and `1.38x` base camp scavenger trickle.

### 2.5 Four AI Archetypes
1. **`Warlord`:** Settles on High Plateaus, prioritizes `Vanguard + Ranger` shieldwall lines + `ShieldwallBrace`, locks down Stone Bridges & chokes.
2. **`Outrider`:** Gambles on **Outer Shore Shipwrecks** (`1.65x` boom), rushes `TorchRaid` Raiders, hunts *Muffalo Migrations*, and raids enemy Caravans.
3. **`Highlander`:** Fortifies High Plateaus with Yurts, Hearths, and Watchtowers, dominates Drought with `HighGroundVolley` cliff Rangers, and rushes `2x` Flood Retreat valleys.
4. **`NomadKing`:** Exploits Outer Shore boom, salvages lowland outposts at `50%` on the `45s` Flood warning, migrates inward cleanly, and dynamically counter-builds the current Match Leader's unit RPS ratios.

---

## 3. Current Project Status ("Where We Are Right Now")

### Implemented & Verified Codebase
- **Technical Stack:** Unity `6000.3.9f1` (URP `17.3.0`), `com.unity.netcode.gameobjects` (`2.1.1`), `com.unity.ai.navigation` (`2.0.10`), `com.unity.inputsystem` (`1.18.0`), `UnityEngine.UI` (`2.0.0`).
- **Pure C# Headless Simulation & Monte Carlo Lab (`Assets/Scripts/Simulation/`):**
  - `SimTypes.cs`: Shared enums (`ResourceType`, `UnitType`, `BuildingType`, `ClimatePhase`, `SubEventType`, `AIArchetype`, `LineUpgradeFlags`) and `SimBalanceConfig`.
  - `IslandMapTopology.cs`: Deterministic 17-zone `520m x 460m` graph, climate passability rules, and seeded inner resource generator.
  - `MatchSimulator.cs`: Full tick-based match engine with economy, climate cycle, flood drowning, sub-events, and frontage-capped Infantry Line combat resolver.
  - `ArchetypeUtilityAI.cs` & `MonteCarloRunner.cs`: Validated across **1,000 simulated matches**:
    - **Avg Match Duration:** `20.3 min` (`1216s`)
    - **Snowball Index (Min-6 Leader Win %):** `35.5%` | **Underdog Comeback:** `44.9%`
    - **Unit Shares:** `49.6%` Vanguard, `25.9%` Ranger, `24.5%` Raider
    - **Archetype Win Rates:** `Warlord 28.7%`, `Highlander 27.2%`, `NomadKing 25.2%`, `Outrider 18.9%`
- **Real-Time NGO Multiplayer & 3D Graybox Gameplay (`Assets/Scripts/Gameplay/`):**
  - `RTSMatchManager.cs`: Server-authoritative NGO brain (`NetworkList<NetPlayerEconomyState>`, `NetworkVariable<NetClimateState>`, `[Rpc(SendTo.Server, RequireOwnership = false)]` commands, client hot-join slot assignment, and AI tick driver).
  - `IslandTerrainRuntime.cs`: Manages the `513x513` sculpted Unity `Terrain`, rising sea plane, river water draining, dynamic `NavMeshObstacle` Flood Gates & Winter Avalanches, and seasonal tree canopy tweens.
  - `NetworkUnit.cs`, `NetworkBuilding.cs`, `NetworkResourceNode.cs`, `NetworkSubEventActor.cs`: Server-driven `NavMeshAgent` units and wheeled Nomad Caravans, RPS + Shieldwall + High-Ground combat, Flood Mire/Drowning, and Shipwreck/Outpost visuals.
  - `TweenJuice.cs`, `TacticalVisualDirector.cs`, `WorldBillboardLabel.cs`: Elastic pop/shrink tweens, curved arrow projectiles, team-colored army/scout/caravan/Muffalo movement vector arcs, and crisp 3D camera-facing overhead unit/landmark labels.
  - `NorthgardHUD.cs`, `RTSPlayerController.cs`, `RTSCameraController.cs`: Resolution-scaled `1920x1080` uGUI Canvas HUD (Lobby, Northgard Season Timeline + `45s` Crisis Warning, 4-AI Spectator Broadcast Cards with live AI intent & camera jump buttons, Human Command Deck, and in-game Monte Carlo modal).
- **Procedural Scene & Prefab Builder (`Assets/Scripts/Editor/`):**
  - `GrayboxGameBuilderEditor.cs` (`Tools > RTS > 1. Build Complete Graybox Scene & NGO Prefabs`): Generates all 8 NGO prefabs in `Assets/Prefabs/Graybox/`, sculpts the matte 4-layer `TerrainData`, builds flush Stone Bridges with split T-junction parapets and point-to-point Crown Causeways, bakes `NavMeshSurface`, and runs `VerifyNavMeshConnectivity` (`NavMesh.CalculatePath` self-test).
  - `MonteCarloEditorWindow.cs` (`Tools > RTS > 2. Open Monte Carlo & AI Balance Window`).

---

## 4. Critical Engineering Conventions & Pitfalls to Avoid

1. **NEVER use C# `??` or `?.` on `UnityEngine.Object` types:**
   - `GetComponent<T>() ?? AddComponent<T>()` fails in Unity when an unattached wrapper has a null native pointer (`MissingComponentException`). Always write explicit `if (comp == null) comp = go.AddComponent<T>();`.
2. **Keep URP Terrain & World Materials 100% Matte:**
   - URP `Terrain/Lit` reads smoothness from the **Alpha channel** of `TerrainLayer.diffuseTexture`. Always keep diffuse texture pixel alpha `= 0.0f`, `layer.smoothness = 0f`, and enable `_SPECULARHIGHLIGHTS_OFF` + `_ENVIRONMENTREFLECTIONS_OFF` on materials to prevent blinding sun glare on top-down RTS cameras.
3. **NGO 2.1 Conventions:**
   - Use `[Rpc(SendTo.Server, RequireOwnership = false)]` (method suffix `Rpc`) and `[Rpc(SendTo.ClientsAndHost)]`.
   - Always override `public override void OnDestroy() { base.OnDestroy(); ... }` on `NetworkBehaviour` subclasses.
   - Keep `NavMeshAgent.enabled = true` **only on the Server (`IsServer`)**; clients interpolate smoothly from `SyncedPos` / `SyncedYaw`.
4. **Input System Only:**
   - Project uses `UnityEngine.InputSystem` (`Keyboard.current`, `Mouse.current`, `InputSystemUIInputModule`). Do not call legacy `UnityEngine.Input.*`.

---

## 5. Next Goals & Remaining Roadmap

1. **Level Design & Terrain Polish:**
   - Inspect live AI pathing across all 17 zones during 20-minute `4x` soak runs; refine cliff sculpting, coastal ramps, shallow ford silhouettes, and natural sightline blockers.
2. **Combat Micro, Squad Cohesion & Visual Feedback:**
   - Group movement speed matching (optional march-in-line formation lock so Raiders/Rangers don't outrun their Vanguard shieldwall before arriving), melee clash VFX, shieldwall lock indicators, and drowning splash particles.
3. **Multiplayer Session UX & Fog of War:**
   - Add Unity Relay / Lobby code support (or clean LAN/IP player-slot lobby with ready-up & faction color/archetype picker), minimap with Northgard crisis pings, and elevation-aware Fog of War (forests thinning in Drought expanding vision radius).
4. **Art Swap & Audio Pass:**
   - Swap procedural primitives inside `NGO_Unit`, `NGO_TownHall`, `NGO_NomadYurt`, `NGO_WarCamp`, `NGO_Hearth`, `NGO_Watchtower`, `NGO_ResourceNode`, and `NGO_SubEvent` with stylized 3D meshes/animations while keeping all NGO & `NavMeshAgent` root components intact.
