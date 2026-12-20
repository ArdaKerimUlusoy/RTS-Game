#if UNITY_EDITOR
using System.IO;
using UnityEditor;
using UnityEditor.Recorder;
using UnityEditor.Recorder.Encoder;
using UnityEditor.Recorder.Input;
using UnityEditor.SceneManagement;
using UnityEngine;
using RTS.Gameplay;

namespace RTS.EditorTools
{
    /// <summary>
    /// Tools > RTS > NOMARA Trailer Çekimi: enters Play Mode, lets NomaraTrailerDirector run the 4-bot showcase
    /// and records every cinematic shot as its own 1920x1080 / 30 fps MP4 (Unity Recorder) into
    /// &lt;project&gt;/Recordings/NOMARA/. Exits Play Mode by itself when the last shot is done.
    /// </summary>
    [InitializeOnLoad]
    public static class NomaraTrailerRecorder
    {
        private const string PendingKey = "NOMARA_TrailerPending";
        private const string ScenePath = "Assets/Scenes/SampleScene.unity";
        private static RecorderController s_controller;

        public static string OutputDir => Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Recordings", "NOMARA"));

        static NomaraTrailerRecorder()
        {
            EditorApplication.playModeStateChanged += OnPlayMode;
        }

        [MenuItem("Tools/RTS/NOMARA Trailer Çekimi (otomatik)")]
        public static void StartShoot()
        {
            if (EditorApplication.isPlaying) { Debug.LogWarning("[NOMARA Trailer] Önce Play Mode'dan çık."); return; }
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            if (EditorSceneManager.GetActiveScene().path != ScenePath)
                EditorSceneManager.OpenScene(ScenePath);
            Directory.CreateDirectory(OutputDir);
            SessionState.SetBool(PendingKey, true);
            EditorApplication.EnterPlaymode();
        }

        private static void OnPlayMode(PlayModeStateChange state)
        {
            if (state == PlayModeStateChange.EnteredPlayMode && SessionState.GetBool(PendingKey, false))
            {
                SessionState.SetBool(PendingKey, false);
                NomaraTrailerBridge.StartShot = BeginShot;
                NomaraTrailerBridge.StopShot = EndShot;
                NomaraTrailerBridge.Finished = () =>
                {
                    EndShot();
                    Debug.Log("[NOMARA Trailer] Bitti. Klasör: " + OutputDir);
                    EditorApplication.delayCall += () => EditorApplication.ExitPlaymode();
                };
                NomaraTrailerDirector.Launch();
            }
            else if (state == PlayModeStateChange.ExitingPlayMode)
            {
                EndShot();
                NomaraTrailerBridge.StartShot = null;
                NomaraTrailerBridge.StopShot = null;
                NomaraTrailerBridge.Finished = null;
            }
        }

        private static void BeginShot(string name)
        {
            EndShot();
            var settings = ScriptableObject.CreateInstance<RecorderControllerSettings>();
            var movie = ScriptableObject.CreateInstance<MovieRecorderSettings>();
            movie.name = "NOMARA_" + name;
            movie.Enabled = true;
            movie.EncoderSettings = new CoreEncoderSettings
            {
                Codec = CoreEncoderSettings.OutputCodec.MP4,
                EncodingQuality = CoreEncoderSettings.VideoEncodingQuality.High
            };
            movie.CaptureAudio = false;
            movie.ImageInputSettings = new GameViewInputSettings { OutputWidth = 1920, OutputHeight = 1080 };
            movie.OutputFile = Path.Combine(OutputDir, name).Replace('\\', '/');

            settings.AddRecorderSettings(movie);
            settings.SetRecordModeToManual();
            settings.FrameRate = NomaraTrailerDirector.Fps;
            settings.FrameRatePlayback = FrameRatePlayback.Constant;
            settings.CapFrameRate = true;

            s_controller = new RecorderController(settings);
            s_controller.PrepareRecording();
            s_controller.StartRecording();
        }

        private static void EndShot()
        {
            if (s_controller == null) return;
            if (s_controller.IsRecording()) s_controller.StopRecording();
            s_controller = null;
        }
    }
}
#endif
