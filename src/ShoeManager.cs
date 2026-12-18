using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace GorillaLegsJoystick
{
    /// <summary>
    /// 3D Shoe Closet & Multiplayer Sneaker System:
    /// - Spawns a physical sneaker display table on the Forest snowy hill (or permanently saved position via Palm Menu).
    /// - Displays 5 procedural 3D sneaker pairs (Jordan 1, Balenciaga, New Rock, Timberland, Cyber Runner)
    ///   with tappable VR buttons along the front edge (plus Barefoot to unequip).
    /// - Attaches equipped shoes cleanly to both local and multiplayer-synced remote VRRig feet,
    ///   hiding bare foot meshes while sneakers are worn.
    /// </summary>
    [DefaultExecutionOrder(450)]
    public class ShoeManager : MonoBehaviour
    {
        public const int ShoeCount = 6;

        public static readonly string[] ShoeNames = new[]
        {
            "Barefoot",
            "Jordan 1",
            "Balenciaga",
            "New Rock",
            "Timberland",
            "Cyber"
        };

        private static ShoeManager _instance;

        private class ShoeRigPair
        {
            public int Style;
            public GameObject LeftShoe;
            public GameObject RightShoe;
            public Transform LeftParent;
            public Transform RightParent;
        }

        private class TableButton
        {
            public int StyleIndex;
            public Vector3 LocalCenter;
            public Vector3 HalfSize;
            public Renderer BarRenderer;
            public Text Label;
        }

        private readonly Dictionary<VRRig, ShoeRigPair> _rigShoes = new Dictionary<VRRig, ShoeRigPair>();
        private readonly List<VRRig> _cleanupKeys = new List<VRRig>();
        private readonly HashSet<VRRig> _seenRigs = new HashSet<VRRig>();
        private readonly List<TableButton> _tableButtons = new List<TableButton>();
        private readonly List<Transform> _displaySpinners = new List<Transform>();

        private GameObject _tableRoot;
        private GameObject _tableTipDot;
        private float _nextTableClickTime;
        private float _nextAutoSpawnAttempt;
        private bool _autoSpawnedOnce;

        private Font _uiFont;
        private Material _woodMat;
        private Material _frameMat;
        private Material _blueMat;
        private Material _btnIdleMat;
        private Material _btnActiveMat;
        private Material _tipDotMat;

        private Material _matWhite, _matBlack, _matRed, _matGrey, _matDarkGrey, _matSilver, _matWheat, _matBrown, _matCyan, _matBlue;

        public static string GetShoeName(int style)
        {
            int idx = Mathf.Clamp(style, 0, ShoeCount - 1);
            return ShoeNames[idx];
        }

        public static void EquipShoe(int style)
        {
            Plugin.ShoeStyle.Value = Mathf.Clamp(style, 0, ShoeCount - 1);
            if (_instance != null)
            {
                _instance.RefreshTableButtons();
            }
        }

        public static void SpawnTableInFrontOfPlayer()
        {
            if (_instance == null) return;
            var player = GorillaLocomotion.GTPlayer.Instance;
            if (player == null || player.headCollider == null) return;

            Transform head = player.headCollider.transform;
            Vector3 flatFwd = Vector3.ProjectOnPlane(head.forward, Vector3.up);
            if (flatFwd.sqrMagnitude < 0.001f) flatFwd = Vector3.forward;
            flatFwd.Normalize();

            Vector3 targetXZ = head.position + flatFwd * 1.45f;
            float groundY = head.position.y - 0.90f;
            int mask = player.locomotionEnabledLayers;
            if (TryFindGroundOnlyY(targetXZ.x, targetXZ.z, head.position.y - 0.6f, mask, out float hitY))
            {
                groundY = hitY;
            }

            Vector3 pos = new Vector3(targetXZ.x, groundY, targetXZ.z);
            // Face the table buttons toward the player
            float yaw = Quaternion.LookRotation(-flatFwd, Vector3.up).eulerAngles.y;

            Plugin.HasSavedTablePos.Value = true;
            Plugin.TablePosX.Value = pos.x;
            Plugin.TablePosY.Value = pos.y;
            Plugin.TablePosZ.Value = pos.z;
            Plugin.TableYaw.Value = yaw;

            _instance.PlaceTableAt(pos, yaw);
            _instance._autoSpawnedOnce = true;

            if (GorillaTagger.Instance != null)
            {
                GorillaTagger.Instance.StartVibration(false, 0.16f, 0.04f);
            }
        }

        public static void ResetTableToForestHill()
        {
            Plugin.HasSavedTablePos.Value = false;
            if (_instance == null) return;
            _instance._autoSpawnedOnce = false;
            _instance._nextAutoSpawnAttempt = 0f;
            if (_instance._tableRoot != null)
            {
                _instance._tableRoot.SetActive(false);
            }
            _instance.TryEnsureTableSpawned();
            if (GorillaTagger.Instance != null)
            {
                GorillaTagger.Instance.StartVibration(false, 0.16f, 0.04f);
            }
        }

        private void Awake()
        {
            _instance = this;
        }

        private void OnDestroy()
        {
            if (_instance == this) _instance = null;
            DestroyAllRigShoes();
            if (_tableRoot != null) Destroy(_tableRoot);
            if (_tableTipDot != null) Destroy(_tableTipDot);
        }

        private void LateUpdate()
        {
            TryEnsureTableSpawned();
            UpdateTableDisplaysAndClicks();
            UpdateAllRigShoes();
        }

        private void TryEnsureTableSpawned()
        {
            if (_tableRoot != null && _tableRoot.activeSelf) return;
            if (Time.unscaledTime < _nextAutoSpawnAttempt) return;
            _nextAutoSpawnAttempt = Time.unscaledTime + 1.2f;

            var player = GorillaLocomotion.GTPlayer.Instance;
            if (player == null) return;
            int mask = player.locomotionEnabledLayers;

            // Validate saved manual table position so a floating sky position from older configs never persists
            if (Plugin.HasSavedTablePos.Value)
            {
                Vector3 saved = new Vector3(Plugin.TablePosX.Value, Plugin.TablePosY.Value, Plugin.TablePosZ.Value);
                if (TryFindGroundOnlyY(saved.x, saved.z, saved.y, mask, out float verifiedGroundY) &&
                    Mathf.Abs(verifiedGroundY - saved.y) < 1.2f)
                {
                    PlaceTableAt(new Vector3(saved.x, verifiedGroundY, saved.z), Plugin.TableYaw.Value);
                    _autoSpawnedOnce = true;
                    return;
                }
                else
                {
                    // Saved coordinate was floating/invalid (e.g. inside a tree) -> fall back to static Forest hill
                    Plugin.HasSavedTablePos.Value = false;
                }
            }

            if (_autoSpawnedOnce && _tableRoot != null && _tableRoot.activeSelf) return;

            // ALWAYS spawn deterministically on the static Forest snowy hill beside the slide & snowman
            // (never use a random per-player spawn-in-front-of-camera fallback!).
            if (TryFindForestHillSpot(mask, out Vector3 hillPos, out float hillYaw))
            {
                PlaceTableAt(hillPos, hillYaw);
                _autoSpawnedOnce = true;
            }
        }

        private static string GetHierarchyPath(Transform t)
        {
            if (t == null) return string.Empty;
            string path = t.name;
            Transform cur = t.parent;
            int guard = 0;
            while (cur != null && guard < 12)
            {
                path = cur.name + "/" + path;
                cur = cur.parent;
                guard++;
            }
            return path.ToLowerInvariant();
        }

        private static bool IsOtherMapPath(string pathLower)
        {
            return pathLower.Contains("city") || pathLower.Contains("canyon") || pathLower.Contains("cave")
                || pathLower.Contains("mine") || pathLower.Contains("mountain") || pathLower.Contains("beach")
                || pathLower.Contains("clouds") || pathLower.Contains("skyjungle") || pathLower.Contains("arcade")
                || pathLower.Contains("basement") || pathLower.Contains("rotating") || pathLower.Contains("metropolis")
                || pathLower.Contains("bayou") || pathLower.Contains("hover");
        }

        private static bool IsNonGroundProp(string nameLower)
        {
            if (nameLower.Contains("ground") || nameLower.Contains("terrain") || nameLower.Contains("snow") || nameLower.Contains("floor"))
                return false;

            return nameLower.Contains("branch") || nameLower.Contains("trunk") || nameLower.Contains("bark")
                || nameLower.Contains("bridge") || nameLower.Contains("plank")
                || nameLower.Contains("roof") || nameLower.Contains("house")
                || nameLower.Contains("gazebo") || nameLower.Contains("slide")
                || nameLower.Contains("stump") || nameLower.Contains("ramp")
                || nameLower.Contains("ladder") || nameLower.Contains("lamp")
                || nameLower.Contains("light") || nameLower.Contains("wire")
                || nameLower.Contains("rope") || nameLower.Contains("fence")
                || nameLower.Contains("snowman") || nameLower.Contains("present")
                || nameLower.Contains("gift") || nameLower.Contains("ornament")
                || nameLower.Contains("shoe") || nameLower.Contains("table")
                || nameLower.Contains("platform") || nameLower.Contains("leaves")
                || nameLower.Contains("foliage") || nameLower.Contains("deck");
        }

        private static bool TryFindGroundOnlyY(float x, float z, float refY, int mask, out float groundY)
        {
            groundY = refY;
            // Cast tightly from just above refY downward so we NEVER hit treehouses/branches high overhead
            Vector3 origin = new Vector3(x, refY + 2.8f, z);
            RaycastHit[] hits = Physics.RaycastAll(origin, Vector3.down, 9.5f, mask, QueryTriggerInteraction.Ignore);

            bool found = false;
            float bestDist = float.MaxValue;
            float bestY = refY;

            for (int i = 0; i < hits.Length; i++)
            {
                RaycastHit h = hits[i];
                if (h.collider == null || h.normal.y < 0.62f) continue;

                string objName = h.collider.gameObject.name.ToLowerInvariant();
                if (IsNonGroundProp(objName)) continue;

                float dy = Mathf.Abs(h.point.y - refY);
                if (dy > 4.2f) continue;

                // Prefer the walkable snow/ground surface closest to the landmark's ground level (never hovering overhead)
                if (dy < bestDist || (Mathf.Abs(dy - bestDist) < 0.35f && h.point.y < bestY))
                {
                    bestDist = dy;
                    bestY = h.point.y;
                    found = true;
                }
            }

            if (found)
            {
                groundY = bestY;
                return true;
            }

            // Fallback: pick the LOWEST reasonably flat non-prop hit
            float lowestY = float.MaxValue;
            for (int i = 0; i < hits.Length; i++)
            {
                RaycastHit h = hits[i];
                if (h.collider == null || h.normal.y < 0.65f) continue;
                string objName = h.collider.gameObject.name.ToLowerInvariant();
                if (IsNonGroundProp(objName)) continue;
                if (h.point.y < lowestY)
                {
                    lowestY = h.point.y;
                    found = true;
                }
            }

            if (found)
            {
                groundY = lowestY;
            }
            return found;
        }

        private static bool TryFindForestHillSpot(int mask, out Vector3 pos, out float yaw)
        {
            pos = Vector3.zero;
            yaw = 0f;

            // Collect ALL valid Forest slide & snowman transforms and sort deterministically by full hierarchy path
            // so EVERY player in the lobby resolves the EXACT same static world location.
            var slides = new List<KeyValuePair<string, Transform>>();
            var snowmen = new List<KeyValuePair<string, Transform>>();

            Transform[] all = UnityEngine.Object.FindObjectsByType<Transform>(FindObjectsSortMode.None);
            for (int i = 0; i < all.Length; i++)
            {
                Transform t = all[i];
                if (t == null || !t.gameObject.activeInHierarchy) continue;
                string n = t.name.ToLowerInvariant();
                if (!n.Contains("slide") && !n.Contains("snowman")) continue;
                if (n.Contains("collider") || n.Contains("audio") || n.Contains("trigger") || n.Contains("hat")
                    || n.Contains("particle") || n.Contains("carrot") || n.Contains("nose") || n.Contains("scarf")
                    || n.Contains("button") || n.Contains("arm")) continue;

                string path = GetHierarchyPath(t);
                if (IsOtherMapPath(path)) continue;

                if (n.Contains("slide"))
                    slides.Add(new KeyValuePair<string, Transform>(path, t));
                else if (n.Contains("snowman"))
                    snowmen.Add(new KeyValuePair<string, Transform>(path, t));
            }

            slides.Sort((a, b) => string.CompareOrdinal(a.Key, b.Key));
            snowmen.Sort((a, b) => string.CompareOrdinal(a.Key, b.Key));

            Transform slide = slides.Count > 0 ? slides[0].Value : null;
            Transform snowman = null;

            // Prefer a Forest snowman closest to the slide (the snowy hill overlooking the Gazebo/slide)
            if (slide != null && snowmen.Count > 0)
            {
                float bestD = float.MaxValue;
                for (int i = 0; i < snowmen.Count; i++)
                {
                    Transform sm = snowmen[i].Value;
                    float d = Vector3.Distance(sm.position, slide.position);
                    if (d < bestD && d > 1.5f)
                    {
                        bestD = d;
                        snowman = sm;
                    }
                }
            }
            if (snowman == null && snowmen.Count > 0)
            {
                snowman = snowmen[0].Value;
            }

            if (slide == null && snowman == null)
            {
                return false;
            }

            // Pick a deterministic open spot on the snowy hill right next to the slide/snowman,
            // facing downhill across Forest toward the slide / center.
            Vector3 anchor;
            Vector3 lookDir;
            float refY;

            if (slide != null && snowman != null)
            {
                Vector3 hillDir = snowman.position - slide.position;
                hillDir.y = 0f;
                if (hillDir.sqrMagnitude < 0.01f) hillDir = new Vector3(1f, 0f, -0.5f);
                hillDir.Normalize();
                Vector3 side = Vector3.Cross(Vector3.up, hillDir).normalized;

                anchor = snowman.position + hillDir * 2.2f + side * 2.6f;
                refY = Mathf.Min(snowman.position.y, slide.position.y + 1.5f);
                lookDir = slide.position - anchor;
                lookDir.y = 0f;
            }
            else if (snowman != null)
            {
                anchor = snowman.position + new Vector3(-2.8f, 0f, -2.0f);
                refY = snowman.position.y;
                lookDir = snowman.position - anchor;
                lookDir.y = 0f;
            }
            else
            {
                anchor = slide.position + new Vector3(4.5f, 0f, -2.5f);
                refY = slide.position.y;
                lookDir = slide.position - anchor;
                lookDir.y = 0f;
            }

            if (TryFindGroundOnlyY(anchor.x, anchor.z, refY, mask, out float groundY))
            {
                pos = new Vector3(anchor.x, groundY, anchor.z);
                if (lookDir.sqrMagnitude < 0.001f) lookDir = Vector3.forward;
                yaw = Quaternion.LookRotation(lookDir.normalized, Vector3.up).eulerAngles.y;
                return true;
            }

            return false;
        }

        private void PlaceTableAt(Vector3 worldPos, float yaw)
        {
            if (_tableRoot == null)
            {
                BuildShoeClosetTable();
            }

            _tableRoot.transform.position = worldPos;
            _tableRoot.transform.rotation = Quaternion.Euler(0f, yaw, 0f);
            _tableRoot.SetActive(true);
            RefreshTableButtons();
        }

        private void UpdateTableDisplaysAndClicks()
        {
            if (_tableRoot == null || !_tableRoot.activeInHierarchy)
            {
                if (_tableTipDot != null && _tableTipDot.activeSelf) _tableTipDot.SetActive(false);
                return;
            }

            float spinY = Time.time * 28f;
            for (int i = 0; i < _displaySpinners.Count; i++)
            {
                if (_displaySpinners[i] != null)
                {
                    _displaySpinners[i].localRotation = Quaternion.Euler(0f, spinY + i * 35f, 0f);
                }
            }

            if (GorillaTagger.Instance == null) return;
            Transform rightHand = GorillaTagger.Instance.rightHandTransform;
            if (rightHand == null) return;

            Vector3 tipWorld = rightHand.TransformPoint(new Vector3(0f, 0f, 0.065f));
            float distSq = (tipWorld - _tableRoot.transform.position).sqrMagnitude;
            bool nearTable = distSq < 4.5f;

            if (_tableTipDot != null)
            {
                if (_tableTipDot.activeSelf != nearTable) _tableTipDot.SetActive(nearTable);
                if (nearTable) _tableTipDot.transform.position = tipWorld;
            }

            if (!nearTable || Time.unscaledTime < _nextTableClickTime) return;

            Vector3 tipLocal = _tableRoot.transform.InverseTransformPoint(tipWorld);
            for (int i = 0; i < _tableButtons.Count; i++)
            {
                TableButton btn = _tableButtons[i];
                Vector3 d = tipLocal - btn.LocalCenter;
                if (Mathf.Abs(d.x) <= btn.HalfSize.x + 0.024f &&
                    Mathf.Abs(d.y) <= btn.HalfSize.y + 0.026f &&
                    Mathf.Abs(d.z) <= btn.HalfSize.z + 0.055f)
                {
                    _nextTableClickTime = Time.unscaledTime + 0.28f;
                    EquipShoe(btn.StyleIndex);
                    if (GorillaTagger.Instance != null)
                    {
                        GorillaTagger.Instance.StartVibration(false, 0.20f, 0.05f);
                    }
                    break;
                }
            }
        }

        private void UpdateAllRigShoes()
        {
            _seenRigs.Clear();

            // 1. Local player
            if (GorillaTagger.Instance != null && GorillaTagger.Instance.offlineVRRig != null)
            {
                VRRig localRig = GorillaTagger.Instance.offlineVRRig;
                _seenRigs.Add(localRig);
                int localStyle = Plugin.LegsEnabled.Value ? Mathf.Clamp(Plugin.ShoeStyle.Value, 0, ShoeCount - 1) : 0;
                ApplyShoeStyleToRig(localRig, localStyle);
            }

            // 2. Remote players in room (multiplayer synced!)
            if (Plugin.SyncMultiplayer.Value)
            {
                var snapshots = LegManager.GetRemotePoseSnapshotsInternal();
                VRRig localRig = GorillaTagger.Instance != null ? GorillaTagger.Instance.offlineVRRig : null;
                for (int i = 0; i < snapshots.Count; i++)
                {
                    var snap = snapshots[i];
                    if (snap.Rig == null || snap.Rig == localRig || snap.Rig.isOfflineVRRig || !snap.Rig.gameObject.activeInHierarchy)
                        continue;

                    _seenRigs.Add(snap.Rig);
                    int style = Mathf.Clamp(snap.ShoeStyle, 0, ShoeCount - 1);
                    ApplyShoeStyleToRig(snap.Rig, style);
                }
            }

            // 3. Cleanup destroyed or departed rigs
            if (_rigShoes.Count > 0)
            {
                _cleanupKeys.Clear();
                foreach (var kvp in _rigShoes)
                {
                    if (kvp.Key == null || !_seenRigs.Contains(kvp.Key))
                    {
                        _cleanupKeys.Add(kvp.Key);
                    }
                }
                for (int i = 0; i < _cleanupKeys.Count; i++)
                {
                    VRRig r = _cleanupKeys[i];
                    RemoveRigShoes(r);
                }
            }
        }

        private void ApplyShoeStyleToRig(VRRig rig, int style)
        {
            if (rig == null) return;

            if (!LegManager.TryGetRigFeet(rig, out Transform lf, out Transform rf, out Renderer lfRend, out Renderer rfRend))
            {
                RemoveRigShoes(rig);
                return;
            }

            bool hasShoes = style > 0;
            // Hide bare foot skin meshes when sneakers are equipped so toes never poke through
            if (lfRend != null && lfRend.enabled == hasShoes) lfRend.enabled = !hasShoes;
            if (rfRend != null && rfRend.enabled == hasShoes) rfRend.enabled = !hasShoes;

            if (!hasShoes)
            {
                RemoveRigShoes(rig);
                return;
            }

            if (_rigShoes.TryGetValue(rig, out ShoeRigPair existing))
            {
                if (existing.Style == style && existing.LeftParent == lf && existing.RightParent == rf &&
                    existing.LeftShoe != null && existing.RightShoe != null)
                {
                    return;
                }
                DestroyPairObjects(existing);
                _rigShoes.Remove(rig);
            }

            EnsureMaterials();
            GameObject leftShoe = BuildSneakerObject(style, true, "Shoe_L_" + style);
            leftShoe.transform.SetParent(lf, false);
            leftShoe.transform.localPosition = new Vector3(0f, -0.072f, 0.040f);
            leftShoe.transform.localRotation = Quaternion.identity;
            leftShoe.transform.localScale = Vector3.one;

            GameObject rightShoe = BuildSneakerObject(style, false, "Shoe_R_" + style);
            rightShoe.transform.SetParent(rf, false);
            rightShoe.transform.localPosition = new Vector3(0f, -0.072f, 0.040f);
            rightShoe.transform.localRotation = Quaternion.identity;
            rightShoe.transform.localScale = Vector3.one;

            _rigShoes[rig] = new ShoeRigPair
            {
                Style = style,
                LeftShoe = leftShoe,
                RightShoe = rightShoe,
                LeftParent = lf,
                RightParent = rf
            };
        }

        private void RemoveRigShoes(VRRig rig)
        {
            if (rig != null && _rigShoes.TryGetValue(rig, out ShoeRigPair pair))
            {
                DestroyPairObjects(pair);
                _rigShoes.Remove(rig);
            }
            if (rig != null && LegManager.TryGetRigFeet(rig, out _, out _, out Renderer lfRend, out Renderer rfRend))
            {
                if (lfRend != null && !lfRend.enabled) lfRend.enabled = true;
                if (rfRend != null && !rfRend.enabled) rfRend.enabled = true;
            }
        }

        private void DestroyAllRigShoes()
        {
            foreach (var kvp in _rigShoes)
            {
                DestroyPairObjects(kvp.Value);
                if (kvp.Key != null && LegManager.TryGetRigFeet(kvp.Key, out _, out _, out Renderer lfRend, out Renderer rfRend))
                {
                    if (lfRend != null) lfRend.enabled = true;
                    if (rfRend != null) rfRend.enabled = true;
                }
            }
            _rigShoes.Clear();
        }

        private static void DestroyPairObjects(ShoeRigPair pair)
        {
            if (pair == null) return;
            if (pair.LeftShoe != null) Destroy(pair.LeftShoe);
            if (pair.RightShoe != null) Destroy(pair.RightShoe);
        }

        private void EnsureMaterials()
        {
            if (_matWhite != null) return;

            Shader s = Shader.Find("Universal Render Pipeline/Lit")
                ?? Shader.Find("Standard")
                ?? Shader.Find("Unlit/Color")
                ?? Shader.Find("Sprites/Default");
            Shader unlit = Shader.Find("Unlit/Color") ?? Shader.Find("Universal Render Pipeline/Unlit") ?? s;

            _woodMat = MakeMat(s, new Color(0.22f, 0.14f, 0.09f, 1f), 0.18f);
            _frameMat = MakeMat(s, new Color(0.08f, 0.09f, 0.12f, 1f), 0.35f);
            _blueMat = MakeMat(unlit, new Color(0.02f, 0.08f, 0.96f, 1f), 0f);
            _btnIdleMat = MakeMat(unlit, new Color(0.05f, 0.05f, 0.06f, 1f), 0f);
            _btnActiveMat = MakeMat(unlit, new Color(0.08f, 0.42f, 0.22f, 1f), 0f);
            _tipDotMat = MakeMat(unlit, new Color(0.88f, 1f, 0.32f, 1f), 0f);

            _matWhite = MakeMat(s, new Color(0.95f, 0.95f, 0.96f, 1f), 0.20f);
            _matBlack = MakeMat(s, new Color(0.07f, 0.07f, 0.08f, 1f), 0.24f);
            _matRed = MakeMat(s, new Color(0.82f, 0.09f, 0.12f, 1f), 0.26f);
            _matGrey = MakeMat(s, new Color(0.56f, 0.58f, 0.62f, 1f), 0.18f);
            _matDarkGrey = MakeMat(s, new Color(0.22f, 0.23f, 0.26f, 1f), 0.22f);
            _matSilver = MakeMat(s, new Color(0.80f, 0.82f, 0.86f, 1f), 0.72f);
            _matWheat = MakeMat(s, new Color(0.76f, 0.54f, 0.25f, 1f), 0.12f);
            _matBrown = MakeMat(s, new Color(0.26f, 0.16f, 0.09f, 1f), 0.14f);
            _matCyan = MakeMat(unlit, new Color(0.10f, 0.86f, 1f, 1f), 0f);
            _matBlue = MakeMat(s, new Color(0.06f, 0.28f, 0.95f, 1f), 0.35f);
        }

        private static Material MakeMat(Shader shader, Color color, float smoothness)
        {
            var m = new Material(shader);
            if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", color);
            if (m.HasProperty("_Color")) m.SetColor("_Color", color);
            m.color = color;
            if (m.HasProperty("_Smoothness")) m.SetFloat("_Smoothness", smoothness);
            if (m.HasProperty("_Glossiness")) m.SetFloat("_Glossiness", smoothness);
            return m;
        }

        private void BuildShoeClosetTable()
        {
            EnsureMaterials();
            _tableButtons.Clear();
            _displaySpinners.Clear();

            _tableRoot = new GameObject("GorillaLegs_ShoeClosetTable");
            _tableRoot.layer = 0;
            DontDestroyOnLoad(_tableRoot);

            float tableW = 1.62f;
            float tableD = 0.56f;
            float tableH = 0.74f;

            // Sturdy tabletop + blue trim + 4 dark steel legs
            MakeBox("Top", _tableRoot.transform, new Vector3(0f, tableH, 0f), new Vector3(tableW, 0.055f, tableD), _woodMat);
            MakeBox("Trim", _tableRoot.transform, new Vector3(0f, tableH - 0.032f, 0f), new Vector3(tableW + 0.03f, 0.024f, tableD + 0.03f), _blueMat);

            float lx = tableW * 0.45f;
            float lz = tableD * 0.40f;
            // Extend legs slightly into the ground so sloped snow NEVER leaves a leg floating in mid-air
            float legFullH = tableH + 0.36f;
            float legCenterY = tableH - legFullH * 0.5f;
            MakeBox("LegFL", _tableRoot.transform, new Vector3(-lx, legCenterY, lz), new Vector3(0.055f, legFullH, 0.055f), _frameMat);
            MakeBox("LegFR", _tableRoot.transform, new Vector3(lx, legCenterY, lz), new Vector3(0.055f, legFullH, 0.055f), _frameMat);
            MakeBox("LegBL", _tableRoot.transform, new Vector3(-lx, legCenterY, -lz), new Vector3(0.055f, legFullH, 0.055f), _frameMat);
            MakeBox("LegBR", _tableRoot.transform, new Vector3(lx, legCenterY, -lz), new Vector3(0.055f, legFullH, 0.055f), _frameMat);

            // Back display riser & blue/black SHOE CLOSET sign
            MakeBox("BackPostL", _tableRoot.transform, new Vector3(-0.62f, tableH + 0.25f, -0.22f), new Vector3(0.035f, 0.48f, 0.035f), _frameMat);
            MakeBox("BackPostR", _tableRoot.transform, new Vector3(0.62f, tableH + 0.25f, -0.22f), new Vector3(0.035f, 0.48f, 0.035f), _frameMat);
            MakeBox("SignBoard", _tableRoot.transform, new Vector3(0f, tableH + 0.48f, -0.22f), new Vector3(1.18f, 0.14f, 0.035f), _blueMat);
            MakeBox("SignInner", _tableRoot.transform, new Vector3(0f, tableH + 0.48f, -0.205f), new Vector3(1.12f, 0.105f, 0.02f), _frameMat);

            // World-space canvas for crisp sign & button labels facing +Z (toward the player)
            GameObject canvasGo = new GameObject("ShoeTableCanvas");
            canvasGo.layer = 0;
            canvasGo.transform.SetParent(_tableRoot.transform, false);
            canvasGo.transform.localPosition = Vector3.zero;
            canvasGo.transform.localRotation = Quaternion.Euler(0f, 180f, 0f);
            canvasGo.transform.localScale = Vector3.one * 0.001f;
            Canvas canvas = canvasGo.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            RectTransform cRect = canvasGo.GetComponent<RectTransform>();
            cRect.sizeDelta = new Vector2(1800f, 1600f);

            // Header text on the front of the sign (+Z face)
            CreateTableText(cRect, "SHOE CLOSET", 0f, (tableH + 0.48f) * 1000f, 900f, 100f, 52, Color.white, -190f);

            // 5 sneaker display stands across the tabletop
            for (int style = 1; style < ShoeCount; style++)
            {
                float x = Mathf.Lerp(-0.56f, 0.56f, (style - 1) / 4f);
                MakeBox("Riser_" + style, _tableRoot.transform, new Vector3(x, tableH + 0.045f, -0.02f), new Vector3(0.22f, 0.035f, 0.24f), _frameMat);

                GameObject spinner = new GameObject("DisplayShoe_" + style);
                spinner.transform.SetParent(_tableRoot.transform, false);
                spinner.transform.localPosition = new Vector3(x, tableH + 0.125f, -0.02f);
                _displaySpinners.Add(spinner.transform);

                GameObject demoL = BuildSneakerObject(style, true, "DemoL_" + style);
                demoL.transform.SetParent(spinner.transform, false);
                demoL.transform.localPosition = new Vector3(-0.048f, -0.055f, 0f);
                demoL.transform.localScale = Vector3.one * 0.68f;

                GameObject demoR = BuildSneakerObject(style, false, "DemoR_" + style);
                demoR.transform.SetParent(spinner.transform, false);
                demoR.transform.localPosition = new Vector3(0.048f, -0.055f, 0f);
                demoR.transform.localScale = Vector3.one * 0.68f;
            }

            // 6 tappable VR buttons along the front edge (+Z face): Barefoot + 5 sneaker styles
            float btnW = 0.235f;
            float btnH = 0.095f;
            float btnY = tableH + 0.015f;
            float btnZ = tableD * 0.5f + 0.035f;
            for (int i = 0; i < ShoeCount; i++)
            {
                float x = Mathf.Lerp(-0.64f, 0.64f, i / (float)(ShoeCount - 1));
                Vector3 center = new Vector3(x, btnY, btnZ);
                Vector3 size = new Vector3(btnW, btnH, 0.045f);
                Renderer r = MakeBox("Btn_" + i, _tableRoot.transform, center, size, _btnIdleMat);

                // Canvas is rotated 180° around Y, so local X is negated and front Z is -btnZ - 0.026
                Text lbl = CreateTableText(cRect, ShoeNames[i].ToUpperInvariant(), -x * 1000f, btnY * 1000f, 225f, 80f, 25, Color.white, -(btnZ + 0.026f) * 1000f);

                _tableButtons.Add(new TableButton
                {
                    StyleIndex = i,
                    LocalCenter = center,
                    HalfSize = size * 0.5f,
                    BarRenderer = r,
                    Label = lbl
                });
            }

            // Fingertip dot for tapping buttons on the table
            _tableTipDot = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            Destroy(_tableTipDot.GetComponent<Collider>());
            _tableTipDot.name = "GorillaLegs_TableTipDot";
            _tableTipDot.layer = 0;
            DontDestroyOnLoad(_tableTipDot);
            _tableTipDot.transform.localScale = Vector3.one * 0.024f;
            _tableTipDot.GetComponent<Renderer>().sharedMaterial = _tipDotMat;
            _tableTipDot.SetActive(false);
        }

        private void RefreshTableButtons()
        {
            int active = Mathf.Clamp(Plugin.ShoeStyle.Value, 0, ShoeCount - 1);
            for (int i = 0; i < _tableButtons.Count; i++)
            {
                TableButton b = _tableButtons[i];
                bool isOn = b.StyleIndex == active;
                if (b.BarRenderer != null)
                {
                    b.BarRenderer.sharedMaterial = isOn ? _btnActiveMat : _btnIdleMat;
                }
                if (b.Label != null)
                {
                    string name = ShoeNames[b.StyleIndex].ToUpperInvariant();
                    b.Label.text = isOn ? $"<color=#86efac>{name}</color>" : name;
                }
            }
        }

        private Font GetFont()
        {
            if (_uiFont != null) return _uiFont;
            _uiFont = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            if (_uiFont == null)
                _uiFont = Font.CreateDynamicFontFromOSFont("Arial", 20);
            return _uiFont;
        }

        private Text CreateTableText(RectTransform parent, string text, float px, float py, float pw, float ph, int fontSize, Color color, float pz)
        {
            var go = new GameObject("TableTxt");
            go.transform.SetParent(parent, false);
            var rect = go.AddComponent<RectTransform>();
            rect.anchoredPosition3D = new Vector3(px, py, pz);
            rect.sizeDelta = new Vector2(pw, ph);

            var txt = go.AddComponent<Text>();
            txt.font = GetFont();
            txt.fontSize = fontSize;
            txt.fontStyle = FontStyle.Bold;
            txt.alignment = TextAnchor.MiddleCenter;
            txt.supportRichText = true;
            txt.color = color;
            txt.text = text;
            return txt;
        }

        private GameObject BuildSneakerObject(int style, bool isLeft, string objName)
        {
            EnsureMaterials();
            var root = new GameObject(objName);
            root.layer = 0;
            float sideSign = isLeft ? -1f : 1f;

            if (style == 1)
            {
                // Jordan 1 High (Chicago Red / White / Black)
                MakeBox("Sole", root.transform, new Vector3(0f, 0.014f, 0.01f), new Vector3(0.152f, 0.028f, 0.275f), _matWhite);
                MakeBox("OutsoleRed", root.transform, new Vector3(0f, -0.002f, 0.01f), new Vector3(0.154f, 0.010f, 0.278f), _matRed);
                MakeBox("ToeWhite", root.transform, new Vector3(0f, 0.044f, 0.088f), new Vector3(0.136f, 0.042f, 0.112f), _matWhite);
                MakeBox("ToeCapRed", root.transform, new Vector3(0f, 0.044f, 0.118f), new Vector3(0.146f, 0.046f, 0.064f), _matRed);
                MakeBox("QuarterWhite", root.transform, new Vector3(0f, 0.066f, -0.015f), new Vector3(0.140f, 0.084f, 0.140f), _matWhite);
                MakeBox("HeelRed", root.transform, new Vector3(0f, 0.072f, -0.095f), new Vector3(0.144f, 0.098f, 0.065f), _matRed);
                MakeBox("CollarBlack", root.transform, new Vector3(0f, 0.128f, -0.055f), new Vector3(0.138f, 0.064f, 0.128f), _matBlack);
                MakeBox("CollarRed", root.transform, new Vector3(0f, 0.122f, -0.090f), new Vector3(0.142f, 0.048f, 0.060f), _matRed);
                MakeBox("Swoosh", root.transform, new Vector3(sideSign * 0.072f, 0.062f, -0.010f), new Vector3(0.012f, 0.022f, 0.128f), _matBlack);
                MakeBox("Laces", root.transform, new Vector3(0f, 0.088f, 0.036f), new Vector3(0.088f, 0.046f, 0.085f), _matBlack);
            }
            else if (style == 2)
            {
                // Balenciaga Track (Chunky Layered Triple-Black / Grey)
                MakeBox("SoleBottom", root.transform, new Vector3(0f, 0.012f, 0.008f), new Vector3(0.178f, 0.024f, 0.305f), _matBlack);
                MakeBox("SoleMid", root.transform, new Vector3(0f, 0.034f, 0.004f), new Vector3(0.172f, 0.026f, 0.292f), _matDarkGrey);
                MakeBox("PodToe", root.transform, new Vector3(0f, 0.016f, 0.145f), new Vector3(0.155f, 0.032f, 0.048f), _matGrey);
                MakeBox("PodHeel", root.transform, new Vector3(0f, 0.024f, -0.142f), new Vector3(0.168f, 0.044f, 0.056f), _matGrey);
                MakeBox("Upper", root.transform, new Vector3(0f, 0.074f, 0.002f), new Vector3(0.152f, 0.072f, 0.258f), _matBlack);
                MakeBox("CageA", root.transform, new Vector3(0f, 0.066f, 0.068f), new Vector3(0.160f, 0.038f, 0.055f), _matGrey);
                MakeBox("CageB", root.transform, new Vector3(0f, 0.078f, -0.025f), new Vector3(0.162f, 0.042f, 0.062f), _matGrey);
                MakeBox("Tongue", root.transform, new Vector3(0f, 0.118f, 0.015f), new Vector3(0.118f, 0.052f, 0.088f), _matDarkGrey);
                MakeBox("HeelPull", root.transform, new Vector3(0f, 0.118f, -0.118f), new Vector3(0.132f, 0.062f, 0.048f), _matBlack);
            }
            else if (style == 3)
            {
                // New Rock (Chunky Gothic Platform Boot + Silver Plates & Buckles)
                MakeBox("Platform", root.transform, new Vector3(0f, 0.026f, 0.008f), new Vector3(0.180f, 0.056f, 0.298f), _matBlack);
                MakeBox("PlateSide", root.transform, new Vector3(sideSign * 0.092f, 0.028f, 0.015f), new Vector3(0.014f, 0.028f, 0.215f), _matSilver);
                MakeBox("PlateToe", root.transform, new Vector3(0f, 0.028f, 0.152f), new Vector3(0.145f, 0.026f, 0.018f), _matSilver);
                MakeBox("BootBase", root.transform, new Vector3(0f, 0.088f, 0.005f), new Vector3(0.152f, 0.078f, 0.268f), _matBlack);
                MakeBox("BootShaft", root.transform, new Vector3(0f, 0.145f, -0.050f), new Vector3(0.146f, 0.085f, 0.148f), _matBlack);
                MakeBox("Strap1", root.transform, new Vector3(0f, 0.092f, 0.055f), new Vector3(0.160f, 0.016f, 0.032f), _matDarkGrey);
                MakeBox("Buckle1", root.transform, new Vector3(sideSign * 0.081f, 0.092f, 0.055f), new Vector3(0.014f, 0.024f, 0.034f), _matSilver);
                MakeBox("Strap2", root.transform, new Vector3(0f, 0.132f, -0.020f), new Vector3(0.156f, 0.016f, 0.034f), _matDarkGrey);
                MakeBox("Buckle2", root.transform, new Vector3(sideSign * 0.079f, 0.132f, -0.020f), new Vector3(0.014f, 0.024f, 0.036f), _matSilver);
                MakeBox("Strap3", root.transform, new Vector3(0f, 0.172f, -0.048f), new Vector3(0.154f, 0.016f, 0.034f), _matDarkGrey);
                MakeBox("Buckle3", root.transform, new Vector3(sideSign * 0.078f, 0.172f, -0.048f), new Vector3(0.014f, 0.024f, 0.036f), _matSilver);
            }
            else if (style == 4)
            {
                // Timberland Wheat Boot
                MakeBox("LugSole", root.transform, new Vector3(0f, 0.014f, 0.008f), new Vector3(0.164f, 0.028f, 0.282f), _matBrown);
                MakeBox("BootToe", root.transform, new Vector3(0f, 0.058f, 0.082f), new Vector3(0.152f, 0.068f, 0.125f), _matWheat);
                MakeBox("BootMain", root.transform, new Vector3(0f, 0.095f, -0.030f), new Vector3(0.148f, 0.125f, 0.168f), _matWheat);
                MakeBox("PaddedCollar", root.transform, new Vector3(0f, 0.158f, -0.048f), new Vector3(0.154f, 0.038f, 0.146f), _matBrown);
                MakeBox("Laces", root.transform, new Vector3(0f, 0.105f, 0.038f), new Vector3(0.092f, 0.058f, 0.065f), _matBrown);
            }
            else
            {
                // Style 5: Cyber Neon Runner (Black / Electric Blue / Cyan)
                MakeBox("SoleGlow", root.transform, new Vector3(0f, 0.008f, 0.008f), new Vector3(0.158f, 0.016f, 0.286f), _matCyan);
                MakeBox("Midsole", root.transform, new Vector3(0f, 0.028f, 0.005f), new Vector3(0.154f, 0.026f, 0.278f), _matBlack);
                MakeBox("Upper", root.transform, new Vector3(0f, 0.068f, 0.008f), new Vector3(0.142f, 0.064f, 0.252f), _matFrameOrBlack());
                MakeBox("BlueStripe", root.transform, new Vector3(sideSign * 0.072f, 0.068f, 0.010f), new Vector3(0.012f, 0.024f, 0.175f), _matBlue);
                MakeBox("HeelClip", root.transform, new Vector3(0f, 0.068f, -0.118f), new Vector3(0.150f, 0.054f, 0.036f), _matCyan);
                MakeBox("Tongue", root.transform, new Vector3(0f, 0.108f, 0.010f), new Vector3(0.108f, 0.044f, 0.095f), _matBlue);
            }

            return root;
        }

        private Material _matFrameOrBlack()
        {
            return _matDarkGrey != null ? _matDarkGrey : _matBlack;
        }

        private static Renderer MakeBox(string name, Transform parent, Vector3 localPos, Vector3 scale, Material mat)
        {
            GameObject go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            Destroy(go.GetComponent<Collider>());
            go.name = name;
            go.layer = 0;
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            go.transform.localScale = scale;
            Renderer r = go.GetComponent<Renderer>();
            r.sharedMaterial = mat;
            return r;
        }
    }
}
