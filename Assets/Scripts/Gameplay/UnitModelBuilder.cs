using System.Collections.Generic;
using UnityEngine;
using RTS.Simulation;

namespace RTS.Gameplay
{
    /// <summary>
    /// Builds readable low-poly unit models at runtime inside the existing NGO_Unit visual roots
    /// (no prefab rebuild needed). Each role gets a distinct silhouette that reads from the RTS camera:
    ///   KALKANLI  – stocky armoured infantry, huge team-coloured tower shield with a white cross, crested helmet, sword
    ///   OKCU      – slim hooded archer in a long cloak, big curved bow, quiver full of arrows on the back
    ///   AKINCI    – mounted raider: brown horse, team saddle cloth + flowing cape, spiked helmet, long sabre
    ///   KESIFCI   – same rider on a white/grey horse (+ the existing pennant & radar ring)
    /// Plus UnitIconFactory: procedural role icons (shield / bow / double chevron / eye) used for the
    /// floating role badge above every unit and in the HUD legend.
    /// </summary>
    public static class UnitModelBuilder
    {
        public class Parts
        {
            public readonly List<Renderer> TeamParts = new List<Renderer>();
            public readonly List<Renderer> HorseParts = new List<Renderer>();
            public Transform WeaponPivot;
            public Transform Bow;
            public Transform Cape;
        }

        public static readonly Color Skin = new Color(0.93f, 0.76f, 0.6f);
        public static readonly Color Steel = new Color(0.78f, 0.81f, 0.86f);
        public static readonly Color DarkSteel = new Color(0.42f, 0.45f, 0.5f);
        public static readonly Color Leather = new Color(0.3f, 0.21f, 0.14f);
        public static readonly Color Wood = new Color(0.55f, 0.37f, 0.2f);
        public static readonly Color HorseBrown = new Color(0.4f, 0.26f, 0.15f);
        public static readonly Color HorseDark = new Color(0.16f, 0.11f, 0.08f);
        public static readonly Color ScoutHorse = new Color(0.9f, 0.89f, 0.85f);
        public static readonly Color White = new Color(0.97f, 0.97f, 0.95f);

        private static Material _lit;

        /// <summary>Hides the old graybox primitives of a visual root (they stay in the prefab, just not rendered).</summary>
        public static void HideOldPrimitives(Transform root)
        {
            Renderer[] old = root.GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < old.Length; i++) old[i].enabled = false;
        }

        public static void SetMaterial(Material lit) { if (lit != null) _lit = lit; }

        private static Renderer Part(string partName, PrimitiveType type, Transform parent, Vector3 pos, Vector3 scale, Vector3 euler,
                                     Color col, Parts parts, bool team = false, bool horse = false)
        {
            GameObject go = GameObject.CreatePrimitive(type);
            go.name = partName;
            Collider c = go.GetComponent<Collider>();
            if (c != null) Object.Destroy(c);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = pos;
            go.transform.localRotation = Quaternion.Euler(euler);
            go.transform.localScale = scale;
            Renderer r = go.GetComponent<Renderer>();
            if (_lit != null) r.sharedMaterial = _lit;
            r.receiveShadows = false;
            RTSTeamColors.ApplyColor(r, col);
            if (team) parts.TeamParts.Add(r);
            if (horse) parts.HorseParts.Add(r);
            return r;
        }

        private static Transform Group(string groupName, Transform parent, Vector3 pos)
        {
            GameObject g = new GameObject(groupName);
            g.transform.SetParent(parent, false);
            g.transform.localPosition = pos;
            return g.transform;
        }

        // =====================================================================
        // KALKANLI (Vanguard)
        // =====================================================================
        public static Parts BuildVanguard(Transform root)
        {
            Parts p = new Parts();
            Transform m = Group("Model_Kalkanli", root, Vector3.zero);
            m.localScale = Vector3.one * 1.1f;

            // Legs + boots
            Part("LegL", PrimitiveType.Capsule, m, new Vector3(-0.22f, 0.45f, 0f), new Vector3(0.3f, 0.45f, 0.3f), Vector3.zero, Leather, p);
            Part("LegR", PrimitiveType.Capsule, m, new Vector3(0.22f, 0.45f, 0f), new Vector3(0.3f, 0.45f, 0.3f), Vector3.zero, Leather, p);
            // Chain-mail body + team tabard
            Part("Mail", PrimitiveType.Cube, m, new Vector3(0f, 1.22f, 0f), new Vector3(0.92f, 0.85f, 0.6f), Vector3.zero, DarkSteel, p);
            Part("Tabard", PrimitiveType.Cube, m, new Vector3(0f, 1.15f, 0.04f), new Vector3(0.78f, 0.95f, 0.58f), Vector3.zero, Color.white, p, team: true);
            Part("Belt", PrimitiveType.Cube, m, new Vector3(0f, 0.86f, 0.02f), new Vector3(0.86f, 0.12f, 0.64f), Vector3.zero, Leather, p);
            // Big round pauldrons = "heavy" silhouette from above
            Part("PauldronL", PrimitiveType.Sphere, m, new Vector3(-0.56f, 1.6f, 0f), new Vector3(0.5f, 0.4f, 0.5f), Vector3.zero, Steel, p);
            Part("PauldronR", PrimitiveType.Sphere, m, new Vector3(0.56f, 1.6f, 0f), new Vector3(0.5f, 0.4f, 0.5f), Vector3.zero, Steel, p);
            // Head + helmet + team crest
            Part("Head", PrimitiveType.Sphere, m, new Vector3(0f, 1.98f, 0.02f), new Vector3(0.4f, 0.42f, 0.4f), Vector3.zero, Skin, p);
            Part("Helmet", PrimitiveType.Sphere, m, new Vector3(0f, 2.08f, 0f), new Vector3(0.5f, 0.42f, 0.5f), Vector3.zero, Steel, p);
            Part("Nasal", PrimitiveType.Cube, m, new Vector3(0f, 1.98f, 0.24f), new Vector3(0.07f, 0.22f, 0.05f), Vector3.zero, Steel, p);
            Part("Crest", PrimitiveType.Cube, m, new Vector3(0f, 2.35f, -0.04f), new Vector3(0.1f, 0.24f, 0.62f), Vector3.zero, Color.white, p, team: true);

            // Tower shield: biggest shape on the unit, tilted back so the top-down camera sees its face
            Transform shield = Group("Shield", m, new Vector3(-0.08f, 1.15f, 0.62f));
            shield.localRotation = Quaternion.Euler(-14f, 0f, 0f);
            Part("ShieldRim", PrimitiveType.Cube, shield, new Vector3(0f, 0f, -0.03f), new Vector3(1.34f, 1.62f, 0.1f), Vector3.zero, Steel, p);
            Part("ShieldFace", PrimitiveType.Cube, shield, new Vector3(0f, 0f, 0.02f), new Vector3(1.2f, 1.48f, 0.1f), Vector3.zero, Color.white, p, team: true);
            Part("BandTop", PrimitiveType.Cube, shield, new Vector3(0f, 0.5f, 0.075f), new Vector3(1.04f, 0.14f, 0.02f), Vector3.zero, White, p);
            Part("BandBottom", PrimitiveType.Cube, shield, new Vector3(0f, -0.5f, 0.075f), new Vector3(1.04f, 0.14f, 0.02f), Vector3.zero, White, p);
            Part("BossRing", PrimitiveType.Cylinder, shield, new Vector3(0f, 0f, 0.08f), new Vector3(0.52f, 0.02f, 0.52f), new Vector3(90f, 0f, 0f), White, p);
            Part("Boss", PrimitiveType.Sphere, shield, new Vector3(0f, 0f, 0.1f), new Vector3(0.34f, 0.34f, 0.22f), Vector3.zero, Steel, p);

            // Sword arm
            Transform sword = Group("SwordPivot", m, new Vector3(0.66f, 1.4f, 0.12f));
            Part("Blade", PrimitiveType.Cube, sword, new Vector3(0f, 0f, 0.55f), new Vector3(0.1f, 0.05f, 0.95f), Vector3.zero, Steel, p);
            Part("Guard", PrimitiveType.Cube, sword, new Vector3(0f, 0f, 0.06f), new Vector3(0.34f, 0.07f, 0.07f), Vector3.zero, DarkSteel, p);
            Part("Grip", PrimitiveType.Cube, sword, new Vector3(0f, 0f, -0.1f), new Vector3(0.07f, 0.07f, 0.24f), Vector3.zero, Leather, p);
            p.WeaponPivot = sword;
            return p;
        }

        // =====================================================================
        // OKCU (Ranger)
        // =====================================================================
        public static Parts BuildRanger(Transform root)
        {
            Parts p = new Parts();
            Transform m = Group("Model_Okcu", root, Vector3.zero);

            Part("LegL", PrimitiveType.Capsule, m, new Vector3(-0.16f, 0.42f, 0f), new Vector3(0.22f, 0.42f, 0.22f), Vector3.zero, Leather, p);
            Part("LegR", PrimitiveType.Capsule, m, new Vector3(0.16f, 0.42f, 0f), new Vector3(0.22f, 0.42f, 0.22f), Vector3.zero, Leather, p);
            // Long team cloak (narrow top, wide skirt) = slim triangle silhouette, clearly not a Kalkanli
            Part("CloakSkirt", PrimitiveType.Cylinder, m, new Vector3(0f, 0.72f, -0.04f), new Vector3(0.78f, 0.36f, 0.7f), Vector3.zero, Color.white, p, team: true);
            Part("CloakBody", PrimitiveType.Cylinder, m, new Vector3(0f, 1.28f, -0.02f), new Vector3(0.56f, 0.42f, 0.5f), Vector3.zero, Color.white, p, team: true);
            Part("Vest", PrimitiveType.Cube, m, new Vector3(0f, 1.3f, 0.12f), new Vector3(0.34f, 0.6f, 0.3f), Vector3.zero, Leather, p);
            // Hood with pointed tip
            Part("Head", PrimitiveType.Sphere, m, new Vector3(0f, 1.9f, 0.04f), new Vector3(0.34f, 0.36f, 0.34f), Vector3.zero, Skin, p);
            Part("Hood", PrimitiveType.Sphere, m, new Vector3(0f, 1.96f, -0.04f), new Vector3(0.46f, 0.46f, 0.46f), Vector3.zero, Color.white, p, team: true);
            Part("HoodTip", PrimitiveType.Cube, m, new Vector3(0f, 2.12f, -0.26f), new Vector3(0.16f, 0.16f, 0.36f), new Vector3(-35f, 0f, 45f), Color.white, p, team: true);

            // Quiver with fletched arrows on the back
            Transform quiver = Group("Quiver", m, new Vector3(0.18f, 1.45f, -0.32f));
            quiver.localRotation = Quaternion.Euler(-18f, 0f, -14f);
            Part("QuiverTube", PrimitiveType.Cylinder, quiver, Vector3.zero, new Vector3(0.24f, 0.36f, 0.24f), Vector3.zero, Leather, p);
            for (int i = 0; i < 3; i++)
            {
                float x = (i - 1) * 0.07f;
                Part("Shaft" + i, PrimitiveType.Cube, quiver, new Vector3(x, 0.45f, 0f), new Vector3(0.03f, 0.3f, 0.03f), Vector3.zero, Wood, p);
                Part("Fletch" + i, PrimitiveType.Cube, quiver, new Vector3(x, 0.62f, 0f), new Vector3(0.09f, 0.14f, 0.02f), Vector3.zero, White, p);
            }

            // Big curved bow held at the left side: chain of segments + string
            Transform bow = Group("Bow", m, new Vector3(-0.48f, 1.3f, 0.32f));
            const int segs = 9;
            const float radius = 0.95f;
            const float span = 68f;
            for (int i = 0; i < segs; i++)
            {
                float t = Mathf.Lerp(-span, span, i / (float)(segs - 1));
                float rad = t * Mathf.Deg2Rad;
                Vector3 pos = new Vector3(0f, Mathf.Sin(rad) * radius, (Mathf.Cos(rad) - Mathf.Cos(span * Mathf.Deg2Rad)) * radius * 0.55f);
                Part("BowSeg" + i, PrimitiveType.Cube, bow, pos, new Vector3(0.08f, 0.26f, 0.08f), new Vector3(-t * 0.55f, 0f, 0f), Wood, p);
            }
            float tipY = Mathf.Sin(span * Mathf.Deg2Rad) * radius;
            Part("BowString", PrimitiveType.Cube, bow, new Vector3(0f, 0f, -0.02f), new Vector3(0.02f, tipY * 2f, 0.02f), Vector3.zero, White, p);
            Part("NockedArrow", PrimitiveType.Cube, bow, new Vector3(0.05f, 0f, 0.25f), new Vector3(0.03f, 0.03f, 0.75f), Vector3.zero, Wood, p);
            p.Bow = bow;
            return p;
        }

        // =====================================================================
        // AKINCI (Raider) / KESIFCI (Scout) – mounted
        // =====================================================================
        public static Parts BuildRider(Transform root)
        {
            Parts p = new Parts();
            Transform m = Group("Model_Atli", root, Vector3.zero);
            m.localScale = Vector3.one * 1.08f;

            // Horse
            Part("HorseBody", PrimitiveType.Cube, m, new Vector3(0f, 1.05f, -0.05f), new Vector3(0.72f, 0.72f, 1.85f), Vector3.zero, HorseBrown, p, horse: true);
            Part("HorseChest", PrimitiveType.Sphere, m, new Vector3(0f, 1.08f, 0.8f), new Vector3(0.74f, 0.78f, 0.6f), Vector3.zero, HorseBrown, p, horse: true);
            Part("HorseRump", PrimitiveType.Sphere, m, new Vector3(0f, 1.1f, -0.85f), new Vector3(0.76f, 0.78f, 0.66f), Vector3.zero, HorseBrown, p, horse: true);
            Part("HorseNeck", PrimitiveType.Cube, m, new Vector3(0f, 1.58f, 1.0f), new Vector3(0.4f, 0.85f, 0.42f), new Vector3(-32f, 0f, 0f), HorseBrown, p, horse: true);
            Part("HorseHead", PrimitiveType.Cube, m, new Vector3(0f, 1.98f, 1.42f), new Vector3(0.34f, 0.36f, 0.72f), new Vector3(24f, 0f, 0f), HorseBrown, p, horse: true);
            Part("EarL", PrimitiveType.Cube, m, new Vector3(-0.1f, 2.22f, 1.18f), new Vector3(0.07f, 0.18f, 0.07f), Vector3.zero, HorseBrown, p, horse: true);
            Part("EarR", PrimitiveType.Cube, m, new Vector3(0.1f, 2.22f, 1.18f), new Vector3(0.07f, 0.18f, 0.07f), Vector3.zero, HorseBrown, p, horse: true);
            Part("Mane", PrimitiveType.Cube, m, new Vector3(0f, 1.82f, 0.92f), new Vector3(0.1f, 0.7f, 0.3f), new Vector3(-32f, 0f, 0f), HorseDark, p);
            Part("Tail", PrimitiveType.Cube, m, new Vector3(0f, 0.98f, -1.22f), new Vector3(0.16f, 0.72f, 0.16f), new Vector3(28f, 0f, 0f), HorseDark, p);
            for (int i = 0; i < 4; i++)
            {
                float x = (i % 2 == 0) ? -0.24f : 0.24f;
                float z = (i < 2) ? 0.7f : -0.72f;
                Part("Leg" + i, PrimitiveType.Cube, m, new Vector3(x, 0.38f, z), new Vector3(0.18f, 0.78f, 0.2f), Vector3.zero, HorseBrown, p, horse: true);
                Part("Hoof" + i, PrimitiveType.Cube, m, new Vector3(x, 0.05f, z), new Vector3(0.2f, 0.1f, 0.22f), Vector3.zero, HorseDark, p);
            }
            // Team saddle cloth hanging over both flanks = team colour readable from above
            Part("SaddleCloth", PrimitiveType.Cube, m, new Vector3(0f, 1.36f, -0.1f), new Vector3(0.86f, 0.1f, 0.95f), Vector3.zero, Color.white, p, team: true);
            Part("ClothL", PrimitiveType.Cube, m, new Vector3(-0.42f, 1.12f, -0.1f), new Vector3(0.04f, 0.5f, 0.9f), Vector3.zero, Color.white, p, team: true);
            Part("ClothR", PrimitiveType.Cube, m, new Vector3(0.42f, 1.12f, -0.1f), new Vector3(0.04f, 0.5f, 0.9f), Vector3.zero, Color.white, p, team: true);

            // Rider
            Part("RiderLegL", PrimitiveType.Cube, m, new Vector3(-0.4f, 1.3f, 0.05f), new Vector3(0.16f, 0.5f, 0.2f), Vector3.zero, Leather, p);
            Part("RiderLegR", PrimitiveType.Cube, m, new Vector3(0.4f, 1.3f, 0.05f), new Vector3(0.16f, 0.5f, 0.2f), Vector3.zero, Leather, p);
            Part("RiderBody", PrimitiveType.Cube, m, new Vector3(0f, 1.86f, -0.05f), new Vector3(0.56f, 0.66f, 0.38f), new Vector3(8f, 0f, 0f), Color.white, p, team: true);
            Part("RiderHead", PrimitiveType.Sphere, m, new Vector3(0f, 2.36f, 0.02f), new Vector3(0.34f, 0.36f, 0.34f), Vector3.zero, Skin, p);
            Part("Helmet", PrimitiveType.Sphere, m, new Vector3(0f, 2.44f, 0f), new Vector3(0.4f, 0.34f, 0.4f), Vector3.zero, Steel, p);
            Part("HelmetSpike", PrimitiveType.Cube, m, new Vector3(0f, 2.68f, 0f), new Vector3(0.08f, 0.26f, 0.08f), new Vector3(0f, 45f, 0f), Steel, p);

            // Flowing cape (animated by UnitVisualAnimator)
            Transform cape = Group("Cape", m, new Vector3(0f, 2.12f, -0.22f));
            Part("CapeCloth", PrimitiveType.Cube, cape, new Vector3(0f, -0.4f, -0.12f), new Vector3(0.62f, 0.85f, 0.05f), Vector3.zero, Color.white, p, team: true);
            cape.localRotation = Quaternion.Euler(25f, 0f, 0f);
            p.Cape = cape;

            // Long curved sabre
            Transform sabre = Group("SabrePivot", m, new Vector3(0.42f, 1.98f, 0.05f));
            Part("Blade", PrimitiveType.Cube, sabre, new Vector3(0f, 0f, 0.6f), new Vector3(0.08f, 0.05f, 1.05f), Vector3.zero, Steel, p);
            Part("BladeTip", PrimitiveType.Cube, sabre, new Vector3(0f, 0.06f, 1.18f), new Vector3(0.07f, 0.05f, 0.3f), new Vector3(-18f, 0f, 0f), Steel, p);
            Part("Hilt", PrimitiveType.Cube, sabre, new Vector3(0f, 0f, 0.02f), new Vector3(0.24f, 0.07f, 0.07f), Vector3.zero, new Color(0.85f, 0.7f, 0.3f), p);
            p.WeaponPivot = sabre;
            return p;
        }
    }

    /// <summary>Procedural white-on-transparent role icons (no texture assets needed).</summary>
    public static class UnitIconFactory
    {
        private static Texture2D _shield, _bow, _chevron, _eye, _disc;

        public static Texture2D Get(UnitType role, bool scout)
        {
            if (scout) return _eye != null ? _eye : (_eye = Build(Eye));
            switch (role)
            {
                case UnitType.Vanguard: return _shield != null ? _shield : (_shield = Build(Shield));
                case UnitType.Ranger: return _bow != null ? _bow : (_bow = Build(Bow));
                default: return _chevron != null ? _chevron : (_chevron = Build(Chevron));
            }
        }

        /// <summary>Badge background: filled disc with a darker rim.</summary>
        public static Texture2D Disc()
        {
            if (_disc != null) return _disc;
            const int n = 64;
            _disc = new Texture2D(n, n, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, name = "Icon_Disc" };
            Color32[] px = new Color32[n * n];
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    float u = (x + 0.5f) / n * 2f - 1f, v = (y + 0.5f) / n * 2f - 1f;
                    float r = Mathf.Sqrt(u * u + v * v);
                    float a = Mathf.Clamp01((1f - r) * n * 0.5f);
                    float shade = r > 0.82f ? 0.45f : 1f; // dark rim
                    byte c = (byte)(255f * shade);
                    px[y * n + x] = new Color32(c, c, c, (byte)(a * 255f));
                }
            _disc.SetPixels32(px);
            _disc.Apply(false, true);
            return _disc;
        }

        private delegate float Sdf(float u, float v); // u,v in [-1,1], returns signed distance (<0 inside)

        private static Texture2D Build(Sdf sdf)
        {
            const int n = 96;
            Texture2D t = new Texture2D(n, n, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, name = "Icon" };
            Color32[] px = new Color32[n * n];
            float aa = 2.2f / n;
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    float u = (x + 0.5f) / n * 2f - 1f, v = (y + 0.5f) / n * 2f - 1f;
                    float d = sdf(u, v);
                    float a = Mathf.Clamp01(0.5f - d / aa);
                    px[y * n + x] = new Color32(255, 255, 255, (byte)(a * 255f));
                }
            t.SetPixels32(px);
            t.Apply(false, true);
            return t;
        }

        private static float Seg(float px, float py, float ax, float ay, float bx, float by, float r)
        {
            float pax = px - ax, pay = py - ay, bax = bx - ax, bay = by - ay;
            float h = Mathf.Clamp01((pax * bax + pay * bay) / (bax * bax + bay * bay));
            float dx = pax - bax * h, dy = pay - bay * h;
            return Mathf.Sqrt(dx * dx + dy * dy) - r;
        }

        private static float Union(float a, float b) => Mathf.Min(a, b);
        private static float Sub(float a, float b) => Mathf.Max(a, -b);

        // Heater shield with a round boss ring cut out
        private static float Shield(float u, float v)
        {
            float y = -v; // top = -1
            float halfW = y < 0.05f ? 0.62f : 0.62f * Mathf.Sqrt(Mathf.Max(0f, 1f - (y - 0.05f) / 0.85f));
            float outer = Mathf.Max(Mathf.Abs(u) - halfW, Mathf.Max(-0.72f - y, y - 0.9f));
            float r = Mathf.Sqrt(u * u + (y + 0.05f) * (y + 0.05f));
            float ring = Mathf.Abs(r - 0.26f) - 0.07f;
            return Sub(outer, ring);
        }

        // Bow arc + string + arrow
        private static float Bow(float u, float v)
        {
            float cx = 0.55f;
            float r = Mathf.Sqrt((u - cx) * (u - cx) + v * v);
            float arc = Mathf.Abs(r - 1.05f) - 0.085f;
            arc = Mathf.Max(arc, u - 0.08f);                  // keep left half only
            arc = Mathf.Max(arc, Mathf.Abs(v) - 0.82f);
            float str = Seg(u, v, 0.04f, -0.8f, 0.04f, 0.8f, 0.03f);
            float arrow = Seg(u, v, -0.75f, 0f, 0.82f, 0f, 0.05f);
            float headA = Seg(u, v, -0.75f, 0f, -0.52f, 0.2f, 0.06f);
            float headB = Seg(u, v, -0.75f, 0f, -0.52f, -0.2f, 0.06f);
            return Union(Union(arc, str), Union(arrow, Union(headA, headB)));
        }

        // Double chevron ">>" = speed / flanking
        private static float Chevron(float u, float v)
        {
            float a = Union(Seg(u, v, -0.7f, 0.6f, -0.1f, 0f, 0.13f), Seg(u, v, -0.1f, 0f, -0.7f, -0.6f, 0.13f));
            float b = Union(Seg(u, v, 0.0f, 0.6f, 0.6f, 0f, 0.13f), Seg(u, v, 0.6f, 0f, 0.0f, -0.6f, 0.13f));
            return Union(a, b);
        }

        // Eye = scout / recon
        private static float Eye(float u, float v)
        {
            float lens = Mathf.Max(Mathf.Sqrt(u * u + (v - 0.55f) * (v - 0.55f)) - 1.05f, Mathf.Sqrt(u * u + (v + 0.55f) * (v + 0.55f)) - 1.05f);
            float ring = Mathf.Abs(lens) - 0.07f;
            float pupil = Mathf.Sqrt(u * u + v * v) - 0.26f;
            return Union(ring, pupil);
        }
    }
}
