using UnityEngine;

namespace RTS.Gameplay
{
    /// <summary>
    /// Alliance table shared by every gameplay system (server + clients).
    /// A "team id" (0..3) is a player slot = map corner + colour. A "side" (0..3) is the alliance
    /// chosen in the lobby ("Takım 1..4"). Two slots on the same side never attack each other,
    /// don't steal each other's resource zones and win together.
    /// Synced through RTSMatchManager.SidesPacked (2 bits per slot).
    /// </summary>
    public static class TeamRelations
    {
        private static readonly int[] s_side = { 0, 1, 2, 3 };

        public static int Side(int team)
        {
            if (team < 0 || team > 3) return -1;
            return s_side[team];
        }

        public static bool AreEnemies(int a, int b)
        {
            if (a < 0 || b < 0 || a > 3 || b > 3 || a == b) return false;
            return s_side[a] != s_side[b];
        }

        /// <summary>Same slot, or same alliance. Neutral (-1) is never an ally.</summary>
        public static bool AreAllies(int a, int b)
        {
            if (a < 0 || b < 0 || a > 3 || b > 3) return false;
            return a == b || s_side[a] == s_side[b];
        }

        public static int Pack(int s0, int s1, int s2, int s3)
        {
            return (s0 & 3) | ((s1 & 3) << 2) | ((s2 & 3) << 4) | ((s3 & 3) << 6);
        }

        public static void ApplyPacked(int packed)
        {
            for (int i = 0; i < 4; i++) s_side[i] = (packed >> (i * 2)) & 3;
        }

        public static void ResetFreeForAll()
        {
            for (int i = 0; i < 4; i++) s_side[i] = i;
        }

        public static string SideName(int side) => $"Takım {side + 1}";

        public static string CornerName(int slot)
        {
            switch (slot)
            {
                case 0: return "Kuzeybatı";
                case 1: return "Güneybatı";
                case 2: return "Kuzeydoğu";
                default: return "Güneydoğu";
            }
        }

        public static string ColorName(int slot)
        {
            switch (slot)
            {
                case 0: return "Mavi";
                case 1: return "Kırmızı";
                case 2: return "Yeşil";
                default: return "Sarı";
            }
        }
    }

    /// <summary>
    /// AoE-style automatic start positions: allies start next to each other.
    ///   2 sides  → first side on the west corners (0,1), second side on the east corners (2,3)
    ///   1v1      → diagonal corners (0 and 3) for maximum distance
    ///   3+ sides → everyone keeps the slot they picked
    /// Used by the server when the match starts AND by the lobby UI to preview colours / corners.
    /// </summary>
    public static class LobbyLayout
    {
        /// <param name="occupied">true for slots holding a human or a bot</param>
        /// <param name="sides">chosen alliance per slot</param>
        /// <returns>final slot index for every lobby slot (-1 = unused)</returns>
        public static int[] ComputeStartSlots(bool[] occupied, int[] sides)
        {
            int[] result = { -1, -1, -1, -1 };
            int count = 0;
            int sideA = -1, sideB = -1;
            bool moreThanTwoSides = false;
            for (int i = 0; i < 4; i++)
            {
                if (!occupied[i]) continue;
                count++;
                int s = sides[i];
                if (sideA < 0 || s == sideA) sideA = s;
                else if (sideB < 0 || s == sideB) sideB = s;
                else moreThanTwoSides = true;
            }

            if (count == 0) return result;

            if (moreThanTwoSides || sideB < 0)
            {
                for (int i = 0; i < 4; i++) result[i] = occupied[i] ? i : -1;
                return result;
            }

            if (count == 2)
            {
                // 1v1 → opposite corners
                int[] diag = { 0, 3 };
                int k = 0;
                for (int i = 0; i < 4; i++) if (occupied[i]) result[i] = diag[k++];
                return result;
            }

            // Two alliances: A to the west, B to the east; spill over if one side has 3 members
            int[] west = { 0, 1 }, east = { 2, 3 };
            bool[] taken = new bool[4];
            int wi = 0, ei = 0;
            for (int i = 0; i < 4; i++)
            {
                if (!occupied[i]) continue;
                int target = -1;
                if (sides[i] == sideA && wi < 2) target = west[wi++];
                else if (sides[i] == sideB && ei < 2) target = east[ei++];
                if (target >= 0) { result[i] = target; taken[target] = true; }
            }
            for (int i = 0; i < 4; i++)
            {
                if (!occupied[i] || result[i] >= 0) continue;
                for (int t = 0; t < 4; t++) if (!taken[t]) { result[i] = t; taken[t] = true; break; }
            }
            return result;
        }
    }
}
