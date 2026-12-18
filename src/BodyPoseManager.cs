using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using UnityEngine.XR;

namespace GorillaLegsJoystick
{
    /// <summary>
    /// Pre-update cleanup pass that restores every rig's clean un-posed transform BEFORE
    /// VRRig.Update(), LegManager.Update(), and FixedUpdate run — preventing remote dances
    /// from jittering, drifting, or corrupting leg-speed measurements.
    /// </summary>
    [DefaultExecutionOrder(-200)]
    public class PoseRestorePass : MonoBehaviour
    {
        private void Update()
        {
            BodyPoseManager.RestoreAllPendingStatic();
        }
    }

    /// <summary>
    /// Full body-tracking pose & emote driver running right after VRRig.LateUpdate:
    /// - Spider Pose: crouches torso low and drives BOTH physical arms + legs outward via thumbstick,
    ///   aligning both palms to the exact foot sole height (heels) with outward-splayed elbows.
    /// - Invisible/Ghost Menu Hands: renders subtle translucent orbs on GorillaTagger real VR hands so the Palm Menu remains clickable.
    /// - Emotes: Forward Roll, Backflip (fixed 3rd-person full 360° flip), Griddy, Floss, Moonwalk,
    ///   Robot, Take The L, and Breakdance Spin — all with B-button OFF-ONLY kill-switch and multiplayer sync.
    /// </summary>
    [DefaultExecutionOrder(500)]
    public class BodyPoseManager : MonoBehaviour
    {
        private static BodyPoseManager _instance;

        /// <summary>
        /// 0.25x slower speed multiplier applied to all dances EXCEPT Forward Roll (1) and Backflip (2).
        /// </summary>
        public const float DanceSpeedScale = 0.75f;
        private class ArmBoneCache
        {
            public bool Searched;
            public Transform HeadBone;
            public Transform LeftUpper, LeftForearm, LeftHand;
            public Transform RightUpper, RightForearm, RightHand;
        }

        private struct PoseTransformUndo
        {
            public Vector3 CleanPos;
            public Quaternion CleanRot;
            public Vector3 PosDelta;
            public Quaternion RotDelta;
            public Vector3 AppliedPos;
            public Quaternion AppliedRot;
            public bool Active;
        }

        private struct CleanYawState
        {
            public Vector3 FlatFwd;
            public bool Valid;
            public float LastSeenActiveTime;
        }

        private const float BackflipDuration = 1.0f;

        public const int EmoteCount = 9;
        public static readonly string[] EmoteNames = new[]
        {
            "None",
            "Forward Roll",
            "Backflip",
            "Griddy",
            "Floss",
            "Moonwalk",
            "Robot",
            "Take The L",
            "Breakdance Spin"
        };

        public static string GetEmoteName(int emoteId)
        {
            if (emoteId < 0 || emoteId >= EmoteNames.Length) return "None";
            return EmoteNames[emoteId];
        }

        private readonly Dictionary<VRRig, ArmBoneCache> _armCache = new Dictionary<VRRig, ArmBoneCache>();
        private readonly Dictionary<VRRig, PoseTransformUndo> _poseUndo = new Dictionary<VRRig, PoseTransformUndo>();
        private readonly Dictionary<VRRig, CleanYawState> _cleanYaws = new Dictionary<VRRig, CleanYawState>();
        private readonly List<VRRig> _undoKeys = new List<VRRig>();
        private readonly List<LegManager.RemotePoseSnapshot> _remoteSnapshots = new List<LegManager.RemotePoseSnapshot>();

        private GameObject _ghostLeftHand;
        private GameObject _ghostRightHand;
        private Material _ghostHandMat;

        private Transform _localLeftOverride;
        private Transform _localRightOverride;
        private Transform _savedLeftOverride;
        private Transform _savedRightOverride;
        private bool _localOverridesActive;

        private readonly Dictionary<VRRig, float> _remoteBackflipStart = new Dictionary<VRRig, float>();
        private readonly HashSet<VRRig> _remoteBackflipFinished = new HashSet<VRRig>();

        private struct RigCrawlState
        {
            public Vector3 LastPos;
            public float Phase;
            public float SmoothedSpeed;
            public bool Initialized;
        }
        private readonly Dictionary<VRRig, RigCrawlState> _crawlStates = new Dictionary<VRRig, RigCrawlState>();

        private bool _localHeadHidden;
        private Transform _hiddenHeadBone;
        private Vector3 _savedLocalHeadBoneScale = Vector3.one;
        private GameObject _hiddenHeadMeshObj;
        private bool _savedHeadMeshActive = true;
        private readonly List<Renderer> _hiddenHeadRenderers = new List<Renderer>();
        private bool _headMeshRefInit;
        private FieldInfo _headMeshField;
        private PropertyInfo _headMeshProp;

        private bool _wasBHeld;
        private bool _wasLocalBackflip;
        private float _localBackflipElapsed;

        private void Awake()
        {
            _instance = this;
        }

        public static void RestoreAllPendingStatic()
        {
            if (_instance != null)
            {
                _instance.RestoreAllPendingPoseUndos();
            }
        }

        private void Update()
        {
            // Safety undo in case PoseRestorePass isn't mounted (no-op if already undone this frame)
            RestoreAllPendingPoseUndos();

            bool bHeld = ReadBButtonHeld();
            bool bJustPressed = bHeld && !_wasBHeld;
            _wasBHeld = bHeld;

            // CRITICAL REQUIREMENT: Pressing B ONLY turns OFF active Emotes AND Spider Pose — NEVER turns them on.
            if (bJustPressed && (Plugin.ActiveEmote != 0 || Plugin.BodyPoseMode != 0))
            {
                Plugin.ActiveEmote = 0;
                Plugin.BodyPoseMode = 0;
                _wasLocalBackflip = false;
                _localBackflipElapsed = 0f;
                if (GorillaTagger.Instance != null)
                {
                    GorillaTagger.Instance.StartVibration(false, 0.14f, 0.04f);
                }
            }

            if (Plugin.ActiveEmote == 2)
            {
                if (!_wasLocalBackflip)
                {
                    _wasLocalBackflip = true;
                    _localBackflipElapsed = 0f;
                }
                _localBackflipElapsed += Time.deltaTime;
                if (_localBackflipElapsed >= BackflipDuration)
                {
                    Plugin.ActiveEmote = 0;
                    _wasLocalBackflip = false;
                    _localBackflipElapsed = 0f;
                }
            }
            else
            {
                _wasLocalBackflip = false;
                _localBackflipElapsed = 0f;
            }
        }

        private void RestoreAllPendingPoseUndos()
        {
            if (_poseUndo.Count == 0) return;
            _undoKeys.Clear();
            foreach (var kvp in _poseUndo)
            {
                _undoKeys.Add(kvp.Key);
            }
            for (int i = 0; i < _undoKeys.Count; i++)
            {
                VRRig rig = _undoKeys[i];
                if (rig == null)
                {
                    _poseUndo.Remove(rig);
                    _cleanYaws.Remove(rig);
                    _armCache.Remove(rig);
                    _remoteBackflipStart.Remove(rig);
                    _remoteBackflipFinished.Remove(rig);
                    continue;
                }

                PoseTransformUndo u = _poseUndo[rig];
                if (!u.Active) continue;

                // Tight restore: if nothing external moved the rig, snap back to exact CleanPos/CleanRot.
                // If Photon smoothly nudged it, undo only the applied delta so interpolation never drifts or fights.
                float posErrSq = (rig.transform.position - u.AppliedPos).sqrMagnitude;
                if (posErrSq < 0.0025f)
                {
                    rig.transform.position = u.CleanPos;
                }
                else if (posErrSq < 0.36f)
                {
                    rig.transform.position -= u.PosDelta;
                }

                float rotErr = Quaternion.Angle(rig.transform.rotation, u.AppliedRot);
                if (rotErr < 3.5f)
                {
                    rig.transform.rotation = u.CleanRot;
                }
                else if (rotErr < 22f)
                {
                    rig.transform.rotation = rig.transform.rotation * Quaternion.Inverse(u.RotDelta);
                }

                u.Active = false;
                _poseUndo[rig] = u;
            }
        }

        private void LateUpdate()
        {
            if (GorillaTagger.Instance == null) return;

            VRRig localRig = GorillaTagger.Instance.offlineVRRig;
            bool localSpiderActive = localRig != null && Plugin.BodyPoseMode == 1 && Plugin.ActiveEmote == 0;
            if (localRig != null)
            {
                if (Plugin.BodyPoseMode != 0 || Plugin.ActiveEmote != 0)
                {
                    ApplyBodyPoseToRig(
                        localRig,
                        Plugin.BodyPoseMode,
                        Plugin.ActiveEmote,
                        true,
                        JoystickLocomotion.CurrentStickSpeed,
                        JoystickLocomotion.SpiderCrawlPhase
                    );
                }
                else
                {
                    RestoreLocalHandOverrides(localRig);
                }
            }

            if (localSpiderActive)
            {
                HideLocalHeadForSpider(localRig);
            }
            else
            {
                RestoreLocalHeadVisibility();
            }

            UpdateInvisibleMenuHands(localRig != null && (Plugin.BodyPoseMode != 0 || Plugin.ActiveEmote != 0));

            if (Plugin.SyncMultiplayer.Value)
            {
                LegManager.FillRemotePoseSnapshots(_remoteSnapshots);
                for (int i = 0; i < _remoteSnapshots.Count; i++)
                {
                    var snap = _remoteSnapshots[i];
                    if (snap.Rig == null || snap.Rig == localRig || snap.Rig.isOfflineVRRig || !snap.Rig.gameObject.activeInHierarchy)
                        continue;

                    if (snap.EmoteId != 2)
                    {
                        _remoteBackflipStart.Remove(snap.Rig);
                        _remoteBackflipFinished.Remove(snap.Rig);
                    }

                    if (snap.PoseMode != 0 || snap.EmoteId != 0)
                    {
                        ApplyBodyPoseToRig(snap.Rig, snap.PoseMode, snap.EmoteId, false, snap.MoveSpeed, snap.CrawlPhase);
                    }
                    else
                    {
                        _cleanYaws.Remove(snap.Rig);
                    }
                }
            }
        }

        private void OnDestroy()
        {
            if (_instance == this) _instance = null;
            RestoreLocalHeadVisibility();
            RestoreAllPendingPoseUndos();
            if (GorillaTagger.Instance != null && GorillaTagger.Instance.offlineVRRig != null)
            {
                RestoreLocalHandOverrides(GorillaTagger.Instance.offlineVRRig);
            }
            if (_localLeftOverride != null) Destroy(_localLeftOverride.gameObject);
            if (_localRightOverride != null) Destroy(_localRightOverride.gameObject);
            if (_ghostLeftHand != null) Destroy(_ghostLeftHand);
            if (_ghostRightHand != null) Destroy(_ghostRightHand);
            if (_ghostHandMat != null) Destroy(_ghostHandMat);
        }

        private void HideLocalHeadForSpider(VRRig localRig)
        {
            if (localRig == null) return;

            if (!_armCache.TryGetValue(localRig, out ArmBoneCache cache))
            {
                cache = BuildArmBoneCache(localRig);
                _armCache[localRig] = cache;
            }

            if (!_localHeadHidden)
            {
                _localHeadHidden = true;
                _hiddenHeadRenderers.Clear();

                if (cache.HeadBone != null)
                {
                    _hiddenHeadBone = cache.HeadBone;
                    Vector3 s = cache.HeadBone.localScale;
                    _savedLocalHeadBoneScale = (s.sqrMagnitude < 0.0001f) ? Vector3.one : s;

                    Renderer[] childRends = cache.HeadBone.GetComponentsInChildren<Renderer>(true);
                    for (int i = 0; i < childRends.Length; i++)
                    {
                        Renderer r = childRends[i];
                        if (r != null && r.enabled && !(r is SkinnedMeshRenderer))
                        {
                            r.enabled = false;
                            _hiddenHeadRenderers.Add(r);
                        }
                    }
                }

                GameObject headMesh = TryGetHeadMeshObject(localRig);
                if (headMesh != null)
                {
                    _hiddenHeadMeshObj = headMesh;
                    _savedHeadMeshActive = headMesh.activeSelf;
                    headMesh.SetActive(false);
                }
            }

            // Re-enforce every LateUpdate after VRRig.LateUpdate so the local head never pops into the camera
            if (_hiddenHeadBone != null)
            {
                _hiddenHeadBone.localScale = new Vector3(0.0001f, 0.0001f, 0.0001f);
            }
            if (_hiddenHeadMeshObj != null && _hiddenHeadMeshObj.activeSelf)
            {
                _hiddenHeadMeshObj.SetActive(false);
            }
        }

        private void RestoreLocalHeadVisibility()
        {
            if (!_localHeadHidden) return;

            if (_hiddenHeadBone != null)
            {
                _hiddenHeadBone.localScale = _savedLocalHeadBoneScale;
            }
            if (_hiddenHeadMeshObj != null)
            {
                _hiddenHeadMeshObj.SetActive(_savedHeadMeshActive);
            }
            for (int i = 0; i < _hiddenHeadRenderers.Count; i++)
            {
                if (_hiddenHeadRenderers[i] != null)
                {
                    _hiddenHeadRenderers[i].enabled = true;
                }
            }

            _hiddenHeadRenderers.Clear();
            _hiddenHeadBone = null;
            _hiddenHeadMeshObj = null;
            _localHeadHidden = false;
        }

        private GameObject TryGetHeadMeshObject(VRRig rig)
        {
            if (rig == null) return null;
            if (!_headMeshRefInit)
            {
                _headMeshRefInit = true;
                const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
                Type t = rig.GetType();
                _headMeshField = t.GetField("headMesh", flags);
                _headMeshProp = t.GetProperty("headMesh", flags);
            }
            try
            {
                if (_headMeshField != null && _headMeshField.FieldType == typeof(GameObject))
                    return _headMeshField.GetValue(rig) as GameObject;
                if (_headMeshProp != null && _headMeshProp.CanRead && _headMeshProp.PropertyType == typeof(GameObject))
                    return _headMeshProp.GetValue(rig) as GameObject;
            }
            catch { }
            return null;
        }

        private void EnsureLocalOverrideTargets()
        {
            if (_localLeftOverride == null)
            {
                var lObj = new GameObject("GorillaLegs_LeftPoseOverride");
                DontDestroyOnLoad(lObj);
                _localLeftOverride = lObj.transform;
            }
            if (_localRightOverride == null)
            {
                var rObj = new GameObject("GorillaLegs_RightPoseOverride");
                DontDestroyOnLoad(rObj);
                _localRightOverride = rObj.transform;
            }
        }

        private void ApplyLocalHandOverrides(VRRig localRig, Vector3 leftPos, Quaternion leftRot, Vector3 rightPos, Quaternion rightRot)
        {
            EnsureLocalOverrideTargets();
            if (!_localOverridesActive)
            {
                _savedLeftOverride = localRig.leftHand != null ? localRig.leftHand.overrideTarget : null;
                _savedRightOverride = localRig.rightHand != null ? localRig.rightHand.overrideTarget : null;
                _localOverridesActive = true;
            }

            _localLeftOverride.position = leftPos;
            _localLeftOverride.rotation = leftRot;
            _localRightOverride.position = rightPos;
            _localRightOverride.rotation = rightRot;

            if (localRig.leftHand != null) localRig.leftHand.overrideTarget = _localLeftOverride;
            if (localRig.rightHand != null) localRig.rightHand.overrideTarget = _localRightOverride;
        }

        private void RestoreLocalHandOverrides(VRRig localRig)
        {
            if (!_localOverridesActive || localRig == null) return;
            if (localRig.leftHand != null) localRig.leftHand.overrideTarget = _savedLeftOverride;
            if (localRig.rightHand != null) localRig.rightHand.overrideTarget = _savedRightOverride;
            _localOverridesActive = false;
        }

        private static bool ReadBButtonHeld()
        {
            var poller = ControllerInputPoller.instance;
            if (poller != null && poller.rightControllerSecondaryButton)
                return true;

            InputDevice rightDev = InputDevices.GetDeviceAtXRNode(XRNode.RightHand);
            if (rightDev.isValid && rightDev.TryGetFeatureValue(CommonUsages.secondaryButton, out bool bBtn) && bBtn)
                return true;

            if (BepInEx.UnityInput.Current.GetKey(KeyCode.B))
                return true;

            return false;
        }

        private void UpdateInvisibleMenuHands(bool poseOverridesArms)
        {
            bool showGhost = poseOverridesArms && Plugin.InvisibleMenuHands.Value && GorillaTagger.Instance != null;

            if (!showGhost)
            {
                if (_ghostLeftHand != null && _ghostLeftHand.activeSelf) _ghostLeftHand.SetActive(false);
                if (_ghostRightHand != null && _ghostRightHand.activeSelf) _ghostRightHand.SetActive(false);
                return;
            }

            EnsureGhostHandsCreated();

            Transform realLeft = GorillaTagger.Instance.leftHandTransform;
            Transform realRight = GorillaTagger.Instance.rightHandTransform;

            if (_ghostLeftHand != null && realLeft != null)
            {
                if (!_ghostLeftHand.activeSelf) _ghostLeftHand.SetActive(true);
                _ghostLeftHand.transform.position = realLeft.position;
                _ghostLeftHand.transform.rotation = realLeft.rotation;
            }
            if (_ghostRightHand != null && realRight != null)
            {
                if (!_ghostRightHand.activeSelf) _ghostRightHand.SetActive(true);
                _ghostRightHand.transform.position = realRight.position;
                _ghostRightHand.transform.rotation = realRight.rotation;
            }
        }

        private void EnsureGhostHandsCreated()
        {
            if (_ghostLeftHand != null) return;

            Shader transparentShader = Shader.Find("Sprites/Default") ?? Shader.Find("Unlit/Transparent") ?? Shader.Find("Standard");
            _ghostHandMat = new Material(transparentShader)
            {
                color = new Color(0.36f, 0.92f, 0.85f, 0.36f)
            };

            _ghostLeftHand = CreateGhostHandObj("GorillaLegs_InvisibleLeftHand");
            _ghostRightHand = CreateGhostHandObj("GorillaLegs_InvisibleRightHand");
        }

        private GameObject CreateGhostHandObj(string objName)
        {
            GameObject go = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            Destroy(go.GetComponent<Collider>());
            go.name = objName;
            go.layer = 0;
            DontDestroyOnLoad(go);
            go.transform.localScale = new Vector3(0.085f, 0.065f, 0.11f);
            go.GetComponent<Renderer>().sharedMaterial = _ghostHandMat;
            return go;
        }

        private void ApplyBodyPoseToRig(VRRig rig, int poseMode, int emoteId, bool isLocal, float moveSpeed, float crawlPhase)
        {
            if (poseMode == 0 && emoteId == 0) return;

            // For remote backflips: once a full 1.0s 360° flip finishes, leave the player cleanly upright
            // even if Photon CustomProperties still briefly carry emoteId == 2.
            if (!isLocal && emoteId == 2)
            {
                if (_remoteBackflipFinished.Contains(rig))
                {
                    if (poseMode == 0) return;
                    emoteId = 0;
                }
            }

            Transform rigRoot = rig.transform;
            Vector3 basePos = rigRoot.position;
            Quaternion baseRot = rigRoot.rotation;

            // Compute a stable un-posed upright yaw (on remote rigs, keep locked if Photon didn't supply fresh rotation)
            Vector3 flatFwd = Vector3.ProjectOnPlane(baseRot * Vector3.forward, Vector3.up);
            if (flatFwd.sqrMagnitude > 0.01f)
            {
                flatFwd.Normalize();
            }
            else
            {
                flatFwd = Vector3.forward;
            }

            if (!isLocal)
            {
                if (_cleanYaws.TryGetValue(rig, out CleanYawState cy) && cy.Valid && (Time.time - cy.LastSeenActiveTime) < 0.25f)
                {
                    // Gently follow real player turning while rejecting wild frame-to-frame spin spikes
                    float yawDelta = Vector3.Angle(cy.FlatFwd, flatFwd);
                    if (yawDelta < 45f)
                    {
                        flatFwd = Vector3.Slerp(cy.FlatFwd, flatFwd, Mathf.Clamp01(Time.deltaTime * 10f)).normalized;
                    }
                    else
                    {
                        flatFwd = cy.FlatFwd;
                    }
                }
                _cleanYaws[rig] = new CleanYawState
                {
                    FlatFwd = flatFwd,
                    Valid = true,
                    LastSeenActiveTime = Time.time
                };
            }

            Vector3 flatRight = Vector3.Cross(Vector3.up, flatFwd).normalized;
            Quaternion uprightYaw = Quaternion.LookRotation(flatFwd, Vector3.up);

            Vector3 fwd = rigRoot.forward;
            Vector3 right = rigRoot.right;
            Vector3 up = Vector3.up;

            Vector3 leftHandWorld = rigRoot.position;
            Vector3 rightHandWorld = rigRoot.position;
            Quaternion leftHandRot = rigRoot.rotation;
            Quaternion rightHandRot = rigRoot.rotation;
            Quaternion targetHeadRot = rigRoot.rotation;
            bool isSpiderPose = false;
            bool isBackflip = false;

            if (emoteId == 1)
            {
                // Emote 1: Forward Roll (continuous 360 forward somersault)
                float t = (Time.time * 1.45f) % 1f;
                float hop = Mathf.Sin(t * Mathf.PI) * 0.22f;
                rigRoot.position = basePos + Vector3.up * (-0.12f + hop);
                rigRoot.rotation = uprightYaw * Quaternion.Euler(t * 360f, 0f, 0f);
                fwd = rigRoot.forward; right = rigRoot.right; up = rigRoot.up;

                leftHandWorld = rigRoot.position - right * 0.26f + fwd * 0.26f - up * 0.20f;
                rightHandWorld = rigRoot.position + right * 0.26f + fwd * 0.26f - up * 0.20f;
                leftHandRot = rigRoot.rotation * Quaternion.Euler(45f, 0f, 0f);
                rightHandRot = rigRoot.rotation * Quaternion.Euler(45f, 0f, 0f);
                targetHeadRot = rigRoot.rotation * Quaternion.Euler(22f, 0f, 0f);
            }
            else if (emoteId == 2)
            {
                // Emote 2: Full 360° Backflip (1.00s per flip, smooth upright landing for both local & remote)
                isBackflip = true;
                float t;
                if (isLocal)
                {
                    t = Mathf.Clamp01(_localBackflipElapsed / BackflipDuration);
                }
                else
                {
                    if (!_remoteBackflipStart.TryGetValue(rig, out float startT))
                    {
                        startT = Time.time;
                        _remoteBackflipStart[rig] = startT;
                    }
                    t = (Time.time - startT) / BackflipDuration;
                    if (t >= 1.0f)
                    {
                        _remoteBackflipFinished.Add(rig);
                        return;
                    }
                    t = Mathf.Clamp01(t);
                }

                float apex = Mathf.Sin(t * Mathf.PI) * 0.85f;
                float tuck = Mathf.Sin(t * Mathf.PI);

                // Always spin cleanly around the horizontal upright yaw so remote rigs never skew or get stuck inverted
                rigRoot.position = basePos + Vector3.up * apex;
                rigRoot.rotation = uprightYaw * Quaternion.Euler(-(t * 360f), 0f, 0f);
                fwd = rigRoot.forward; right = rigRoot.right; up = rigRoot.up;

                leftHandWorld = rigRoot.position - right * 0.34f + fwd * (0.22f * tuck) + up * (0.14f * tuck - 0.14f);
                rightHandWorld = rigRoot.position + right * 0.34f + fwd * (0.22f * tuck) + up * (0.14f * tuck - 0.14f);
                leftHandRot = rigRoot.rotation * Quaternion.Euler(-25f * tuck, 0f, -20f);
                rightHandRot = rigRoot.rotation * Quaternion.Euler(-25f * tuck, 0f, 20f);
                targetHeadRot = rigRoot.rotation * Quaternion.Euler(-14f * tuck, 0f, 0f);
            }
            else if (emoteId == 3)
            {
                // Emote 3: Griddy (0.75x dance speed — heel-bounce + swinging arms & eye-frame gesture)
                float beat = Time.time * (7.2f * DanceSpeedScale);
                float bounce = Mathf.Abs(Mathf.Sin(beat)) * 0.085f;
                float sway = Mathf.Sin(beat) * 0.10f;
                float frameCycle = Mathf.Max(0f, Mathf.Sin(Time.time * (3.6f * DanceSpeedScale)));
                float swing = Mathf.Sin(beat) * 0.34f * (1f - frameCycle);

                rigRoot.position = basePos + Vector3.up * bounce;
                rigRoot.rotation = uprightYaw * Quaternion.Euler(12f, sway * 38f, Mathf.Cos(beat) * 4f);
                fwd = rigRoot.forward; right = rigRoot.right; up = rigRoot.up;

                leftHandWorld = rigRoot.position - right * (0.24f + frameCycle * 0.06f) + fwd * (0.34f + swing) + up * (0.04f + frameCycle * 0.24f);
                rightHandWorld = rigRoot.position + right * (0.24f + frameCycle * 0.06f) + fwd * (0.34f - swing) + up * (0.04f + frameCycle * 0.24f);
                leftHandRot = rigRoot.rotation * Quaternion.Euler(20f, 15f, -35f * frameCycle);
                rightHandRot = rigRoot.rotation * Quaternion.Euler(20f, -15f, 35f * frameCycle);
                targetHeadRot = rigRoot.rotation * Quaternion.Euler(-10f, 0f, 0f);
            }
            else if (emoteId == 4)
            {
                // Emote 4: Floss (0.75x dance speed — rapid hip sway with opposing straight arms sweeping front & back)
                float beat = Time.time * (8.4f * DanceSpeedScale);
                float sway = Mathf.Sin(beat);
                float armSweep = Mathf.Sin(beat);
                float passFront = Mathf.Cos(beat) >= 0f ? 1f : -1f;

                rigRoot.position = basePos + Vector3.up * (Mathf.Abs(Mathf.Cos(beat)) * 0.04f);
                rigRoot.rotation = uprightYaw * Quaternion.Euler(4f, sway * 16f, -sway * 12f);
                fwd = rigRoot.forward; right = rigRoot.right; up = rigRoot.up;

                float armX = armSweep * 0.40f;
                float zOff = 0.26f * passFront;
                leftHandWorld = rigRoot.position + right * (armX - 0.14f) + fwd * zOff - up * 0.12f;
                rightHandWorld = rigRoot.position + right * (armX + 0.14f) + fwd * (-zOff * 0.90f) - up * 0.12f;
                leftHandRot = rigRoot.rotation * Quaternion.Euler(12f * passFront, 0f, -armSweep * 24f);
                rightHandRot = rigRoot.rotation * Quaternion.Euler(-12f * passFront, 0f, -armSweep * 24f);
                targetHeadRot = rigRoot.rotation * Quaternion.Euler(4f, -sway * 12f, sway * 6f);
            }
            else if (emoteId == 5)
            {
                // Emote 5: Moonwalk (0.75x dance speed — slick tilted back-glide sway with hat-tip & hip-pop hands)
                float t = Time.time * (3.8f * DanceSpeedScale);
                float glide = Mathf.Sin(t);
                float bob = (1f - Mathf.Cos(t * 2f)) * 0.025f;
                float tip = Mathf.Max(0f, Mathf.Sin(t * 0.5f));

                rigRoot.position = basePos + Vector3.up * bob - flatFwd * (glide * 0.10f);
                rigRoot.rotation = uprightYaw * Quaternion.Euler(-8f, -glide * 12f, Mathf.Sin(t) * 5f);
                fwd = rigRoot.forward; right = rigRoot.right; up = rigRoot.up;

                leftHandWorld = rigRoot.position - right * 0.28f + fwd * (0.14f - glide * 0.16f) + up * (-0.06f + Mathf.Abs(glide) * 0.08f);
                rightHandWorld = rigRoot.position + right * (0.24f - tip * 0.08f) + fwd * (0.22f + tip * 0.12f) + up * (0.04f + tip * 0.28f);
                leftHandRot = rigRoot.rotation * Quaternion.Euler(10f, 0f, -20f);
                rightHandRot = rigRoot.rotation * Quaternion.Euler(-35f * tip, -15f, 25f * tip);
                targetHeadRot = rigRoot.rotation * Quaternion.Euler(12f, glide * 10f, 0f);
            }
            else if (emoteId == 6)
            {
                // Emote 6: Robot (0.75x dance speed — crisp mechanical ticks, smoothly damped to stop remote jitter)
                float phase = Time.time * (3.2f * DanceSpeedScale);
                int step = Mathf.FloorToInt(phase) % 4;
                int prevStep = (step + 3) % 4;
                float blend = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(Mathf.Repeat(phase, 1f) * 6.5f));

                float yaw = Mathf.Lerp(RobotYaw(prevStep), RobotYaw(step), blend);
                float tilt = Mathf.Lerp(RobotTilt(prevStep), RobotTilt(step), blend);

                rigRoot.position = basePos + Vector3.up * (Mathf.Sin(blend * Mathf.PI) * 0.018f);
                rigRoot.rotation = uprightYaw * Quaternion.Euler(0f, yaw, tilt);
                fwd = rigRoot.forward; right = rigRoot.right; up = rigRoot.up;

                float lUp = Mathf.Lerp(RobotLeftUp(prevStep), RobotLeftUp(step), blend);
                float rUp = Mathf.Lerp(RobotRightUp(prevStep), RobotRightUp(step), blend);
                float lFwd = Mathf.Lerp(prevStep == 1 ? 0.40f : 0.28f, step == 1 ? 0.40f : 0.28f, blend);
                float rFwd = Mathf.Lerp(prevStep == 3 ? 0.40f : 0.28f, step == 3 ? 0.40f : 0.28f, blend);

                leftHandWorld = rigRoot.position - right * 0.34f + fwd * lFwd + up * lUp;
                rightHandWorld = rigRoot.position + right * 0.34f + fwd * rFwd + up * rUp;
                leftHandRot = rigRoot.rotation * Quaternion.Euler(Mathf.Lerp(prevStep == 1 ? -75f : 0f, step == 1 ? -75f : 0f, blend), 0f, 0f);
                rightHandRot = rigRoot.rotation * Quaternion.Euler(Mathf.Lerp(prevStep == 3 ? -75f : 0f, step == 3 ? -75f : 0f, blend), 0f, 0f);
                targetHeadRot = rigRoot.rotation * Quaternion.Euler(
                    Mathf.Lerp(prevStep == 2 ? -10f : 4f, step == 2 ? -10f : 4f, blend),
                    Mathf.Lerp(prevStep == 1 ? 22f : (prevStep == 3 ? -22f : 0f), step == 1 ? 22f : (step == 3 ? -22f : 0f), blend),
                    0f
                );
            }
            else if (emoteId == 7)
            {
                // Emote 7: Take The L (0.75x dance speed — bouncy hop with L on forehead & left hand at hip)
                float beat = Time.time * (7.6f * DanceSpeedScale);
                float bounce = Mathf.Abs(Mathf.Sin(beat)) * 0.095f;
                float rock = Mathf.Sin(beat) * 8f;

                rigRoot.position = basePos + Vector3.up * bounce;
                rigRoot.rotation = uprightYaw * Quaternion.Euler(-5f, Mathf.Sin(beat) * 12f, rock);
                fwd = rigRoot.forward; right = rigRoot.right; up = rigRoot.up;

                leftHandWorld = rigRoot.position - right * 0.28f + fwd * 0.12f - up * 0.14f;
                rightHandWorld = rigRoot.position + right * 0.12f + fwd * 0.22f + up * (0.34f + Mathf.Sin(beat * 0.5f) * 0.035f);
                leftHandRot = rigRoot.rotation * Quaternion.Euler(0f, 20f, -35f);
                rightHandRot = rigRoot.rotation * Quaternion.Euler(-25f, -30f, 18f);
                targetHeadRot = rigRoot.rotation * Quaternion.Euler(-5f, -rock * 0.5f, rock * 0.4f);
            }
            else if (emoteId == 8)
            {
                // Emote 8: Breakdance Spin (0.75x dance speed — smooth crouched 360° windmill spin)
                float spinAngle = (Time.time * (320f * DanceSpeedScale)) % 360f;
                float flareWave = Mathf.Sin(Time.time * (7.0f * DanceSpeedScale));
                float rigScale = Mathf.Clamp(Mathf.Abs(rigRoot.lossyScale.y), 0.25f, 5.00f);

                rigRoot.position = basePos + Vector3.up * (-0.22f * rigScale + Mathf.Abs(flareWave) * 0.06f * rigScale);
                rigRoot.rotation = uprightYaw * Quaternion.Euler(36f, spinAngle, 12f * flareWave);
                fwd = rigRoot.forward; right = rigRoot.right; up = rigRoot.up;

                leftHandWorld = rigRoot.position - right * (0.44f * rigScale) + fwd * (0.26f * rigScale) - up * (0.12f * rigScale);
                rightHandWorld = rigRoot.position + right * (0.44f * rigScale) + fwd * (0.10f * rigScale) + up * ((0.16f + flareWave * 0.10f) * rigScale);
                leftHandRot = rigRoot.rotation * Quaternion.Euler(30f, 0f, -20f);
                rightHandRot = rigRoot.rotation * Quaternion.Euler(-20f, 0f, 40f);
                targetHeadRot = rigRoot.rotation * Quaternion.Euler(-14f, 0f, 0f);
            }
            else if (poseMode == 1)
            {
                // Spider Pose: horizontal tabletop torso facing ground (~78deg pitch),
                // BOTH hands planted flush on the EXACT same floor Y height as the feet/heels,
                // elbows bowed symmetrically OUTWARD with wide alternating spider-crawl strokes.
                isSpiderPose = true;

                float rigScale = Mathf.Clamp(Mathf.Abs(rigRoot.lossyScale.y), 0.25f, 5.00f);

                // Track real horizontal rig velocity too so crawling animates from thumbstick, momentum, or body motion
                if (!_crawlStates.TryGetValue(rig, out RigCrawlState cs) || !cs.Initialized)
                {
                    cs = new RigCrawlState { LastPos = basePos, Phase = crawlPhase, SmoothedSpeed = 0f, Initialized = true };
                }
                Vector3 horizDelta = basePos - cs.LastPos;
                horizDelta.y = 0f;
                cs.LastPos = basePos;
                float dt = Mathf.Max(Time.deltaTime, 0.0001f);
                float measuredSpeed = horizDelta.magnitude / dt;
                if (measuredSpeed > 40f) measuredSpeed = 0f; // ignore teleports
                float rawSpeed = Mathf.Max(moveSpeed, measuredSpeed);
                cs.SmoothedSpeed = Mathf.Lerp(cs.SmoothedSpeed, rawSpeed, Mathf.Clamp01(dt * 12f));

                if (rawSpeed > 0.08f)
                {
                    float phaseSpeed = Mathf.Clamp(rawSpeed, 0.5f, 18f) * (3.2f / Mathf.Max(0.45f, Mathf.Min(rigScale, 2.0f)));
                    cs.Phase += phaseSpeed * dt;
                }
                _crawlStates[rig] = cs;

                float activeSpeed = cs.SmoothedSpeed;
                float activePhase = isLocal && moveSpeed > 0.15f ? crawlPhase : cs.Phase;
                if (isLocal && moveSpeed > 0.15f)
                {
                    cs.Phase = activePhase;
                    _crawlStates[rig] = cs;
                }

                float moveBlend = Mathf.Clamp01(activeSpeed / 1.4f);
                float lStride = Mathf.Sin(activePhase + Mathf.PI) * 0.30f * rigScale * moveBlend;
                float rStride = Mathf.Sin(activePhase) * 0.30f * rigScale * moveBlend;
                float lLift = Mathf.Max(0f, Mathf.Cos(activePhase + Mathf.PI)) * moveBlend;
                float rLift = Mathf.Max(0f, Mathf.Cos(activePhase)) * moveBlend;

                // Determine exact world Y height of the rendered foot soles (heels)
                float footSoleY = basePos.y - 0.56f * rigScale;
                if (LegManager.TryGetRigFootSoleY(rig, out float exactSoleY))
                {
                    footSoleY = exactSoleY;
                }

                // Crouch torso cleanly so shoulders sit comfortably above the palms with elbow bend headroom
                float desiredTorsoY = footSoleY + 0.44f * rigScale;
                float crouchY = Mathf.Clamp(desiredTorsoY - basePos.y, -0.48f * rigScale, 0.06f * rigScale);
                float bob = Mathf.Abs(Mathf.Sin(activePhase)) * 0.035f * rigScale * moveBlend;
                Vector3 crouchedRootPos = new Vector3(basePos.x, basePos.y + crouchY + bob, basePos.z);

                rigRoot.position = crouchedRootPos;
                rigRoot.rotation = uprightYaw * Quaternion.Euler(
                    78f + Mathf.Sin(activePhase * 2f) * 3f * moveBlend,
                    Mathf.Sin(activePhase) * 7f * moveBlend,
                    Mathf.Cos(activePhase) * 5f * moveBlend
                );

                // Keep hand anchors inside comfortable IK reach so elbows visibly bend & sweep like spider legs
                float handBaseY = footSoleY + 0.045f * rigScale;
                float sideReach = 0.56f * rigScale;
                float fwdReach = 0.40f * rigScale;

                leftHandWorld = new Vector3(
                    basePos.x - flatRight.x * (sideReach + lLift * 0.14f * rigScale) + flatFwd.x * (fwdReach + lStride),
                    handBaseY + lLift * 0.26f * rigScale,
                    basePos.z - flatRight.z * (sideReach + lLift * 0.14f * rigScale) + flatFwd.z * (fwdReach + lStride)
                );
                rightHandWorld = new Vector3(
                    basePos.x + flatRight.x * (sideReach + rLift * 0.14f * rigScale) + flatFwd.x * (fwdReach + rStride),
                    handBaseY + rLift * 0.26f * rigScale,
                    basePos.z + flatRight.z * (sideReach + rLift * 0.14f * rigScale) + flatFwd.z * (fwdReach + rStride)
                );

                leftHandRot = uprightYaw * Quaternion.Euler(lLift * -18f, 0f, 0f);
                rightHandRot = uprightYaw * Quaternion.Euler(rLift * -18f, 0f, 0f);
                targetHeadRot = uprightYaw * Quaternion.Euler(8f, 0f, 0f);
            }

            _poseUndo[rig] = new PoseTransformUndo
            {
                CleanPos = basePos,
                CleanRot = baseRot,
                PosDelta = rigRoot.position - basePos,
                RotDelta = Quaternion.Inverse(baseRot) * rigRoot.rotation,
                AppliedPos = rigRoot.position,
                AppliedRot = rigRoot.rotation,
                Active = true
            };

            if (isLocal)
            {
                ApplyLocalHandOverrides(rig, leftHandWorld, leftHandRot, rightHandWorld, rightHandRot);

                // Keep local VRMap rigTargets & hand transforms synchronized
                if (rig.head != null && rig.head.rigTarget != null)
                {
                    rig.head.rigTarget.rotation = targetHeadRot;
                }
                if (rig.leftHand != null && rig.leftHand.rigTarget != null)
                {
                    rig.leftHand.rigTarget.position = leftHandWorld;
                    rig.leftHand.rigTarget.rotation = leftHandRot;
                }
                if (rig.rightHand != null && rig.rightHand.rigTarget != null)
                {
                    rig.rightHand.rigTarget.position = rightHandWorld;
                    rig.rightHand.rigTarget.rotation = rightHandRot;
                }
                if (rig.leftHandTransform != null)
                {
                    rig.leftHandTransform.position = leftHandWorld;
                    rig.leftHandTransform.rotation = leftHandRot;
                }
                if (rig.rightHandTransform != null)
                {
                    rig.rightHandTransform.position = rightHandWorld;
                    rig.rightHandTransform.rotation = rightHandRot;
                }
            }

            // Solve skeleton head + true upper_arm -> forearm -> hand two-bone IK cleanly AFTER VRRig.LateUpdate
            // (On remote rigs we never poison VRRig's networked rigTarget fields.)
            SolveRigArmAndHeadBones(
                rig,
                targetHeadRot,
                leftHandWorld,
                leftHandRot,
                rightHandWorld,
                rightHandRot,
                flatFwd,
                flatRight,
                isSpiderPose,
                isBackflip
            );
        }

        private static float RobotYaw(int step)
        {
            return step == 1 ? 22f : (step == 3 ? -22f : 0f);
        }

        private static float RobotTilt(int step)
        {
            return step == 1 ? -6f : (step == 3 ? 6f : 0f);
        }

        private static float RobotLeftUp(int step)
        {
            return (step == 0 || step == 2) ? 0.16f : (step == 1 ? 0.28f : -0.04f);
        }

        private static float RobotRightUp(int step)
        {
            return (step == 0 || step == 2) ? 0.16f : (step == 3 ? 0.28f : -0.04f);
        }

        private void SolveRigArmAndHeadBones(
            VRRig rig,
            Quaternion headRot,
            Vector3 targetL,
            Quaternion rotL,
            Vector3 targetR,
            Quaternion rotR,
            Vector3 flatFwd,
            Vector3 flatRight,
            bool isSpiderPose,
            bool isBackflip)
        {
            if (!_armCache.TryGetValue(rig, out ArmBoneCache cache))
            {
                cache = BuildArmBoneCache(rig);
                _armCache[rig] = cache;
            }

            if (cache.HeadBone != null)
            {
                cache.HeadBone.rotation = headRot;
            }

            Vector3 poleL;
            Vector3 poleR;

            if (isSpiderPose)
            {
                // Outward-splayed elbows (wider than vertical so arms NEVER arch over the head)
                poleL = (-flatRight * 1.15f + Vector3.up * 0.45f - flatFwd * 0.25f).normalized;
                poleR = (flatRight * 1.15f + Vector3.up * 0.45f - flatFwd * 0.25f).normalized;
            }
            else if (isBackflip)
            {
                // Symmetrical tucked elbows during 360° backflip
                poleL = (-rig.transform.right * 0.90f - rig.transform.up * 0.45f - rig.transform.forward * 0.35f).normalized;
                poleR = (rig.transform.right * 0.90f - rig.transform.up * 0.45f - rig.transform.forward * 0.35f).normalized;
            }
            else
            {
                poleL = (-rig.transform.forward - rig.transform.right * 0.45f).normalized;
                poleR = (-rig.transform.forward + rig.transform.right * 0.45f).normalized;
            }

            ApplyTwoBoneArmIK(cache.LeftUpper, cache.LeftForearm, cache.LeftHand, targetL, rotL, poleL, isSpiderPose);
            ApplyTwoBoneArmIK(cache.RightUpper, cache.RightForearm, cache.RightHand, targetR, rotR, poleR, isSpiderPose);
        }

        private static ArmBoneCache BuildArmBoneCache(VRRig rig)
        {
            var cache = new ArmBoneCache { Searched = true };

            Transform bodyRoot = rig.transform.Find("gorilla_new/rig/body")
                ?? rig.transform.Find("GorillaMesh/rig/body")
                ?? rig.transform.Find("gorilla/rig/body")
                ?? rig.transform.Find("rig/body");

            if (bodyRoot != null)
            {
                cache.HeadBone = bodyRoot.Find("head");
            }

            Transform searchRoot = bodyRoot != null ? bodyRoot : rig.transform;
            Transform[] transforms = searchRoot.GetComponentsInChildren<Transform>(true);

            // Step 1: Locate true upper_arm bones (prioritizing direct skeleton bones over shoulder clavicles)
            Transform leftShoulderFallback = null;
            Transform rightShoulderFallback = null;

            for (int i = 0; i < transforms.Length; i++)
            {
                Transform t = transforms[i];
                string n = t.name.ToLowerInvariant();

                if (cache.HeadBone == null && n == "head" && t.GetComponent<Collider>() == null)
                {
                    cache.HeadBone = t;
                    continue;
                }

                if (IsIgnoredBoneName(n)) continue;

                bool isLeft = IsLeftBoneName(n);
                bool isRight = IsRightBoneName(n);
                if (!isLeft && !isRight) continue;

                if (n.Contains("upper_arm") || n.Contains("upperarm"))
                {
                    if (isLeft && cache.LeftUpper == null) cache.LeftUpper = t;
                    if (isRight && cache.RightUpper == null) cache.RightUpper = t;
                }
                else if (n.Contains("shoulder"))
                {
                    if (isLeft && leftShoulderFallback == null) leftShoulderFallback = t;
                    if (isRight && rightShoulderFallback == null) rightShoulderFallback = t;
                }
            }

            if (cache.LeftUpper == null) cache.LeftUpper = leftShoulderFallback;
            if (cache.RightUpper == null) cache.RightUpper = rightShoulderFallback;

            // Step 2: Walk STRICTLY inside each upper_arm's own child hierarchy so we NEVER bind an unrelated hand target/collider
            if (cache.LeftUpper != null)
            {
                cache.LeftForearm = FindDescendantBone(cache.LeftUpper, "forearm", "lower_arm", "lowerarm");
                if (cache.LeftForearm != null)
                {
                    cache.LeftHand = FindDescendantBone(cache.LeftForearm, "hand", "wrist", null);
                }
            }

            if (cache.RightUpper != null)
            {
                cache.RightForearm = FindDescendantBone(cache.RightUpper, "forearm", "lower_arm", "lowerarm");
                if (cache.RightForearm != null)
                {
                    cache.RightHand = FindDescendantBone(cache.RightForearm, "hand", "wrist", null);
                }
            }

            return cache;
        }

        private static bool IsLeftBoneName(string n)
        {
            return n.EndsWith(".l") || n.EndsWith("_l") || n.Contains("left");
        }

        private static bool IsRightBoneName(string n)
        {
            return n.EndsWith(".r") || n.EndsWith("_r") || n.Contains("right");
        }

        private static bool IsIgnoredBoneName(string n)
        {
            return n.Contains("target") || n.Contains("override") || n.Contains("follower")
                || n.Contains("collider") || n.Contains("trigger")
                || n.Contains("index") || n.Contains("thumb") || n.Contains("middle")
                || n.Contains("ring") || n.Contains("pinky")
                || n.Contains("cosmetic") || n.Contains("holdable") || n.Contains("badge") || n.Contains("watch");
        }

        private static Transform FindDescendantBone(Transform parent, string keyA, string keyB, string keyC)
        {
            Transform[] children = parent.GetComponentsInChildren<Transform>(true);
            for (int i = 0; i < children.Length; i++)
            {
                Transform t = children[i];
                if (t == parent) continue;
                string n = t.name.ToLowerInvariant();
                if (IsIgnoredBoneName(n)) continue;
                if ((keyA != null && n.Contains(keyA)) ||
                    (keyB != null && n.Contains(keyB)) ||
                    (keyC != null && n.Contains(keyC)))
                {
                    return t;
                }
            }
            return null;
        }

        private static void ApplyTwoBoneArmIK(
            Transform upper,
            Transform forearm,
            Transform hand,
            Vector3 targetPos,
            Quaternion handRot,
            Vector3 poleHint,
            bool keepNaturalHand)
        {
            if (upper == null || forearm == null || hand == null) return;
            if (!forearm.IsChildOf(upper) || !hand.IsChildOf(forearm)) return;

            float lenA = Vector3.Distance(upper.position, forearm.position);
            float lenB = Vector3.Distance(forearm.position, hand.position);
            if (lenA < 0.005f || lenB < 0.005f) return;

            Vector3 toTarget = targetPos - upper.position;
            float maxReach = (lenA + lenB) * 0.96f;
            float minReach = Mathf.Max((lenA + lenB) * 0.22f, Mathf.Abs(lenA - lenB) + 0.02f);
            float dist = Mathf.Clamp(toTarget.magnitude, minReach, maxReach);
            Vector3 dir = toTarget.sqrMagnitude > 0.00001f ? toTarget.normalized : Vector3.down;

            Vector3 safePole = poleHint.sqrMagnitude > 0.0001f ? poleHint.normalized : Vector3.up;
            Vector3 bendPlaneNormal = Vector3.Cross(dir, safePole);
            if (bendPlaneNormal.sqrMagnitude < 0.0001f)
            {
                bendPlaneNormal = Vector3.Cross(dir, Vector3.right);
                if (bendPlaneNormal.sqrMagnitude < 0.0001f) bendPlaneNormal = Vector3.forward;
            }
            bendPlaneNormal.Normalize();

            float cosAngleA = Mathf.Clamp((lenA * lenA + dist * dist - lenB * lenB) / (2f * lenA * dist), -1f, 1f);
            float angleA = Mathf.Acos(cosAngleA) * Mathf.Rad2Deg;

            // Allow wide expressive elbow bend during spider crawl & emotes
            angleA = Mathf.Clamp(angleA, 4f, 78f);

            Vector3 upperDir = (Quaternion.AngleAxis(angleA, bendPlaneNormal) * dir).normalized;
            Vector3 curUpperDir = forearm.position - upper.position;
            if (curUpperDir.sqrMagnitude > 0.0001f)
            {
                upper.rotation = SafeFromToRotation(curUpperDir.normalized, upperDir, bendPlaneNormal) * upper.rotation;
            }

            Vector3 targetHandPos = upper.position + dir * dist;
            Vector3 curForearmDir = hand.position - forearm.position;
            Vector3 forearmDir = targetHandPos - forearm.position;
            if (curForearmDir.sqrMagnitude > 0.0001f && forearmDir.sqrMagnitude > 0.0001f)
            {
                forearm.rotation = SafeFromToRotation(curForearmDir.normalized, forearmDir.normalized, bendPlaneNormal) * forearm.rotation;
            }

            if (!keepNaturalHand)
            {
                hand.rotation = handRot;
            }
        }

        private static Quaternion SafeFromToRotation(Vector3 from, Vector3 to, Vector3 fallbackAxis)
        {
            if (Vector3.Dot(from, to) < -0.999f)
            {
                return Quaternion.AngleAxis(180f, fallbackAxis);
            }
            return Quaternion.FromToRotation(from, to);
        }
    }
}
