using UnityEngine;
using RTS.Simulation;

namespace RTS.Gameplay
{
    /// <summary>
    /// Client-side (visual-only) KayKit skins for NGO buildings and resource nodes.
    /// The graybox primitives stay inside the prefab (hidden), so colliders, NavMesh agents, tweens and
    /// all gameplay code keep working exactly as before.
    /// </summary>
    public static class KayKitWorldSkins
    {
        private static void Discard(KayKitSkinMarker m)
        {
            // Detach first so a second refresh in the same frame never finds the dying skin
            m.gameObject.SetActive(false);
            m.transform.SetParent(null, false);
            Object.Destroy(m.gameObject);
        }

        // ------------------------------------------------------------------
        // BUILDINGS
        // ------------------------------------------------------------------
        private struct BuildingStyle
        {
            public float Width;   // target XZ footprint (m)
            public float MaxHeight;
        }

        private static BuildingStyle StyleFor(BuildingType t)
        {
            switch (t)
            {
                case BuildingType.TownHall: return new BuildingStyle { Width = 7.4f, MaxHeight = 13.5f };
                case BuildingType.NomadYurt: return new BuildingStyle { Width = 3.9f, MaxHeight = 5.0f };
                case BuildingType.WarCamp: return new BuildingStyle { Width = 5.4f, MaxHeight = 6.5f };
                case BuildingType.Hearth: return new BuildingStyle { Width = 4.0f, MaxHeight = 5.2f };
                case BuildingType.Watchtower: return new BuildingStyle { Width = 3.8f, MaxHeight = 8.6f };
                default: return new BuildingStyle { Width = 4.0f, MaxHeight = 6f };
            }
        }

        private static GameObject[] SetFor(KayKitArtLibrary lib, BuildingType t)
        {
            switch (t)
            {
                case BuildingType.TownHall: return lib.TownHall;
                case BuildingType.NomadYurt: return lib.NomadYurt;
                case BuildingType.WarCamp: return lib.WarCamp;
                case BuildingType.Hearth: return lib.Hearth;
                case BuildingType.Watchtower: return lib.Watchtower;
                default: return lib.NomadYurt;
            }
        }

        public static void ApplyBuilding(NetworkBuilding b)
        {
            if (b == null || b.DeployedVisualRoot == null) return;
            KayKitArtLibrary lib = KayKitArtLibrary.Instance;
            if (lib == null) return;

            int team = Mathf.Clamp(b.OwnerTeamId.Value, 0, 3);
            int key = (int)b.BType * 16 + team;
            Transform root = b.DeployedVisualRoot.transform;

            KayKitSkinMarker existing = root.GetComponentInChildren<KayKitSkinMarker>(true);
            if (existing != null && existing.Key == key) return;

            GameObject prefab = KayKitArtLibrary.ForTeam(SetFor(lib, b.BType), team);
            if (prefab == null) return;

            if (existing != null) Discard(existing);
            KayKitSkin.HidePrimitives(root);

            BuildingStyle st = StyleFor(b.BType);
            GameObject skin = KayKitSkin.Spawn(prefab, root, Vector3.zero, 180f, st.Width, KayKitSkin.Fit.Width);
            if (skin == null) return;
            KayKitSkinMarker m = skin.GetComponent<KayKitSkinMarker>();
            if (m.Height > st.MaxHeight)
            {
                float k = st.MaxHeight / m.Height;
                skin.transform.localScale *= k;
                m.Height *= k;
                m.Width *= k;
            }
            m.Key = key;

            // Lift health bar + label above the (taller) KayKit model
            float top = m.Height + 0.5f;
            if (b.HealthBarFill != null && b.HealthBarFill.parent != null)
            {
                Vector3 p = b.HealthBarFill.parent.localPosition;
                b.HealthBarFill.parent.localPosition = new Vector3(p.x, Mathf.Max(p.y, top), p.z);
            }
            if (b.OverheadText != null)
            {
                Vector3 p = b.OverheadText.transform.localPosition;
                b.OverheadText.transform.localPosition = new Vector3(p.x, Mathf.Max(p.y, top + 0.75f), p.z);
            }

            // Team banner on the packed caravan
            if (b.CaravanPackVisualRoot != null)
            {
                Transform cr = b.CaravanPackVisualRoot.transform;
                KayKitSkinMarker oldFlag = cr.GetComponentInChildren<KayKitSkinMarker>(true);
                if (oldFlag != null) Discard(oldFlag);
                GameObject flag = KayKitArtLibrary.ForTeam(lib.Flags, team);
                if (flag != null)
                {
                    GameObject f = KayKitSkin.Spawn(flag, cr, new Vector3(0f, 3.2f, -1.6f), 0f, 2.6f, KayKitSkin.Fit.Height, "KayKitCaravanFlag");
                    if (f != null) f.GetComponent<KayKitSkinMarker>().Key = key;
                }
            }
        }

        // ------------------------------------------------------------------
        // SUB-EVENTS (Muffalo herd, Frozen Caravan, High-Tide Driftwood)
        // ------------------------------------------------------------------
        public static void ApplySubEvent(NetworkSubEventActor a)
        {
            if (a == null) return;
            KayKitArtLibrary lib = KayKitArtLibrary.Instance;
            if (lib == null) return;

            int key = 200 + (int)a.Type;
            Transform root = a.transform;
            Transform old = root.Find("KayKitHerd");
            if (old != null)
            {
                KayKitSkinMarker om = old.GetComponent<KayKitSkinMarker>();
                if (om != null && om.Key == key) return;
                old.gameObject.SetActive(false);
                old.SetParent(null, false);
                Object.Destroy(old.gameObject);
            }

            GameObject herdGo = new GameObject("KayKitHerd");
            herdGo.transform.SetParent(root, false);
            KayKitSkinMarker hm = herdGo.AddComponent<KayKitSkinMarker>();
            hm.Key = key;
            Transform herd = herdGo.transform;
            var anims = new System.Collections.Generic.List<Animator>();

            if (a.Type == SubEventType.MuffaloMigration && lib.Muffalo != null)
            {
                // Alpha bull in front, the herd fanned out behind it
                Vector3[] pos = { new Vector3(0f, 0f, 0.5f), new Vector3(-3.2f, 0f, -2.4f), new Vector3(3.2f, 0f, -2.2f),
                                  new Vector3(-1.4f, 0f, -5.2f), new Vector3(1.8f, 0f, -5.6f) };
                float[] size = { 4.6f, 3.8f, 3.9f, 3.3f, 3.5f };
                for (int i = 0; i < pos.Length; i++)
                {
                    GameObject m = KayKitSkin.Spawn(lib.Muffalo, herd, pos[i], Random.Range(-12f, 12f), size[i], KayKitSkin.Fit.Width, "Muffalo_" + i);
                    if (m == null) continue;
                    // Face the head along +Z whatever axis the FBX was exported with (Head vs Tail1 bones)
                    Transform head = KayKitSkin.FindDeep(m.transform, "Head"), tail = KayKitSkin.FindDeep(m.transform, "Tail1");
                    if (head != null && tail != null)
                    {
                        Vector3 f = herd.InverseTransformDirection(head.position - tail.position);
                        f.y = 0f;
                        if (f.sqrMagnitude > 1e-6f)
                            m.transform.localRotation = Quaternion.Euler(0f, Vector3.SignedAngle(f, Vector3.forward, Vector3.up), 0f) * m.transform.localRotation;
                    }
                    Animator an = m.GetComponentInChildren<Animator>();
                    if (an == null) an = m.AddComponent<Animator>();
                    an.runtimeAnimatorController = lib.MuffaloController;
                    an.applyRootMotion = false;
                    an.cullingMode = AnimatorCullingMode.CullUpdateTransforms;
                    an.speed = Random.Range(0.88f, 1.12f); // desync the herd
                    anims.Add(an);
                }
            }
            else
            {
                GameObject[] props = a.Type == SubEventType.FrozenCaravan ? lib.CaravanProps : lib.DriftwoodProps;
                if (props != null)
                    for (int i = 0; i < props.Length; i++)
                    {
                        float ang = i * (360f / Mathf.Max(1, props.Length)) * Mathf.Deg2Rad;
                        Vector3 p = new Vector3(Mathf.Cos(ang) * 2.4f, 0f, Mathf.Sin(ang) * 2.4f);
                        GameObject g = KayKitSkin.Spawn(props[i], herd, p, Random.Range(0f, 360f), i == 0 ? 3.6f : 2.2f, KayKitSkin.Fit.Width, "SubEventProp_" + i);
                        if (g != null && a.Type == SubEventType.FrozenCaravan)
                        {
                            // frosty tint so the caravan reads as frozen
                            foreach (Renderer r in g.GetComponentsInChildren<Renderer>())
                                RTSTeamColors.ApplyColor(r, new Color(0.78f, 0.92f, 1.05f));
                        }
                    }
            }

            if (herd.childCount == 0) { Object.Destroy(herdGo); return; }

            // Hide the old capsule placeholders (keep the beacon ring)
            if (a.VisualRenderers != null)
                for (int i = 0; i < a.VisualRenderers.Length; i++)
                    if (a.VisualRenderers[i] != null) a.VisualRenderers[i].enabled = false;

            KayKitHerdAnimator drv = root.GetComponent<KayKitHerdAnimator>();
            if (drv == null) drv = root.gameObject.AddComponent<KayKitHerdAnimator>();
            drv.Herd = herd;
            drv.Animators = anims.ToArray();
        }

        // ------------------------------------------------------------------
        // RESOURCE NODES
        // ------------------------------------------------------------------
        public static void ApplyResourceNode(NetworkResourceNode n)
        {
            if (n == null) return;
            KayKitArtLibrary lib = KayKitArtLibrary.Instance;
            if (lib == null) return;

            SkinStatic(n.FoodVisualRoot, 1, lib.FoodField, 7.0f, lib.FoodProp, 1.6f);
            SkinStatic(n.TimberVisualRoot, 2, lib.TimberGrove, 7.5f, lib.TimberProp, 2.4f);
            SkinStatic(n.GoldCoalVisualRoot, 3, lib.GoldRock, 5.5f, lib.GoldProp, 2.0f);

            if (n.ShipwreckBonusRoot != null && lib.WreckProps != null && lib.WreckProps.Length > 0)
            {
                Transform wr = n.ShipwreckBonusRoot.transform;
                if (wr.GetComponentInChildren<KayKitSkinMarker>(true) == null)
                {
                    for (int i = 0; i < lib.WreckProps.Length; i++)
                    {
                        float a = i * 2.3f;
                        Vector3 p = new Vector3(Mathf.Cos(a) * 1.8f - 0.6f, 0f, Mathf.Sin(a) * 1.8f - 1.2f);
                        KayKitSkin.Spawn(lib.WreckProps[i], wr, p, i * 47f, 1.3f, KayKitSkin.Fit.Width, "KayKitWreckProp");
                    }
                }
            }

            ApplyOutpost(n, lib);
        }

        private static void SkinStatic(GameObject rootGo, int key, GameObject main, float mainWidth, GameObject prop, float propWidth)
        {
            if (rootGo == null || main == null) return;
            Transform root = rootGo.transform;
            KayKitSkinMarker existing = root.GetComponentInChildren<KayKitSkinMarker>(true);
            if (existing != null) return;
            KayKitSkin.HidePrimitives(root);
            GameObject skin = KayKitSkin.Spawn(main, root, Vector3.zero, Random.Range(0, 6) * 60f, mainWidth, KayKitSkin.Fit.Width);
            if (skin != null) skin.GetComponent<KayKitSkinMarker>().Key = key;
            if (prop != null)
            {
                GameObject p = KayKitSkin.Spawn(prop, root, new Vector3(2.6f, 0f, -2.2f), Random.Range(0f, 360f), propWidth, KayKitSkin.Fit.Width, "KayKitProp");
                if (p != null) p.GetComponent<KayKitSkinMarker>().Key = key;
            }
        }

        public static void ApplyOutpost(NetworkResourceNode n, KayKitArtLibrary lib)
        {
            if (n.OutpostVisualRoot == null) return;
            int owner = n.OwnerPlayerId.Value;
            if (owner < 0) return;
            int team = Mathf.Clamp(owner, 0, 3);
            int key = 100 + (int)n.Type * 16 + team;

            Transform root = n.OutpostVisualRoot.transform;
            KayKitSkinMarker existing = root.GetComponentInChildren<KayKitSkinMarker>(true);
            if (existing != null && existing.Key == key) return;

            GameObject[] set = n.Type == ResourceType.Food ? lib.OutpostFood : n.Type == ResourceType.Timber ? lib.OutpostTimber : lib.OutpostGold;
            GameObject prefab = KayKitArtLibrary.ForTeam(set, team);
            if (prefab == null) return;

            if (existing != null) Discard(existing);
            KayKitSkin.HidePrimitives(root);
            GameObject skin = KayKitSkin.Spawn(prefab, root, new Vector3(3.4f, 0f, 0f), 180f, 4.0f, KayKitSkin.Fit.Width);
            if (skin != null) skin.GetComponent<KayKitSkinMarker>().Key = key;
        }
    }
}
