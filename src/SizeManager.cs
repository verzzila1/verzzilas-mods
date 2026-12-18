using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace GorillaLegsJoystick
{
    /// <summary>
    /// Size Changer manager supporting tiny-to-giant player scaling (0.25x - 5.00x).
    /// Applies cleanly to GTPlayer (via SetScaleMultiplier/scale reflection for version safety)
    /// and VRRig localScale for both local player and multiplayer-synced remote rigs.
    /// </summary>
    public class SizeManager : MonoBehaviour
    {
        public static float LocalScale => Plugin.SizeChangerEnabled.Value
            ? Mathf.Clamp(Plugin.PlayerScale.Value, 0.25f, 5.00f)
            : 1.0f;

        private bool _appliedToLocal;
        private float _lastAppliedLocalScale = 1.0f;
        private bool _gtReflectionInit;
        private MethodInfo _setScaleMultiplierMethod;
        private PropertyInfo _scaleProperty;
        private FieldInfo _scaleField;
        private PropertyInfo _rigScaleFactorProp;
        private FieldInfo _rigScaleFactorField;
        private bool _rigReflectionInit;

        private readonly Dictionary<VRRig, float> _lastRemoteScale = new Dictionary<VRRig, float>();
        private readonly List<VRRig> _cleanupKeys = new List<VRRig>();

        private void LateUpdate()
        {
            float targetScale = LocalScale;
            bool active = Plugin.SizeChangerEnabled.Value && Mathf.Abs(targetScale - 1.0f) > 0.001f;

            var player = GorillaLocomotion.GTPlayer.Instance;
            VRRig localRig = GorillaTagger.Instance != null ? GorillaTagger.Instance.offlineVRRig : null;

            if (active)
            {
                _appliedToLocal = true;
                _lastAppliedLocalScale = targetScale;

                if (player != null)
                {
                    ApplyGTPlayerScale(player, targetScale);
                }

                if (localRig != null)
                {
                    ApplyRigScale(localRig, targetScale);
                }
            }
            else if (_appliedToLocal)
            {
                _appliedToLocal = false;
                _lastAppliedLocalScale = 1.0f;

                if (player != null)
                {
                    ApplyGTPlayerScale(player, 1.0f);
                }

                if (localRig != null)
                {
                    ApplyRigScale(localRig, 1.0f);
                }
            }

            // Apply multiplayer-synced sizes to remote rigs
            if (Plugin.SyncMultiplayer.Value)
            {
                UpdateRemoteRigScales(localRig);
            }
            else if (_lastRemoteScale.Count > 0)
            {
                ResetAllRemoteScales();
            }
        }

        private void UpdateRemoteRigScales(VRRig localRig)
        {
            var snapshots = LegManager.GetRemotePoseSnapshotsInternal();
            HashSet<VRRig> seen = null;

            for (int i = 0; i < snapshots.Count; i++)
            {
                var snap = snapshots[i];
                if (snap.Rig == null || snap.Rig == localRig || snap.Rig.isOfflineVRRig)
                    continue;

                float remoteScale = Mathf.Clamp(snap.PlayerScale <= 0.01f ? 1.0f : snap.PlayerScale, 0.25f, 5.00f);
                if (Mathf.Abs(remoteScale - 1.0f) > 0.001f)
                {
                    if (seen == null) seen = new HashSet<VRRig>();
                    seen.Add(snap.Rig);
                    ApplyRigScale(snap.Rig, remoteScale);
                    _lastRemoteScale[snap.Rig] = remoteScale;
                }
                else if (_lastRemoteScale.ContainsKey(snap.Rig))
                {
                    ApplyRigScale(snap.Rig, 1.0f);
                    _lastRemoteScale.Remove(snap.Rig);
                }
            }

            if (_lastRemoteScale.Count > 0)
            {
                _cleanupKeys.Clear();
                foreach (var kvp in _lastRemoteScale)
                {
                    if (kvp.Key == null || seen == null || !seen.Contains(kvp.Key))
                    {
                        _cleanupKeys.Add(kvp.Key);
                    }
                }
                for (int i = 0; i < _cleanupKeys.Count; i++)
                {
                    VRRig r = _cleanupKeys[i];
                    if (r != null) ApplyRigScale(r, 1.0f);
                    _lastRemoteScale.Remove(r);
                }
            }
        }

        private void ResetAllRemoteScales()
        {
            foreach (var kvp in _lastRemoteScale)
            {
                if (kvp.Key != null) ApplyRigScale(kvp.Key, 1.0f);
            }
            _lastRemoteScale.Clear();
        }

        private void OnDestroy()
        {
            if (_appliedToLocal)
            {
                if (GorillaLocomotion.GTPlayer.Instance != null)
                {
                    ApplyGTPlayerScale(GorillaLocomotion.GTPlayer.Instance, 1.0f);
                }
                if (GorillaTagger.Instance != null && GorillaTagger.Instance.offlineVRRig != null)
                {
                    ApplyRigScale(GorillaTagger.Instance.offlineVRRig, 1.0f);
                }
            }
            ResetAllRemoteScales();
        }

        private void EnsureGTPlayerReflection(Type gtType)
        {
            if (_gtReflectionInit || gtType == null) return;
            _gtReflectionInit = true;

            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            _setScaleMultiplierMethod = gtType.GetMethod("SetScaleMultiplier", flags, null, new[] { typeof(float) }, null);
            _scaleProperty = gtType.GetProperty("scale", flags);
            _scaleField = gtType.GetField("scale", flags);
        }

        private void ApplyGTPlayerScale(GorillaLocomotion.GTPlayer player, float s)
        {
            if (player == null) return;
            EnsureGTPlayerReflection(player.GetType());

            try
            {
                if (_setScaleMultiplierMethod != null)
                {
                    _setScaleMultiplierMethod.Invoke(player, new object[] { s });
                }
                else if (_scaleProperty != null && _scaleProperty.CanWrite && _scaleProperty.PropertyType == typeof(float))
                {
                    _scaleProperty.SetValue(player, s);
                }
                else if (_scaleField != null && _scaleField.FieldType == typeof(float))
                {
                    _scaleField.SetValue(player, s);
                }
            }
            catch
            {
                // Keep VRRig scaling running safely even if GTPlayer internals change
            }
        }

        private void EnsureRigReflection(Type rigType)
        {
            if (_rigReflectionInit || rigType == null) return;
            _rigReflectionInit = true;

            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            _rigScaleFactorProp = rigType.GetProperty("scaleFactor", flags);
            _rigScaleFactorField = rigType.GetField("scaleFactor", flags);
        }

        private void ApplyRigScale(VRRig rig, float s)
        {
            if (rig == null) return;
            EnsureRigReflection(rig.GetType());

            try
            {
                if (_rigScaleFactorProp != null && _rigScaleFactorProp.CanWrite && _rigScaleFactorProp.PropertyType == typeof(float))
                {
                    _rigScaleFactorProp.SetValue(rig, s);
                }
                else if (_rigScaleFactorField != null && _rigScaleFactorField.FieldType == typeof(float))
                {
                    _rigScaleFactorField.SetValue(rig, s);
                }
            }
            catch
            {
                // Fallback to direct transform scale below
            }

            Vector3 targetVec = new Vector3(s, s, s);
            if ((rig.transform.localScale - targetVec).sqrMagnitude > 0.00001f)
            {
                rig.transform.localScale = targetVec;
            }
        }
    }
}
