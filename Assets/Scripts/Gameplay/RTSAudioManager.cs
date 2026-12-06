using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using RTS.Simulation;

namespace RTS.Gameplay
{
    /// <summary>
    /// Self-bootstrapping RTS Audio Manager:
    /// - Smoothly crossfades orchestral music between Main Menu, Temperate Gameplay, and Climate Crises.
    /// - Plays rate-limited, pitch-varied SFX for UI clicks, unit commands, combat arrows/melee,
    ///   building placement, world events, and Muffalo/sub-event claims.
    /// </summary>
    public class RTSAudioManager : MonoBehaviour
    {
        public static RTSAudioManager Instance { get; private set; }

        [Range(0f, 1f)] public float MusicVolume = 0.28f;
        [Range(0f, 1f)] public float SfxVolume = 0.55f;

        private AudioSource _musicA;
        private AudioSource _musicB;
        private bool _usingA = true;
        private AudioClip _currentTrack;
        private float _crossfade = 1f;
        private const float CrossfadeSpeed = 0.45f;

        private AudioSource _sfxUi;
        private AudioSource _sfxWorld;

        private AudioClip _menuMusic, _gameplayMusic, _crisisMusic;
        private readonly Dictionary<string, AudioClip> _sfx = new Dictionary<string, AudioClip>();
        private readonly Dictionary<string, float> _lastPlayed = new Dictionary<string, float>();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void AutoBootstrap()
        {
            if (Instance != null) return;
            GameObject go = new GameObject("RTS_AudioManager");
            DontDestroyOnLoad(go);
            go.AddComponent<RTSAudioManager>();
        }

        private void Awake()
        {
            if (Instance != null && Instance != this)
            {
                Destroy(gameObject);
                return;
            }
            Instance = this;
            DontDestroyOnLoad(gameObject);

            _musicA = CreateSource("MusicA", loop: true);
            _musicB = CreateSource("MusicB", loop: true);
            _sfxUi = CreateSource("SfxUI", loop: false);
            _sfxWorld = CreateSource("SfxWorld", loop: false);

            MusicVolume = PlayerPrefs.GetFloat("rts_music_vol", 0.28f);
            SfxVolume = PlayerPrefs.GetFloat("rts_sfx_vol", 0.50f);

            LoadClips();

            UISkin.OnButtonClick += PlayUIClick;
            UISkin.OnButtonHover += PlayUIHover;
        }

        public void SetMusicVolume(float v)
        {
            MusicVolume = Mathf.Clamp01(v);
            PlayerPrefs.SetFloat("rts_music_vol", MusicVolume);
        }

        public void SetSfxVolume(float v)
        {
            SfxVolume = Mathf.Clamp01(v);
            PlayerPrefs.SetFloat("rts_sfx_vol", SfxVolume);
        }

        private void OnDestroy()
        {
            UISkin.OnButtonClick -= PlayUIClick;
            UISkin.OnButtonHover -= PlayUIHover;
            if (Instance == this) Instance = null;
        }

        private AudioSource CreateSource(string name, bool loop)
        {
            GameObject child = new GameObject(name);
            child.transform.SetParent(transform, false);
            AudioSource src = child.AddComponent<AudioSource>();
            src.loop = loop;
            src.playOnAwake = false;
            src.spatialBlend = 0f;
            return src;
        }

        private void LoadClips()
        {
            _menuMusic = Resources.Load<AudioClip>("Audio/Music/menu_theme");
            _gameplayMusic = Resources.Load<AudioClip>("Audio/Music/gameplay_theme");
            _crisisMusic = Resources.Load<AudioClip>("Audio/Music/battle_crisis");

            string[] sfxNames =
            {
                "ui_click", "ui_hover", "ui_error",
                "unit_select", "unit_move", "unit_attack",
                "bow_shoot", "melee_hit_1", "melee_hit_2", "melee_clash",
                "build_place", "build_thud", "building_hit",
                "claim_reward", "upgrade_done", "event_horn", "water_flood"
            };
            for (int i = 0; i < sfxNames.Length; i++)
            {
                AudioClip clip = Resources.Load<AudioClip>("Audio/SFX/" + sfxNames[i]);
                if (clip != null) _sfx[sfxNames[i]] = clip;
            }
        }

        private void Update()
        {
            UpdateMusicSelection();
            UpdateCrossfade();
        }

        private void UpdateMusicSelection()
        {
            bool inMatch = NetworkManager.Singleton != null && NetworkManager.Singleton.IsListening &&
                           RTSMatchManager.Instance != null && RTSMatchManager.Instance.IsSpawned &&
                           RTSMatchManager.Instance.MatchStarted.Value;

            AudioClip desired;
            if (!inMatch)
            {
                desired = _menuMusic;
            }
            else
            {
                ClimatePhase phase = RTSMatchManager.Instance.CurrentPhase;
                bool isCrisis = phase == ClimatePhase.Drought || phase == ClimatePhase.WinterFreeze || phase == ClimatePhase.Flood;
                desired = isCrisis && _crisisMusic != null ? _crisisMusic : _gameplayMusic;
            }

            if (desired == null || desired == _currentTrack) return;
            SwitchMusicTrack(desired);
        }

        private void SwitchMusicTrack(AudioClip nextClip)
        {
            _currentTrack = nextClip;
            _usingA = !_usingA;
            AudioSource incoming = _usingA ? _musicA : _musicB;
            incoming.clip = nextClip;
            incoming.volume = 0f;
            incoming.Play();
            _crossfade = 0f;
        }

        private void UpdateCrossfade()
        {
            if (_crossfade < 1f)
                _crossfade = Mathf.MoveTowards(_crossfade, 1f, Time.unscaledDeltaTime * CrossfadeSpeed);

            float targetVol = NorthgardHUD.IsPauseMenuOpen ? MusicVolume * 0.45f : MusicVolume;
            AudioSource active = _usingA ? _musicA : _musicB;
            AudioSource outgoing = _usingA ? _musicB : _musicA;

            if (active != null && active.isPlaying)
                active.volume = Mathf.Lerp(0f, targetVol, _crossfade);
            if (outgoing != null && outgoing.isPlaying)
            {
                outgoing.volume = Mathf.Lerp(targetVol, 0f, _crossfade);
                if (_crossfade >= 1f) outgoing.Stop();
            }
        }

        private void PlayClip(AudioSource src, string key, float volScale, float minInterval, float pitchJitter = 0.06f)
        {
            if (src == null || !_sfx.TryGetValue(key, out AudioClip clip) || clip == null) return;
            float now = Time.unscaledTime;
            if (_lastPlayed.TryGetValue(key, out float prev) && now - prev < minInterval) return;
            _lastPlayed[key] = now;

            src.pitch = 1f + Random.Range(-pitchJitter, pitchJitter);
            src.PlayOneShot(clip, SfxVolume * volScale);
        }

        // ---------------------------------------------------------------------
        // Public SFX API
        // ---------------------------------------------------------------------

        public void PlayUIClick() => PlayClip(_sfxUi, "ui_click", 0.38f, 0.05f, 0.03f);
        public void PlayUIHover() => PlayClip(_sfxUi, "ui_hover", 0.16f, 0.04f, 0.03f);
        public void PlayError() => PlayClip(_sfxUi, "ui_error", 0.65f, 0.18f, 0.03f);
        public void PlayUnitSelect() => PlayClip(_sfxUi, "unit_select", 0.45f, 0.12f, 0.08f);
        public void PlayMoveOrder() => PlayClip(_sfxUi, "unit_move", 0.52f, 0.12f, 0.08f);
        public void PlayAttackOrder() => PlayClip(_sfxUi, "unit_attack", 0.58f, 0.14f, 0.08f);
        public void PlayBuild() => PlayClip(_sfxWorld, "build_place", 0.72f, 0.15f, 0.07f);
        public void PlayArrow() => PlayClip(_sfxWorld, "bow_shoot", 0.28f, 0.11f, 0.12f);
        public void PlayMeleeHit()
        {
            string key = Random.value < 0.35f ? "melee_clash" : (Random.value < 0.5f ? "melee_hit_1" : "melee_hit_2");
            PlayClip(_sfxWorld, key, 0.30f, 0.12f, 0.14f);
        }
        public void PlayClaimReward() => PlayClip(_sfxUi, "claim_reward", 0.78f, 0.25f, 0.05f);
        public void PlayUpgradeDone() => PlayClip(_sfxUi, "upgrade_done", 0.78f, 0.25f, 0.04f);
        public void PlayEventHorn() => PlayClip(_sfxUi, "event_horn", 0.58f, 0.80f, 0.03f);
        public void PlayFlood() => PlayClip(_sfxWorld, "water_flood", 0.65f, 0.80f, 0.05f);
    }
}
