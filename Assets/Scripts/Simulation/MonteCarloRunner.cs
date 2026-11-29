using System;
using System.Collections.Generic;
using System.Text;

namespace RTS.Simulation
{
    [Serializable]
    public class MonteCarloSummary
    {
        public int TotalMatches;
        public float AverageDurationSeconds;
        public float SnowballIndexPercent;
        public float UnderdogComebackPercent;
        public float AverageRelocationsPerMatch;
        public float AverageSubEventsPerMatch;
        public float AverageUnitsDrownedPerMatch;
        public float AverageFinalWaterTier;

        public float VanguardSharePercent;
        public float RangerSharePercent;
        public float RaiderSharePercent;

        public float[] ArchetypeWinRates = new float[4];

        public string FormatReport()
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("=== MONTE CARLO 20-MIN RTS BALANCE REPORT ===");
            sb.AppendLine($"Matches Simulated        : {TotalMatches}");
            sb.AppendLine($"Avg Match Duration       : {AverageDurationSeconds:F1}s ({AverageDurationSeconds / 60f:F1} min) [Target: ~19-21 min]");
            sb.AppendLine($"Snowball Index (Min-6 W%): {SnowballIndexPercent:F1}%  [Target: 35% - 55%]");
            sb.AppendLine($"Underdog Comeback (3rd/4): {UnderdogComebackPercent:F1}%");
            sb.AppendLine($"Avg Nomad Relocations    : {AverageRelocationsPerMatch:F2} / match");
            sb.AppendLine($"Avg Sub-Events Claimed   : {AverageSubEventsPerMatch:F2} / match");
            sb.AppendLine($"Avg Flood Drowned Units  : {AverageUnitsDrownedPerMatch:F2} / match");
            sb.AppendLine($"Avg Final Water Tier     : {AverageFinalWaterTier:F2} / 3.0");
            sb.AppendLine("--- Infantry Line Unit Shares ---");
            sb.AppendLine($"  Kalkanli (Vanguard)    : {VanguardSharePercent:F1}%");
            sb.AppendLine($"  Okcu     (Ranger)      : {RangerSharePercent:F1}%");
            sb.AppendLine($"  Akinci   (Raider)      : {RaiderSharePercent:F1}%");
            sb.AppendLine("--- AI Archetype Win Rates (Shore Risk vs Plateau Safe) ---");
            sb.AppendLine($"  Warlord    (Plateau/Choke): {ArchetypeWinRates[(int)AIArchetype.Warlord]:F1}%");
            sb.AppendLine($"  Outrider   (Shore/Raider) : {ArchetypeWinRates[(int)AIArchetype.Outrider]:F1}%");
            sb.AppendLine($"  Highlander (Plateau/Cliff): {ArchetypeWinRates[(int)AIArchetype.Highlander]:F1}%");
            sb.AppendLine($"  NomadKing  (Shore/Migrate): {ArchetypeWinRates[(int)AIArchetype.NomadKing]:F1}%");
            return sb.ToString();
        }
    }

    public static class MonteCarloRunner
    {
        public static MonteCarloSummary RunBatch(int matchCount, int baseSeed = 1337, SimBalanceConfig config = null, float simTickSeconds = 0.5f)
        {
            SimBalanceConfig cfg = config ?? new SimBalanceConfig();
            int[] archetypeWins = new int[4];
            int earlyLeaderWins = 0;
            int underdogComebacks = 0;
            double totalDuration = 0;
            long totalRelocs = 0;
            long totalSubs = 0;
            long totalDrowned = 0;
            long totalWaterTier = 0;
            long totalV = 0, totalR = 0, totalRd = 0;

            for (int m = 0; m < matchCount; m++)
            {
                int seed = baseSeed + m * 7919;
                AIArchetype[] lineup = new AIArchetype[4];
                for (int slot = 0; slot < 4; slot++)
                    lineup[slot] = (AIArchetype)((slot + m) % 4);

                MatchSimulator sim = new MatchSimulator(seed, lineup, cfg);
                ArchetypeUtilityAI[] ais = new ArchetypeUtilityAI[4];
                for (int slot = 0; slot < 4; slot++)
                    ais[slot] = new ArchetypeUtilityAI(lineup[slot], seed + slot * 101);

                int winnerId;
                while (!sim.IsMatchOver(out winnerId))
                {
                    sim.Step(simTickSeconds, ais);
                }

                MatchResult res = sim.BuildResult(seed, winnerId);
                archetypeWins[(int)res.WinnerArchetype]++;
                if (res.WinnerPlayerId == res.EarlyLeaderId)
                    earlyLeaderWins++;
                if (res.WinnerRankEarly >= 2)
                    underdogComebacks++;

                totalDuration += res.MatchDurationSeconds;
                totalRelocs += res.TotalRelocations;
                totalSubs += res.TotalSubEventsClaimed;
                totalDrowned += res.TotalUnitsDrowned;
                totalWaterTier += res.FinalWaterTier;
                totalV += res.TotalVanguards;
                totalR += res.TotalRangers;
                totalRd += res.TotalRaiders;
            }

            long totalUnits = Math.Max(1, totalV + totalR + totalRd);
            MonteCarloSummary summary = new MonteCarloSummary
            {
                TotalMatches = matchCount,
                AverageDurationSeconds = (float)(totalDuration / Math.Max(1, matchCount)),
                SnowballIndexPercent = 100f * earlyLeaderWins / Math.Max(1, matchCount),
                UnderdogComebackPercent = 100f * underdogComebacks / Math.Max(1, matchCount),
                AverageRelocationsPerMatch = (float)totalRelocs / Math.Max(1, matchCount),
                AverageSubEventsPerMatch = (float)totalSubs / Math.Max(1, matchCount),
                AverageUnitsDrownedPerMatch = (float)totalDrowned / Math.Max(1, matchCount),
                AverageFinalWaterTier = (float)totalWaterTier / Math.Max(1, matchCount),
                VanguardSharePercent = 100f * totalV / totalUnits,
                RangerSharePercent = 100f * totalR / totalUnits,
                RaiderSharePercent = 100f * totalRd / totalUnits
            };

            for (int i = 0; i < 4; i++)
                summary.ArchetypeWinRates[i] = 100f * archetypeWins[i] / Math.Max(1, matchCount);

            return summary;
        }
    }
}
