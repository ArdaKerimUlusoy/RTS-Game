using System;
using Unity.Netcode;
using UnityEngine;
using RTS.Simulation;

namespace RTS.Gameplay
{
    public enum AIActionIntent
    {
        ScoutingIsland = 0,
        ExpandingNodes = 1,
        ContestingOasis = 2,
        ContestingWinterCoal = 3,
        HoldingBridgeChoke = 4,
        FertileValleyRush = 5,
        ChasingSubEvent = 6,
        EvacuatingFlood = 7,
        RaidingEnemyCamp = 8,
        PressuringLeader = 9,
        DefendingHome = 10,
        RegroupingLine = 11
    }

    public struct NetPlayerEconomyState : INetworkSerializable, IEquatable<NetPlayerEconomyState>
    {
        public int PlayerId;
        public bool IsAI;
        public int Archetype;
        public bool IsEliminated;
        public float Food;
        public float Timber;
        public float GoldCoal;
        public float CurrentSupply;
        public int SupplyCap;
        public float UpkeepMultiplier;
        public bool IsStarving;
        public int UpgradesMask;
        public float UpkeepReliefTimer;
        public float PackSpeedTimer;
        public int IntentCode;

        public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
        {
            serializer.SerializeValue(ref PlayerId);
            serializer.SerializeValue(ref IsAI);
            serializer.SerializeValue(ref Archetype);
            serializer.SerializeValue(ref IsEliminated);
            serializer.SerializeValue(ref Food);
            serializer.SerializeValue(ref Timber);
            serializer.SerializeValue(ref GoldCoal);
            serializer.SerializeValue(ref CurrentSupply);
            serializer.SerializeValue(ref SupplyCap);
            serializer.SerializeValue(ref UpkeepMultiplier);
            serializer.SerializeValue(ref IsStarving);
            serializer.SerializeValue(ref UpgradesMask);
            serializer.SerializeValue(ref UpkeepReliefTimer);
            serializer.SerializeValue(ref PackSpeedTimer);
            serializer.SerializeValue(ref IntentCode);
        }

        public bool Equals(NetPlayerEconomyState other)
        {
            return PlayerId == other.PlayerId &&
                   IsAI == other.IsAI &&
                   Archetype == other.Archetype &&
                   IsEliminated == other.IsEliminated &&
                   Mathf.Approximately(Food, other.Food) &&
                   Mathf.Approximately(Timber, other.Timber) &&
                   Mathf.Approximately(GoldCoal, other.GoldCoal) &&
                   Mathf.Approximately(CurrentSupply, other.CurrentSupply) &&
                   SupplyCap == other.SupplyCap &&
                   Mathf.Approximately(UpkeepMultiplier, other.UpkeepMultiplier) &&
                   IsStarving == other.IsStarving &&
                   UpgradesMask == other.UpgradesMask &&
                   IntentCode == other.IntentCode;
        }
    }

    public enum LobbySlotKind
    {
        Open = 0,    // empty, anyone can sit here
        Human = 1,   // a connected player
        AI = 2,      // a bot added by the host
        Closed = 3   // not used this match
    }

    /// <summary>One row of the AoE-style pre-game lobby (also kept during the match for names / kinds).</summary>
    public struct NetLobbySlot : INetworkSerializable, IEquatable<NetLobbySlot>
    {
        public int Kind;
        public ulong ClientId;
        public int Side;
        public int Archetype;
        public bool Ready;
        public Unity.Collections.FixedString32Bytes Name;

        public LobbySlotKind SlotKind => (LobbySlotKind)Kind;
        public bool IsOccupied => Kind == (int)LobbySlotKind.Human || Kind == (int)LobbySlotKind.AI;

        public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
        {
            serializer.SerializeValue(ref Kind);
            serializer.SerializeValue(ref ClientId);
            serializer.SerializeValue(ref Side);
            serializer.SerializeValue(ref Archetype);
            serializer.SerializeValue(ref Ready);
            serializer.SerializeValue(ref Name);
        }

        public bool Equals(NetLobbySlot other)
        {
            return Kind == other.Kind && ClientId == other.ClientId && Side == other.Side &&
                   Archetype == other.Archetype && Ready == other.Ready && Name.Equals(other.Name);
        }
    }

    public struct NetClimateState : INetworkSerializable, IEquatable<NetClimateState>
    {
        public int CurrentPhase;
        public int NextPhase;
        public float PhaseDuration;
        public float PhaseTimeRemaining;
        public bool EarlyWarningActive;
        public int PermanentWaterTier;
        public float TargetWaterHeight;
        public int ActiveSubEvent;
        public bool SubEventIsWarning;
        public float SubEventTimer;
        public Vector3 SubEventWorldPos;
        public int WinnerPlayerId;

        public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
        {
            serializer.SerializeValue(ref CurrentPhase);
            serializer.SerializeValue(ref NextPhase);
            serializer.SerializeValue(ref PhaseDuration);
            serializer.SerializeValue(ref PhaseTimeRemaining);
            serializer.SerializeValue(ref EarlyWarningActive);
            serializer.SerializeValue(ref PermanentWaterTier);
            serializer.SerializeValue(ref TargetWaterHeight);
            serializer.SerializeValue(ref ActiveSubEvent);
            serializer.SerializeValue(ref SubEventIsWarning);
            serializer.SerializeValue(ref SubEventTimer);
            serializer.SerializeValue(ref SubEventWorldPos);
            serializer.SerializeValue(ref WinnerPlayerId);
        }

        public bool Equals(NetClimateState other)
        {
            return CurrentPhase == other.CurrentPhase &&
                   NextPhase == other.NextPhase &&
                   Mathf.Approximately(PhaseTimeRemaining, other.PhaseTimeRemaining) &&
                   EarlyWarningActive == other.EarlyWarningActive &&
                   PermanentWaterTier == other.PermanentWaterTier &&
                   Mathf.Approximately(TargetWaterHeight, other.TargetWaterHeight) &&
                   ActiveSubEvent == other.ActiveSubEvent &&
                   SubEventIsWarning == other.SubEventIsWarning &&
                   Mathf.Approximately(SubEventTimer, other.SubEventTimer) &&
                   WinnerPlayerId == other.WinnerPlayerId;
        }
    }

    public static class RTSTeamColors
    {
        public static readonly Color[] PlayerColors =
        {
            new Color(0.22f, 0.62f, 0.98f), // Team 1: Azure Blue
            new Color(0.95f, 0.30f, 0.26f), // Team 2: Crimson Red
            new Color(0.24f, 0.84f, 0.46f), // Team 3: Emerald Green
            new Color(0.98f, 0.76f, 0.20f)  // Team 4: Amber Gold
        };

        public static Color GetColor(int playerId)
        {
            if (playerId < 0 || playerId >= PlayerColors.Length)
                return new Color(0.62f, 0.65f, 0.68f);
            return PlayerColors[playerId];
        }

        public static void ApplyColor(Renderer renderer, Color color)
        {
            if (renderer == null) return;
            MaterialPropertyBlock mpb = new MaterialPropertyBlock();
            renderer.GetPropertyBlock(mpb);
            mpb.SetColor("_BaseColor", color);
            mpb.SetColor("_Color", color);
            renderer.SetPropertyBlock(mpb);
        }

        public static string FormatIntentLabel(AIActionIntent intent)
        {
            switch (intent)
            {
                case AIActionIntent.ScoutingIsland: return "Scouting Terrain & Nodes";
                case AIActionIntent.ExpandingNodes: return "Capturing Resource Nodes";
                case AIActionIntent.ContestingOasis: return "Contesting 2x Oasis!";
                case AIActionIntent.ContestingWinterCoal: return "Contesting Winter Coal!";
                case AIActionIntent.HoldingBridgeChoke: return "Shieldwall on Bridge Choke";
                case AIActionIntent.FertileValleyRush: return "2x Valley Fertility Rush!";
                case AIActionIntent.ChasingSubEvent: return "Intercepting Sub-Event!";
                case AIActionIntent.EvacuatingFlood: return "Migrating Above Rising Tide!";
                case AIActionIntent.RaidingEnemyCamp: return "Raiding Enemy Caravan!";
                case AIActionIntent.PressuringLeader: return "Coalition Attack vs Leader";
                case AIActionIntent.DefendingHome: return "Defending Nomad Camp!";
                default: return "Forming Infantry Line";
            }
        }
    }
}
