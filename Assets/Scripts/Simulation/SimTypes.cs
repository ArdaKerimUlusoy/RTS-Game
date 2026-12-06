using System;
using System.Collections.Generic;

namespace RTS.Simulation
{
    public enum ResourceType
    {
        Food = 0,
        Timber = 1,
        GoldCoal = 2
    }

    public enum UnitType
    {
        Vanguard = 0, // Kalkanli: Frontline shieldwall, anti-Raider, fastest capture
        Ranger = 1,   // Okcu: Backline ranged DPS, high-ground bonus, anti-Vanguard
        Raider = 2    // Akinci: Fast flanker, anti-Ranger & anti-Building/TownHall
    }

    public enum BuildingType
    {
        TownHall = 0,        // Nomadic core hub
        NomadYurt = 1,       // +5 Supply Cap, packable bundle / cheap Timber rebuild
        ResourceOutpost = 2, // Workerless auto-harvester on resource nodes
        WarCamp = 3,         // Parallel crafting queue + Line Upgrades (max 2)
        Hearth = 4,          // Negates Winter freeze penalty in zone + heals units
        Watchtower = 5       // Vision + defensive arrow DPS at chokes/flanks
    }

    public enum TownHallState
    {
        Deployed = 0,
        Packing = 1,
        Mobile = 2,
        Unpacking = 3
    }

    public enum ClimatePhase
    {
        ScoutSetup = 0,
        Temperate = 1,
        Drought = 2,        // Kuraklik: Dry riverbed shortcut, Shallow Ford cliff ambush, Oases 2.0x
        WinterFreeze = 3,   // Kis ve Don: Avalanches close passes, frozen lake/fords open, Coal 2.0x
        Flood = 4,          // Sel: Drowns Shallow Fords & Shores/Valleys, mires units, forces Stone Bridges
        FloodRetreat2x = 5  // Sel Cekilmesi: Drained valley temporarily 2.0x before baseline rises
    }

    public enum SubEventType
    {
        None = 0,
        MuffaloMigration = 1,  // Herd moves toward center: burst Food + temporary upkeep buff
        FrozenCaravan = 2,     // Supply cache on frozen lake: burst Gold/Coal
        HighTideDriftwood = 3  // Washes onto Stone Bridges/Highlands: burst Timber + Gold + pack speed
    }

    public enum AIArchetype
    {
        Warlord = 0,    // Infantry Line & Choke-Point Master (Vanguard + Ranger shieldwalls)
        Outrider = 1,   // Greedy Shore Raider, Shallow Ford Flanker & Sub-Event Hunter
        Highlander = 2, // Safe Plateau Eco, Hearth/Watchtower Builder & Cliff Ambush Ranger
        NomadKing = 3   // Shore-to-Crown Migrator, Early Salvager & Counter-Comp Specialist
    }

    [Flags]
    public enum LineUpgradeFlags
    {
        None = 0,
        ShieldwallBrace = 1 << 0,
        HighGroundVolley = 1 << 1,
        TorchRaid = 1 << 2
    }

    public enum ZoneElevation
    {
        OuterCoast = 0,      // Rich 1.65x Shore Shipwrecks/Fisheries! Drowns permanently at Flood Wave 1
        LowlandValley = 1,   // Valleys & Bridge-less Shallow Fords! Drowns in Floods; permanently at Wave 2
        HighPlateau = 2,     // Safe until Final Great Flood Wave 3; Cliff High-Ground bonus
        CentralCrown = 3     // Final island citadel; never submerges
    }

    [Serializable]
    public struct ResourceBundle
    {
        public float Food;
        public float Timber;
        public float GoldCoal;

        public ResourceBundle(float food, float timber, float goldCoal)
        {
            Food = food;
            Timber = timber;
            GoldCoal = goldCoal;
        }

        public bool CanAfford(ResourceBundle cost)
        {
            return Food >= cost.Food && Timber >= cost.Timber && GoldCoal >= cost.GoldCoal;
        }

        public void Spend(ResourceBundle cost)
        {
            Food -= cost.Food;
            Timber -= cost.Timber;
            GoldCoal -= cost.GoldCoal;
        }

        public void Add(ResourceBundle gain)
        {
            Food += gain.Food;
            Timber += gain.Timber;
            GoldCoal += gain.GoldCoal;
        }

        public float TotalValue => Food + Timber * 1.1f + GoldCoal * 1.35f;
    }

    [Serializable]
    public class SimBalanceConfig
    {
        // ~20-Minute Match Pacing (Calm Temperate Windows + Major Crisis Waves, NOT constant spam!)
        public float ScoutDuration = 45f;
        public float TemperateDuration = 92f;
        public float CrisisDuration = 105f;
        public float FloodRetreatDuration = 50f;
        public float EarlyWarningLeadTime = 45f; // Northgard-style 45s warning bar
        public float MaxMatchDuration = 1320f;   // 22 min hard cap (~20.0 min typical match!)

        // Starting Economy & Supply
        public ResourceBundle StartingResources = new ResourceBundle(175f, 150f, 95f);
        public int BaseTownHallSupply = 8;
        public int YurtSupplyBonus = 5;
        public int MaxSupplyCap = 36;
        public int MaxWarCamps = 2;

        // Building Costs (Food, Timber, GoldCoal)
        public ResourceBundle YurtCost = new ResourceBundle(0f, 35f, 0f);
        public ResourceBundle OutpostCost = new ResourceBundle(0f, 40f, 10f);
        public ResourceBundle WarCampCost = new ResourceBundle(20f, 65f, 25f);
        public ResourceBundle HearthCost = new ResourceBundle(0f, 45f, 20f);
        public ResourceBundle WatchtowerCost = new ResourceBundle(0f, 65f, 55f);
        public int MaxWatchtowers = 3;
        public float WatchtowerMaxDistFromTH = 42f;
        public float WatchtowerMinSpacing = 18f;
        public float WatchtowerBuildTime = 10f;
        public ResourceBundle LineUpgradeCost = new ResourceBundle(35f, 35f, 80f);

        // Unit Costs & Stats
        public ResourceBundle VanguardCost = new ResourceBundle(55f, 25f, 15f);
        public ResourceBundle RangerCost = new ResourceBundle(40f, 30f, 20f);
        public ResourceBundle RaiderCost = new ResourceBundle(35f, 15f, 42f);

        public float VanguardTrainTime = 8.5f;
        public float RangerTrainTime = 7.5f;
        public float RaiderTrainTime = 7.0f;

        public float VanguardSupply = 1.0f;
        public float RangerSupply = 1.0f;
        public float RaiderSupply = 1.25f;

        public float VanguardHP = 165f;
        public float RangerHP = 86f;
        public float RaiderHP = 104f;

        public float VanguardDPS = 10.5f;
        public float RangerDPS = 14.2f;
        public float RaiderDPS = 12.8f;

        // Town Hall Durability & Nomadic Timings (sized for 20-minute deep RTS matches)
        public float TownHallMaxHP = 2500f;
        public float TownHallPackTime = 9.0f;
        public float TownHallMoveTimePerHop = 10.5f;
        public float TownHallUnpackTime = 7.0f;

        // Explicit Flood Submersion Penalties ("When the Flood Eats You")
        public float FloodUnitDrownDPS = 28f;           // Units caught in floodwater drown rapidly!
        public float FloodMireSpeedMultiplier = 0.45f;  // -55% move speed while wading out of floodwater!
        public float FloodTownHallDamagePerSec = 38f;   // Waterlogged Town Hall hull damage!
        public float FloodCaravanSpeedPenalty = 0.60f;  // Waterlogged Caravan crawls 40% slower!

        // Workerless Base Node Yields (per second)
        public float BaseFoodYield = 4.1f;
        public float BaseTimberYield = 3.6f;
        public float BaseGoldCoalYield = 3.5f;

        // Anti-Snowball Upkeep Brackets (Food per supply per second)
        public float BaseUpkeepPerSupply = 0.26f;
        public float Bracket1Supply = 10f;
        public float Bracket2Supply = 18f;
        public float Bracket2Multiplier = 1.82f;
        public float Bracket3Multiplier = 2.90f;

        // Anti-Snowball & Catch-Up Modifiers
        public float CenterNodeMaintenancePerSec = 1.90f;
        public float UnderdogUpkeepDiscount = 0.70f;
        public float UnderdogRelocateSpeedMult = 1.45f;
        public float StarvationCombatPenalty = 0.78f;
        public float DefenderHomeAuraBonus = 1.32f;
    }
}
