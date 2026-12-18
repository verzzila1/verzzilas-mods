using System.Collections.Generic;
using UnityEngine;

namespace GorillaLegsJoystick
{
    /// <summary>
    /// Visual effects controller: spawns glowing paw footprints beneath walking feet that fade smoothly and self-destroy after 5.0 seconds.
    /// </summary>
    public class VisualEffectsManager : MonoBehaviour
    {
        private struct ActiveFootprint
        {
            public GameObject Go;
            public Material Mat;
            public float SpawnTime;
            public Color BaseColor;
        }

        private class RigStepTracker
        {
            public int LastHalfCycle;
            public bool Initialized;
        }

        private const float FootprintLifetime = 5.0f;
        private const int MaxActiveFootprints = 80;

        private static VisualEffectsManager _instance;

        private static readonly Color[] ColorPresets =
        {
            new Color(0.22f, 0.74f, 0.97f, 0.88f), // 0: Cyan
            new Color(0.66f, 0.33f, 0.97f, 0.88f), // 1: Purple
            new Color(0.64f, 0.90f, 0.21f, 0.88f), // 2: Lime
            new Color(0.98f, 0.75f, 0.14f, 0.88f), // 3: Gold
            new Color(0.97f, 0.98f, 0.99f, 0.88f)  // 4: White
        };

        private static readonly string[] ColorNames = { "Cyan", "Purple", "Lime", "Gold", "White", "Fur Match" };

        private readonly List<LegManager.TrackedFootSource> _sources = new List<LegManager.TrackedFootSource>();
        private readonly Dictionary<VRRig, RigStepTracker> _stepTrackers = new Dictionary<VRRig, RigStepTracker>();
        private readonly List<ActiveFootprint> _activePrints = new List<ActiveFootprint>();

        private static Texture2D _pawTexture;
        private static Shader _transparentShader;

        public static string GetCurrentColorName()
        {
            int idx = Mathf.Clamp(Plugin.FootprintColorIndex.Value, 0, ColorNames.Length - 1);
            return ColorNames[idx];
        }

        public static void ClearAllFootprints()
        {
            if (_instance == null) return;
            for (int i = 0; i < _instance._activePrints.Count; i++)
            {
                ActiveFootprint fp = _instance._activePrints[i];
                if (fp.Go != null) Destroy(fp.Go);
                if (fp.Mat != null) Destroy(fp.Mat);
            }
            _instance._activePrints.Clear();
        }

        private void Awake()
        {
            _instance = this;
        }

        private void OnDestroy()
        {
            ClearAllFootprints();
            if (_instance == this) _instance = null;
        }

        private void LateUpdate()
        {
            UpdateAndExpireFootprints();

            if (!Plugin.FootprintsEnabled.Value || !Plugin.LegsEnabled.Value)
            {
                return;
            }

            LegManager.FillTrackedFootSources(_sources);
            for (int i = 0; i < _sources.Count; i++)
            {
                LegManager.TrackedFootSource src = _sources[i];
                if (!src.Active || src.Rig == null) continue;

                if (!_stepTrackers.TryGetValue(src.Rig, out RigStepTracker tracker))
                {
                    tracker = new RigStepTracker();
                    _stepTrackers[src.Rig] = tracker;
                }

                int halfCycle = Mathf.FloorToInt(src.WalkPhase / Mathf.PI);
                if (!tracker.Initialized)
                {
                    tracker.LastHalfCycle = halfCycle;
                    tracker.Initialized = true;
                    continue;
                }

                if (halfCycle != tracker.LastHalfCycle && src.Speed > 0.35f)
                {
                    tracker.LastHalfCycle = halfCycle;
                    Transform foot = (halfCycle % 2 == 0) ? src.LeftFoot : src.RightFoot;
                    if (foot != null)
                    {
                        SpawnFootprintUnderFoot(src.Rig, foot, src.FurColor);
                    }
                }
            }
        }

        private void UpdateAndExpireFootprints()
        {
            float now = Time.time;
            for (int i = _activePrints.Count - 1; i >= 0; i--)
            {
                ActiveFootprint fp = _activePrints[i];
                float age = now - fp.SpawnTime;
                if (fp.Go == null || age >= FootprintLifetime)
                {
                    if (fp.Go != null) Destroy(fp.Go);
                    if (fp.Mat != null) Destroy(fp.Mat);
                    _activePrints.RemoveAt(i);
                    continue;
                }

                // Hold crisp visibility then fade cleanly over final 1.4s before disappearing at 5.0s
                float alphaMul = age < 3.6f ? 1f : Mathf.Clamp01(1f - ((age - 3.6f) / 1.4f));
                Color c = fp.BaseColor;
                c.a = fp.BaseColor.a * alphaMul;
                SetMatColor(fp.Mat, c);
            }
        }

        private void SpawnFootprintUnderFoot(VRRig rig, Transform foot, Color furColor)
        {
            var player = GorillaLocomotion.GTPlayer.Instance;
            int mask = player != null ? (int)player.locomotionEnabledLayers : ~0;

            Vector3 origin = foot.position + Vector3.up * 0.25f;
            if (!Physics.Raycast(origin, Vector3.down, out RaycastHit hit, 0.95f, mask))
            {
                return;
            }

            if (_activePrints.Count >= MaxActiveFootprints)
            {
                ActiveFootprint oldest = _activePrints[0];
                if (oldest.Go != null) Destroy(oldest.Go);
                if (oldest.Mat != null) Destroy(oldest.Mat);
                _activePrints.RemoveAt(0);
            }

            EnsurePawAssets();

            GameObject go = GameObject.CreatePrimitive(PrimitiveType.Quad);
            Destroy(go.GetComponent<Collider>());
            go.name = "GorillaLegs_Footprint";
            go.layer = 0;

            Vector3 fwd = Vector3.ProjectOnPlane(rig.transform.forward, hit.normal);
            if (fwd.sqrMagnitude < 0.001f)
            {
                fwd = Vector3.ProjectOnPlane(rig.transform.up, hit.normal);
            }
            if (fwd.sqrMagnitude < 0.001f)
            {
                fwd = Vector3.forward;
            }
            fwd.Normalize();

            go.transform.position = hit.point + hit.normal * 0.015f;
            go.transform.rotation = Quaternion.LookRotation(-hit.normal, fwd);
            go.transform.localScale = new Vector3(0.21f, 0.27f, 1f);

            Material mat = new Material(_transparentShader);
            mat.mainTexture = _pawTexture;
            if (mat.HasProperty("_BaseMap")) mat.SetTexture("_BaseMap", _pawTexture);
            if (mat.HasProperty("_MainTex")) mat.SetTexture("_MainTex", _pawTexture);

            Color baseColor = ResolvePrintColor(furColor);
            SetMatColor(mat, baseColor);

            Renderer rend = go.GetComponent<Renderer>();
            rend.sharedMaterial = mat;
            rend.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            rend.receiveShadows = false;

            _activePrints.Add(new ActiveFootprint
            {
                Go = go,
                Mat = mat,
                SpawnTime = Time.time,
                BaseColor = baseColor
            });
        }

        private static Color ResolvePrintColor(Color furColor)
        {
            int idx = Mathf.Clamp(Plugin.FootprintColorIndex.Value, 0, ColorNames.Length - 1);
            if (idx == 5)
            {
                return new Color(furColor.r, furColor.g, furColor.b, 0.88f);
            }
            return ColorPresets[idx];
        }

        private static void SetMatColor(Material mat, Color c)
        {
            if (mat == null) return;
            mat.color = c;
            if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", c);
            if (mat.HasProperty("_Color")) mat.SetColor("_Color", c);
        }

        private static void EnsurePawAssets()
        {
            if (_transparentShader == null)
            {
                _transparentShader = Shader.Find("Sprites/Default")
                    ?? Shader.Find("Universal Render Pipeline/Unlit")
                    ?? Shader.Find("Unlit/Transparent")
                    ?? Shader.Find("Standard");
            }

            if (_pawTexture != null) return;

            const int size = 64;
            _pawTexture = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };

            Color[] pixels = new Color[size * size];
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float nx = (x / (float)(size - 1)) * 2f - 1f;
                    float ny = (y / (float)(size - 1)) * 2f - 1f;

                    float a = 0f;
                    a = Mathf.Max(a, EllipseAlpha(nx, ny, 0.0f, -0.34f, 0.38f, 0.34f));  // heel pad
                    a = Mathf.Max(a, EllipseAlpha(nx, ny, -0.28f, 0.24f, 0.14f, 0.18f)); // toe 1
                    a = Mathf.Max(a, EllipseAlpha(nx, ny, 0.0f, 0.34f, 0.14f, 0.19f));   // toe 2
                    a = Mathf.Max(a, EllipseAlpha(nx, ny, 0.28f, 0.22f, 0.13f, 0.17f));  // toe 3
                    a = Mathf.Max(a, EllipseAlpha(nx, ny, -0.45f, -0.02f, 0.12f, 0.15f)); // thumb toe

                    pixels[y * size + x] = new Color(1f, 1f, 1f, a);
                }
            }

            _pawTexture.SetPixels(pixels);
            _pawTexture.Apply(false, true);
        }

        private static float EllipseAlpha(float x, float y, float cx, float cy, float rx, float ry)
        {
            float dx = (x - cx) / rx;
            float dy = (y - cy) / ry;
            float d = Mathf.Sqrt(dx * dx + dy * dy);
            return Mathf.Clamp01((1.0f - d) * 3.5f);
        }
    }
}
