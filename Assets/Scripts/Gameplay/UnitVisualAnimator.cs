using UnityEngine;
using RTS.Simulation;

namespace RTS.Gameplay
{
    /// <summary>
    /// Client-side procedural animation for graybox NGO units (runs on host + clients, never touches gameplay):
    /// - Walk bob / sway for infantry, gallop rock for Raider & Scout steeds, idle breathing
    /// - Attack lunge + weapon swing (Kalkanli sword, Akinci sabre), Okcu bow recoil
    /// - Hit flinch + white hit-flash on team renderers
    /// - Team-coloured foot disc (team readable from max zoom) + glowing Shieldwall arc in front of walled Vanguards
    /// - Drowning wobble + periodic splashes while flood-mired
    /// Added automatically by NetworkUnit.OnNetworkSpawn; no prefab rebuild needed.
    /// </summary>
    public class UnitVisualAnimator : MonoBehaviour
    {
        private NetworkUnit _unit;
        private bool _bound;

        private readonly Transform[] _roots = new Transform[3];
        private readonly Vector3[] _basePos = new Vector3[3];
        private readonly Quaternion[] _baseRot = new Quaternion[3];

        private Transform _swordPivot;   // Vanguard
        private Transform _sabrePivot;   // Raider
        private Transform _bow;          // Ranger
        private Vector3 _bowBaseScale = Vector3.one;
        private Transform _cape;         // Raider / Scout
        private Quaternion _capeBase = Quaternion.identity;
        private UnitModelBuilder.Parts _riderParts;
        private bool _modelsBuilt;

        // KayKit skinned characters (Knight / Ranger / Barbarian / Rogue_Hooded) + Animator
        private bool _kayKit;
        private readonly Animator[] _kkAnim = new Animator[4];      // 0 Vanguard, 1 Ranger, 2 Raider, 3 Scout
        private readonly GameObject[] _kkModel = new GameObject[4];
        private int _kkActive = -1;
        private static readonly int HashSpeed = Animator.StringToHash("Speed");
        private static readonly int HashMoveMul = Animator.StringToHash("MoveMul");
        private static readonly int HashAttack = Animator.StringToHash("Attack");
        private static readonly int HashHit = Animator.StringToHash("Hit");

        // Floating role badge (team disc + white role icon) — readable from max zoom
        private Transform _badge;
        private Renderer _badgeBgR;
        private Renderer _badgeIconR;
        private int _badgeRoleKey = -1;
        private static Material s_badgeBgMat;
        private static readonly Material[] s_iconMats = new Material[4];

        private Transform _footDisc;
        private Renderer _footDiscR;
        private LineRenderer _wallArc;
        private const int WallArcPoints = 14;

        private Vector3 _lastPos;
        private float _speed;
        private float _phase;
        private float _idleSeed;

        private float _attackT = 99f;
        private const float AttackDur = 0.3f;
        private Vector3 _attackDir = Vector3.forward;

        private float _hitT = 99f;
        private const float HitDur = 0.22f;
        private Vector3 _hitDir = Vector3.back;
        private float _hitStrength = 1f;

        private float _flash;
        private bool _flashApplied;
        private float _wallFlash;
        private float _splashTimer;

        private Color _teamColor = Color.white;
        private MaterialPropertyBlock _mpb;

        private static readonly Quaternion SwordIdle = Quaternion.Euler(-25f, 18f, 0f);
        private static readonly Quaternion SwordWindup = Quaternion.Euler(-95f, 55f, 0f);
        private static readonly Quaternion SwordStrike = Quaternion.Euler(35f, -35f, 0f);
        private static readonly Quaternion SabreIdle = Quaternion.Euler(-40f, 25f, 0f);
        private static readonly Quaternion SabreWindup = Quaternion.Euler(-110f, 80f, 0f);
        private static readonly Quaternion SabreStrike = Quaternion.Euler(40f, -70f, 0f);

        public void Bind(NetworkUnit unit)
        {
            _unit = unit;
            _mpb = new MaterialPropertyBlock();
            _roots[0] = unit.VanguardVisual != null ? unit.VanguardVisual.transform : null;
            _roots[1] = unit.RangerVisual != null ? unit.RangerVisual.transform : null;
            _roots[2] = unit.RaiderVisual != null ? unit.RaiderVisual.transform : null;
            for (int i = 0; i < 3; i++)
            {
                if (_roots[i] == null) continue;
                _basePos[i] = _roots[i].localPosition;
                _baseRot[i] = _roots[i].localRotation;
            }

            BuildModels(unit);
            CreateBadge();

            CreateFootDisc();
            CreateWallArc();

            _lastPos = transform.position;
            _idleSeed = Random.Range(0f, 10f);
            _bound = true;
            OnVisualsRefreshed();
        }

        /// <summary>Replaces the graybox primitives with the readable role models (once per unit).</summary>
        private void BuildModels(NetworkUnit unit)
        {
            if (_modelsBuilt) return;
            _modelsBuilt = true;

            Material lit = null;
            if (unit.TeamRenderers != null)
                for (int i = 0; i < unit.TeamRenderers.Length && lit == null; i++)
                    if (unit.TeamRenderers[i] != null) lit = unit.TeamRenderers[i].sharedMaterial;
            UnitModelBuilder.SetMaterial(lit);

            System.Collections.Generic.List<Renderer> team = new System.Collections.Generic.List<Renderer>();

            KayKitArtLibrary lib = KayKitArtLibrary.Instance;
            if (lib != null && lib.HasCharacters)
            {
                BuildKayKitModels(unit, lib, team);
                FinishModels(unit, team);
                return;
            }

            if (_roots[0] != null)
            {
                UnitModelBuilder.HideOldPrimitives(_roots[0]);
                UnitModelBuilder.Parts v = UnitModelBuilder.BuildVanguard(_roots[0]);
                team.AddRange(v.TeamParts);
                _swordPivot = v.WeaponPivot;
                _swordPivot.localRotation = SwordIdle;
            }
            if (_roots[1] != null)
            {
                UnitModelBuilder.HideOldPrimitives(_roots[1]);
                UnitModelBuilder.Parts r = UnitModelBuilder.BuildRanger(_roots[1]);
                team.AddRange(r.TeamParts);
                _bow = r.Bow;
                _bowBaseScale = _bow.localScale;
            }
            if (_roots[2] != null)
            {
                UnitModelBuilder.HideOldPrimitives(_roots[2]);
                _riderParts = UnitModelBuilder.BuildRider(_roots[2]);
                team.AddRange(_riderParts.TeamParts);
                _sabrePivot = _riderParts.WeaponPivot;
                _sabrePivot.localRotation = SabreIdle;
                _cape = _riderParts.Cape;
                _capeBase = _cape.localRotation;
            }

            FinishModels(unit, team);
        }

        private void FinishModels(NetworkUnit unit, System.Collections.Generic.List<Renderer> team)
        {
            // Keep the scout pennant team-coloured
            if (unit.ScoutBeaconRoot != null)
            {
                Transform flag = unit.ScoutBeaconRoot.transform.Find("ScoutPennantFlag");
                if (flag != null && flag.GetComponent<Renderer>() != null) team.Add(flag.GetComponent<Renderer>());
            }
            unit.TeamRenderers = team.ToArray();

            // Make room above the taller models: health bar, then role badge, then text label
            if (unit.HealthBarFill != null && unit.HealthBarFill.parent != null)
                unit.HealthBarFill.parent.localPosition = new Vector3(0f, 3.05f + 2.35f * (UnitModelScale - 1f), 0f);
            if (unit.OverheadText != null)
                unit.OverheadText.transform.localPosition = new Vector3(0f, 4.3f + 2.35f * (UnitModelScale - 1f), 0f);
        }

        /// <summary>Visual size of the KayKit characters (1 = original 2.3 m). Gameplay sizes are unchanged.</summary>
        public static float UnitModelScale = 1.45f;

        /// <summary>KayKit Adventurers characters on each role root, with weapons in the hand slots and a team-tinted cape/shield.</summary>
        private void BuildKayKitModels(NetworkUnit unit, KayKitArtLibrary lib, System.Collections.Generic.List<Renderer> team)
        {
            _kayKit = true;
            if (_roots[0] != null)
                _kkModel[0] = SpawnCharacter(0, _roots[0], lib.Knight, lib.VanguardController, 2.35f, lib, team,
                    lib.Sword1H, lib.ShieldTeam, "Knight_Cape");
            if (_roots[1] != null)
                _kkModel[1] = SpawnCharacter(1, _roots[1], lib.Ranger, lib.RangerController, 2.3f, lib, team,
                    null, lib.Bow, "Ranger_Cape");
            if (_roots[2] != null)
            {
                _kkModel[2] = SpawnCharacter(2, _roots[2], lib.Barbarian, lib.RaiderController, 2.45f, lib, team,
                    lib.Axe1H, lib.ShieldRoundTeam, null);
                _kkModel[3] = SpawnCharacter(3, _roots[2], lib.RogueHooded, lib.ScoutController, 2.25f, lib, team,
                    lib.Dagger, lib.Dagger, "RogueHooded_Cape");
            }
            for (int i = 0; i < 3; i++)
                if (_roots[i] != null) KayKitSkin.HidePrimitives(_roots[i]);
        }

        private GameObject SpawnCharacter(int slot, Transform root, GameObject prefab, RuntimeAnimatorController ctrl, float height,
            KayKitArtLibrary lib, System.Collections.Generic.List<Renderer> team, GameObject rightHand, GameObject leftHand, string capeName)
        {
            if (prefab == null) return null;
            height *= UnitModelScale; // readable from the RTS camera height
            GameObject go = KayKitSkin.Spawn(prefab, root, Vector3.zero, 0f, height, KayKitSkin.Fit.Height, "KayKit_" + prefab.name);
            if (go == null) return null;

            // Make sure the character faces the unit's forward (+Z): toes point forward from the feet
            Transform foot = KayKitSkin.FindDeep(go.transform, "foot.l"), toes = KayKitSkin.FindDeep(go.transform, "toes.l");
            if (foot != null && toes != null)
            {
                Vector3 f = root.InverseTransformDirection(toes.position - foot.position);
                f.y = 0f;
                if (f.sqrMagnitude > 1e-6f)
                    go.transform.localRotation = Quaternion.Euler(0f, Vector3.SignedAngle(f, Vector3.forward, Vector3.up), 0f) * go.transform.localRotation;
            }

            System.Collections.Generic.List<Renderer> tint = new System.Collections.Generic.List<Renderer>();
            Renderer[] r = KayKitSkin.AttachToSlot(rightHand, go.transform, "handslot.r");
            Renderer[] l = KayKitSkin.AttachToSlot(leftHand, go.transform, "handslot.l");
            // Shields with a "_color" variant carry the team colour
            if (leftHand != null && (leftHand == lib.ShieldTeam || leftHand == lib.ShieldRoundTeam)) tint.AddRange(l);

            Transform cape = string.IsNullOrEmpty(capeName) ? null : KayKitSkin.FindDeep(go.transform, capeName);
            if (cape != null)
            {
                Renderer cr = cape.GetComponent<Renderer>();
                if (cr != null) tint.Add(cr);
            }
            KayKitSkin.UseTeamMaterial(tint, lib.TeamMaterial);
            team.AddRange(tint);

            Renderer[] all = go.GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < all.Length; i++)
            {
                all[i].receiveShadows = false;
                if (all[i] is SkinnedMeshRenderer smr) smr.updateWhenOffscreen = false;
            }

            Animator anim = go.GetComponent<Animator>();
            if (anim == null) anim = go.AddComponent<Animator>();
            anim.runtimeAnimatorController = ctrl;
            anim.applyRootMotion = false;
            anim.cullingMode = AnimatorCullingMode.CullUpdateTransforms;
            _kkAnim[slot] = anim;
            return go;
        }

        private int KayKitSlot()
        {
            if (_unit == null) return 0;
            if (_unit.IsScout.Value) return 3;
            return Mathf.Clamp((int)_unit.Role, 0, 2);
        }

        private void RefreshKayKitVariant()
        {
            if (!_kayKit) return;
            bool scout = _unit != null && _unit.IsScout.Value;
            if (_kkModel[2] != null) _kkModel[2].SetActive(!scout);
            if (_kkModel[3] != null) _kkModel[3].SetActive(scout);
            _kkActive = KayKitSlot();
        }

        private Animator ActiveKayKitAnimator()
        {
            if (!_kayKit) return null;
            int s = KayKitSlot();
            Animator a = _kkAnim[s];
            return a != null && a.isActiveAndEnabled ? a : null;
        }

        private void CreateBadge()
        {
            if (_badge != null) return;
            Shader sh = Shader.Find("Sprites/Default");
            if (sh == null) return;
            if (s_badgeBgMat == null)
                s_badgeBgMat = new Material(sh) { name = "Badge_Disc", mainTexture = UnitIconFactory.Disc() };

            GameObject root = new GameObject("RoleBadge");
            root.transform.SetParent(transform, false);
            root.transform.localPosition = new Vector3(0f, 3.65f + 2.35f * (UnitModelScale - 1f), 0f);
            _badge = root.transform;

            GameObject bg = GameObject.CreatePrimitive(PrimitiveType.Quad);
            bg.name = "BadgeBg";
            Collider c1 = bg.GetComponent<Collider>();
            if (c1 != null) Destroy(c1);
            bg.transform.SetParent(_badge, false);
            _badgeBgR = bg.GetComponent<Renderer>();
            _badgeBgR.sharedMaterial = s_badgeBgMat;
            _badgeBgR.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            _badgeBgR.receiveShadows = false;

            GameObject icon = GameObject.CreatePrimitive(PrimitiveType.Quad);
            icon.name = "BadgeIcon";
            Collider c2 = icon.GetComponent<Collider>();
            if (c2 != null) Destroy(c2);
            icon.transform.SetParent(_badge, false);
            icon.transform.localPosition = new Vector3(0f, 0f, -0.02f);
            icon.transform.localScale = new Vector3(0.66f, 0.66f, 1f);
            _badgeIconR = icon.GetComponent<Renderer>();
            _badgeIconR.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            _badgeIconR.receiveShadows = false;
        }

        private static Material IconMaterial(UnitType role, bool scout)
        {
            int key = scout ? 3 : Mathf.Clamp((int)role, 0, 2);
            if (s_iconMats[key] == null)
            {
                Shader sh = Shader.Find("Sprites/Default");
                if (sh == null) return null;
                s_iconMats[key] = new Material(sh) { name = "Badge_Icon_" + key, mainTexture = UnitIconFactory.Get(role, scout) };
            }
            return s_iconMats[key];
        }

        private static Transform CreatePivot(string pivotName, Transform parent, Vector3 localPos)
        {
            GameObject go = new GameObject(pivotName);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            return go.transform;
        }

        private static void CreateBlade(Transform parent, Vector3 localPos, Vector3 scale, Color col, Material mat)
        {
            GameObject go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = "Blade";
            Collider c = go.GetComponent<Collider>();
            if (c != null) Destroy(c);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            go.transform.localScale = scale;
            Renderer r = go.GetComponent<Renderer>();
            if (mat != null) r.sharedMaterial = mat;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            RTSTeamColors.ApplyColor(r, col);
        }

        private void CreateFootDisc()
        {
            if (_footDisc != null || BattleVFX.Instance == null) return;
            GameObject disc = GameObject.CreatePrimitive(PrimitiveType.Quad);
            disc.name = "TeamFootDisc";
            Collider c = disc.GetComponent<Collider>();
            if (c != null) Destroy(c);
            disc.transform.SetParent(transform, false);
            disc.transform.localPosition = new Vector3(0f, 0.22f, 0f);
            disc.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
            _footDiscR = disc.GetComponent<Renderer>();
            _footDiscR.sharedMaterial = BattleVFX.Instance.SoftDiscMaterial;
            _footDiscR.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            _footDiscR.receiveShadows = false;
            _footDisc = disc.transform;
        }

        private void CreateWallArc()
        {
            if (_wallArc != null || BattleVFX.Instance == null) return;
            GameObject go = new GameObject("ShieldwallArc");
            go.transform.SetParent(transform, false);
            _wallArc = go.AddComponent<LineRenderer>();
            _wallArc.sharedMaterial = BattleVFX.Instance.LineMaterial;
            _wallArc.useWorldSpace = false;
            _wallArc.positionCount = WallArcPoints;
            _wallArc.numCapVertices = 3;
            _wallArc.alignment = LineAlignment.TransformZ;
            _wallArc.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            _wallArc.receiveShadows = false;
            _wallArc.widthCurve = new AnimationCurve(new Keyframe(0f, 0.3f), new Keyframe(0.5f, 1f), new Keyframe(1f, 0.3f));
            // Lay the line flat on the ground (TransformZ alignment => face up), cleanly above unit rings
            go.transform.localPosition = new Vector3(0f, 0.36f, 0f);
            go.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
            for (int i = 0; i < WallArcPoints; i++)
            {
                float a = Mathf.Lerp(-58f, 58f, i / (float)(WallArcPoints - 1)) * Mathf.Deg2Rad;
                // In the rotated (x, y) plane: local y of the line == world forward of the unit
                _wallArc.SetPosition(i, new Vector3(Mathf.Sin(a) * 1.45f, Mathf.Cos(a) * 1.45f, 0f));
            }
            _wallArc.enabled = false;
        }

        public void OnVisualsRefreshed()
        {
            if (_unit == null) return;
            _teamColor = RTSTeamColors.GetColor(_unit.OwnerTeamId.Value);
            RefreshKayKitVariant();
            if (_unit.TeamRenderers != null && _kayKit)
                for (int i = 0; i < _unit.TeamRenderers.Length; i++)
                    if (_unit.TeamRenderers[i] != null) RTSTeamColors.ApplyColor(_unit.TeamRenderers[i], _teamColor);
            if (_footDiscR != null)
            {
                Color c = new Color(_teamColor.r, _teamColor.g, _teamColor.b, 0.6f);
                _mpb.Clear();
                _mpb.SetColor("_Color", c);
                _mpb.SetColor("_BaseColor", c);
                _footDiscR.SetPropertyBlock(_mpb);
                float d = ActiveIndex() == 2 && !_kayKit ? 2.8f : 2.0f;
                _footDisc.localScale = new Vector3(d, d, 1f);
            }
            _flashApplied = false;

            // Scout = white/grey horse, Akinci = brown horse
            if (_riderParts != null)
            {
                Color horse = _unit.IsScout.Value ? UnitModelBuilder.ScoutHorse : UnitModelBuilder.HorseBrown;
                for (int i = 0; i < _riderParts.HorseParts.Count; i++)
                    if (_riderParts.HorseParts[i] != null) RTSTeamColors.ApplyColor(_riderParts.HorseParts[i], horse);
            }

            if (_badgeBgR != null)
            {
                Color bc = Color.Lerp(_teamColor, Color.black, 0.15f);
                _mpb.Clear();
                _mpb.SetColor("_Color", bc);
                _mpb.SetColor("_BaseColor", bc);
                _badgeBgR.SetPropertyBlock(_mpb);

                int key = _unit.IsScout.Value ? 3 : (int)_unit.Role;
                if (key != _badgeRoleKey)
                {
                    _badgeRoleKey = key;
                    Material im = IconMaterial(_unit.Role, _unit.IsScout.Value);
                    if (im != null) _badgeIconR.sharedMaterial = im;
                }
            }
        }

        public void PlayAttack(Vector3 targetWorldPos)
        {
            Vector3 d = targetWorldPos - transform.position;
            d.y = 0f;
            _attackDir = d.sqrMagnitude > 0.001f ? d.normalized : transform.forward;
            _attackT = 0f;
            Animator a = ActiveKayKitAnimator();
            if (a != null) { a.ResetTrigger(HashHit); a.SetTrigger(HashAttack); }
        }

        public void PlayHit(Vector3 attackerPos, float strength, bool blocked)
        {
            Vector3 d = transform.position - attackerPos;
            d.y = 0f;
            _hitDir = d.sqrMagnitude > 0.001f ? d.normalized : -transform.forward;
            _hitStrength = blocked ? 0.45f : strength;
            _hitT = 0f;
            Animator a = ActiveKayKitAnimator();
            if (a != null && !blocked && _attackT >= AttackDur) a.SetTrigger(HashHit);
            if (blocked) _wallFlash = 1f;
            else _flash = 1f;
        }

        private int ActiveIndex()
        {
            if (_unit == null) return 0;
            if (_unit.IsScout.Value) return 2;
            return Mathf.Clamp((int)_unit.Role, 0, 2);
        }

        private void LateUpdate()
        {
            if (!_bound || _unit == null || !_unit.IsSpawned) return;
            float dt = Time.deltaTime;
            if (dt <= 0f) return;

            // --- Speed estimate (works for server-driven NavMeshAgent and client interpolation alike)
            Vector3 p = transform.position;
            Vector3 delta = p - _lastPos;
            delta.y = 0f;
            _lastPos = p;
            float inst = delta.magnitude / dt;
            if (inst > 60f) inst = 0f; // warp / teleport
            _speed = Mathf.Lerp(_speed, inst, 1f - Mathf.Exp(-10f * dt));
            float move = Mathf.Clamp01((_speed - 0.4f) / 2.5f);

            int idx = ActiveIndex();
            bool mount = idx == 2;
            _phase += _speed * dt * (mount ? 0.5f : 0.8f);
            float cyc = _phase * Mathf.PI * 2f;

            Vector3 pos = Vector3.zero;
            float pitch = 0f, roll = 0f;

            if (_kayKit)
            {
                // Skeletal animation does the walking: just drive the Animator
                if (_kkActive != KayKitSlot()) RefreshKayKitVariant();
                Animator ka = ActiveKayKitAnimator();
                if (ka != null)
                {
                    ka.SetFloat(HashSpeed, _speed, 0.08f, dt);
                    ka.SetFloat(HashMoveMul, Mathf.Clamp(_speed / 6.5f, 1f, 1.8f));
                }
            }
            else if (mount)
            {
                pos.y += Mathf.Abs(Mathf.Sin(cyc * 0.5f)) * 0.32f * move;
                pitch += Mathf.Sin(cyc) * 6f * move + 4f * move;
            }
            else
            {
                float step = Mathf.Sin(cyc * 0.5f);
                pos.y += Mathf.Abs(step) * 0.13f * move;
                roll += step * 4f * move;
                pitch += 5f * move;
            }
            // Idle breathing
            if (!_kayKit) pos.y += Mathf.Sin(Time.time * 2.1f + _idleSeed) * 0.025f * (1f - move);

            // --- Attack lunge / recoil
            float attackK = 0f;
            if (_attackT < AttackDur)
            {
                _attackT += dt;
                float a = Mathf.Clamp01(_attackT / AttackDur);
                attackK = Mathf.Sin(a * Mathf.PI);
                Vector3 localDir = transform.InverseTransformDirection(_attackDir);
                localDir.y = 0f;
                if (idx == 1)
                {
                    pos -= localDir * 0.22f * attackK;
                    if (_bow != null)
                        _bow.localScale = new Vector3(_bowBaseScale.x * (1f - 0.18f * attackK), _bowBaseScale.y, _bowBaseScale.z * (1f + 0.6f * attackK));
                }
                else
                {
                    pos += localDir * (mount ? 0.8f : 0.55f) * attackK * (_kayKit ? 0.5f : 1f);
                    if (!_kayKit) pitch += (mount ? 6f : 11f) * attackK;
                }
                UpdateWeaponSwing(idx, a);
            }
            else
            {
                if (_bow != null) _bow.localScale = _bowBaseScale;
                if (_swordPivot != null) _swordPivot.localRotation = Quaternion.Slerp(_swordPivot.localRotation, SwordIdle, 1f - Mathf.Exp(-12f * dt));
                if (_sabrePivot != null) _sabrePivot.localRotation = Quaternion.Slerp(_sabrePivot.localRotation, SabreIdle, 1f - Mathf.Exp(-12f * dt));
            }

            // --- Hit flinch
            if (_hitT < HitDur)
            {
                _hitT += dt;
                float h = Mathf.Clamp01(_hitT / HitDur);
                float k = Mathf.Sin(h * Mathf.PI) * _hitStrength;
                Vector3 localHit = transform.InverseTransformDirection(_hitDir);
                localHit.y = 0f;
                pos += localHit * 0.3f * k;
                pitch -= 9f * k;
            }

            // --- Drowning
            bool drowning = _unit.IsFloodMired.Value;
            if (drowning)
            {
                pos.y -= 0.55f + Mathf.Sin(Time.time * 5.2f + _idleSeed) * 0.12f;
                roll += Mathf.Sin(Time.time * 3.3f + _idleSeed) * 11f;
                _splashTimer -= dt;
                if (_splashTimer <= 0f)
                {
                    _splashTimer = Random.Range(0.35f, 0.6f);
                    if (BattleVFX.Instance != null) BattleVFX.Instance.PlaySplash(p, 0.6f);
                }
            }

            // --- Apply to the active visual, keep the others at rest
            for (int i = 0; i < 3; i++)
            {
                if (_roots[i] == null) continue;
                if (i == idx)
                {
                    _roots[i].localPosition = _basePos[i] + pos;
                    _roots[i].localRotation = _baseRot[i] * Quaternion.Euler(pitch, 0f, roll);
                }
                else
                {
                    _roots[i].localPosition = _basePos[i];
                    _roots[i].localRotation = _baseRot[i];
                }
            }

            if (_cape != null && idx == 2)
            {
                float flutter = Mathf.Sin(Time.time * (6f + 6f * move) + _idleSeed) * (4f + 8f * move);
                _cape.localRotation = _capeBase * Quaternion.Euler(30f * move + flutter, 0f, 0f);
            }

            UpdateBadge(drowning);
            UpdateHitFlash(dt);
            UpdateWallArc(dt, idx);

            if (_footDisc != null)
            {
                bool showDisc = !drowning;
                if (_footDisc.gameObject.activeSelf != showDisc) _footDisc.gameObject.SetActive(showDisc);
            }
        }

        private void UpdateBadge(bool drowning)
        {
            if (_badge == null) return;
            Camera cam = Camera.main;
            if (cam == null) return;
            float d = Vector3.Distance(cam.transform.position, _badge.position);
            // Grows with distance so the role is still readable at max zoom, but stays small up close
            float k = Mathf.Clamp(d / 55f, 1f, 2.6f);
            float s = 0.95f * k / Mathf.Max(0.01f, transform.lossyScale.x);
            _badge.localScale = new Vector3(s, s, s);
            _badge.localPosition = new Vector3(0f, 3.65f + (k - 1f) * 0.9f + (drowning ? -0.4f : 0f), 0f);
            _badge.rotation = cam.transform.rotation;
        }

        private void UpdateWeaponSwing(int idx, float a)
        {
            Transform pivot = idx == 0 ? _swordPivot : idx == 2 ? _sabrePivot : null;
            if (pivot == null) return;
            Quaternion idle = idx == 0 ? SwordIdle : SabreIdle;
            Quaternion windup = idx == 0 ? SwordWindup : SabreWindup;
            Quaternion strike = idx == 0 ? SwordStrike : SabreStrike;

            if (a < 0.3f)
                pivot.localRotation = Quaternion.Slerp(idle, windup, a / 0.3f);
            else if (a < 0.55f)
            {
                float s = (a - 0.3f) / 0.25f;
                s = 1f - (1f - s) * (1f - s);
                pivot.localRotation = Quaternion.Slerp(windup, strike, s);
            }
            else
                pivot.localRotation = Quaternion.Slerp(strike, idle, (a - 0.55f) / 0.45f);
        }

        private void UpdateHitFlash(float dt)
        {
            if (_unit.TeamRenderers == null) return;
            if (_flash > 0f)
            {
                _flash = Mathf.Max(0f, _flash - dt * 7f);
                Color c = Color.Lerp(_teamColor, Color.white, _flash * 0.85f);
                for (int i = 0; i < _unit.TeamRenderers.Length; i++)
                    if (_unit.TeamRenderers[i] != null) RTSTeamColors.ApplyColor(_unit.TeamRenderers[i], c);
                _flashApplied = true;
            }
            else if (_flashApplied)
            {
                for (int i = 0; i < _unit.TeamRenderers.Length; i++)
                    if (_unit.TeamRenderers[i] != null) RTSTeamColors.ApplyColor(_unit.TeamRenderers[i], _teamColor);
                _flashApplied = false;
            }
        }

        private void UpdateWallArc(float dt, int idx)
        {
            if (_wallArc == null) return;
            bool show = idx == 0 && !_unit.IsScout.Value && _unit.InShieldwallFormation.Value && !_unit.IsFloodMired.Value;
            if (_wallArc.enabled != show) _wallArc.enabled = show;
            if (!show) return;

            _wallFlash = Mathf.Max(0f, _wallFlash - dt * 4f);
            float pulse = 0.5f + 0.5f * Mathf.Sin(Time.time * 3.2f + _idleSeed);
            Color baseC = Color.Lerp(_teamColor, Color.white, 0.45f);
            Color c = Color.Lerp(baseC, new Color(0.75f, 0.92f, 1f), _wallFlash);
            c.a = 0.55f + 0.25f * pulse + 0.2f * _wallFlash;
            _wallArc.startColor = c;
            _wallArc.endColor = c;
            _wallArc.widthMultiplier = 0.2f + 0.05f * pulse + 0.18f * _wallFlash;
        }
    }
}
