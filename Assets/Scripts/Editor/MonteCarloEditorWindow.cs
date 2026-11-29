#if UNITY_EDITOR
using UnityEditor;
using UnityEngine;
using RTS.Simulation;

namespace RTS.EditorTools
{
    /// <summary>
    /// Unity Editor Window for running Monte Carlo Economy, Combat & Anti-Snowball sweeps directly inside Unity.
    /// Open via: Tools -> RTS -> 2. Open Monte Carlo & AI Balance Window
    /// </summary>
    public class MonteCarloEditorWindow : EditorWindow
    {
        private int _matchCount = 500;
        private int _seed = 2026;
        private SimBalanceConfig _config = new SimBalanceConfig();
        private string _reportText = "Click 'Run Monte Carlo Batch' to simulate 4-player matches across Warlord, Outrider, Highlander, and NomadKing AIs.";
        private Vector2 _scroll;

        [MenuItem("Tools/RTS/2. Open Monte Carlo & AI Balance Window")]
        public static void Open()
        {
            var win = GetWindow<MonteCarloEditorWindow>("RTS Monte Carlo");
            win.minSize = new Vector2(480f, 520f);
            win.Show();
        }

        private void OnGUI()
        {
            EditorGUILayout.Space(8f);
            EditorGUILayout.LabelField("Nomadic Island RTS - Monte Carlo Balance Lab", EditorStyles.boldLabel);
            EditorGUILayout.HelpBox(
                "Simulates full 4-player matches with fixed island geometry, seeded resources, Drought/Winter/Flood cycles, Muffalo Migrations, Infantry Line frontage, and 4 AI Archetypes.",
                MessageType.Info);

            _matchCount = EditorGUILayout.IntSlider("Matches to Simulate", _matchCount, 50, 3000);
            _seed = EditorGUILayout.IntField("Base Random Seed", _seed);

            EditorGUILayout.Space(6f);
            EditorGUILayout.LabelField("Anti-Snowball & Economy Levers", EditorStyles.boldLabel);
            _config.BaseUpkeepPerSupply = EditorGUILayout.Slider("Base Upkeep / Supply", _config.BaseUpkeepPerSupply, 0.10f, 0.50f);
            _config.Bracket1Supply = EditorGUILayout.Slider("Supply Bracket 1 (1.0x)", _config.Bracket1Supply, 6f, 18f);
            _config.Bracket2Supply = EditorGUILayout.Slider("Supply Bracket 2 (Taxed)", _config.Bracket2Supply, 12f, 28f);
            _config.UnderdogUpkeepDiscount = EditorGUILayout.Slider("Underdog Upkeep Mult", _config.UnderdogUpkeepDiscount, 0.50f, 1.0f);
            _config.CenterNodeMaintenancePerSec = EditorGUILayout.Slider("Leader N-1 Node Tax/s", _config.CenterNodeMaintenancePerSec, 0f, 4f);

            EditorGUILayout.Space(8f);
            if (GUILayout.Button($"Run {_matchCount}-Match Monte Carlo Simulation", GUILayout.Height(36f)))
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                MonteCarloSummary summary = MonteCarloRunner.RunBatch(_matchCount, _seed, _config);
                sw.Stop();
                _reportText = summary.FormatReport() + $"\nCompleted in {sw.ElapsedMilliseconds} ms.";
            }

            EditorGUILayout.Space(8f);
            _scroll = EditorGUILayout.BeginScrollView(_scroll);
            EditorGUILayout.TextArea(_reportText, GUILayout.ExpandHeight(true));
            EditorGUILayout.EndScrollView();
        }
    }
}
#endif
