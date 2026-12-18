using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.XR;

namespace GorillaLegsJoystick
{
    /// <summary>
    /// Palm-mounted Blue & Black 3D VR Hand Menu attached directly onto the left palm
    /// (GorillaTagger.Instance.leftHandTransform) so it moves & rotates 1:1 with the hand.
    /// Opens to a 4-tab MAIN MENU: LEGS, POSE, EMOTE, VISUALS.
    /// Each main tab automatically splits into sub-pages (< and > sidebars) whenever it has
    /// multiple groups/features, and a bottom "← MAIN MENU" bar returns straight to the 4 tabs.
    /// </summary>
    public class HandMenu : MonoBehaviour
    {
        private class VRButtonEntry
        {
            public GameObject BarObj;
            public GameObject TextObj;
            public Vector3 LocalCenter;
            public Vector3 HalfSize;
            public Renderer BarRenderer;
            public Text Label;
            public Func<string> GetText;
            public Func<bool> IsActive;
            public Action OnClick;
        }

        private enum MenuTab
        {
            Home = -1,
            Legs = 0,
            Pose = 1,
            Emote = 2,
            Visuals = 3
        }

        private class MenuItemDef
        {
            public Func<string> GetText;
            public Func<bool> IsActive;
            public Action OnClick;
            public int FontSize = 12;
        }

        private GameObject _menuRoot;
        private GameObject _fingerTipDot;
        private RectTransform _canvasRect;
        private Text _headerText;
        private Transform _cachedRightIndexTip;

        private readonly List<VRButtonEntry> _navButtons = new List<VRButtonEntry>();
        private readonly List<VRButtonEntry> _bottomButtons = new List<VRButtonEntry>();
        private readonly List<VRButtonEntry> _pageButtons = new List<VRButtonEntry>();

        private bool _menuVisible;
        private bool _pinnedOpen;
        private bool _wasYHeld;
        private float _nextClickTime;
        private Font _uiFont;

        private Material _blueBoardMat;
        private Material _blackBarMat;
        private Material _blackActiveMat;

        private const int MaxButtonsPerPage = 7;
        private const int EmotesPerPage = 4;

        private MenuTab _activeTab = MenuTab.Home;
        private int _subPage;

        private const float BoardW = 0.215f;
        private const float BoardH = 0.285f;
        private const float BoardDepth = 0.009f;
        private const float CanvasScale = 0.001f;
        private const float MenuScale = 1.20f;

        private void Update()
        {
            bool yHeld = ReadYButtonHeld();
            bool yJustPressed = yHeld && !_wasYHeld;
            _wasYHeld = yHeld;

            bool shouldShow;
            if (Plugin.HoldToOpenMenu.Value)
            {
                if (_pinnedOpen)
                {
                    if (yJustPressed) _pinnedOpen = false;
                    shouldShow = _pinnedOpen;
                }
                else
                {
                    shouldShow = yHeld;
                }
            }
            else
            {
                if (yJustPressed) _pinnedOpen = !_pinnedOpen;
                shouldShow = _pinnedOpen;
            }

            if (shouldShow != _menuVisible)
            {
                _menuVisible = shouldShow;
                if (_menuVisible && _menuRoot == null)
                {
                    BuildBlueBlackHandMenu();
                }
                if (_menuRoot != null) _menuRoot.SetActive(_menuVisible);
                if (_fingerTipDot != null) _fingerTipDot.SetActive(_menuVisible);

                if (_menuVisible)
                {
                    RefreshButtons();
                    if (GorillaTagger.Instance != null)
                        GorillaTagger.Instance.StartVibration(true, 0.10f, 0.03f);
                }
            }

            if (!_menuVisible) return;

            UpdateMenuAnchor();
            UpdateFingerPointerAndClicks();
        }

        private void OnDestroy()
        {
            if (_menuRoot != null) Destroy(_menuRoot);
            if (_fingerTipDot != null) Destroy(_fingerTipDot);
            if (_blueBoardMat != null) Destroy(_blueBoardMat);
            if (_blackBarMat != null) Destroy(_blackBarMat);
            if (_blackActiveMat != null) Destroy(_blackActiveMat);
        }

        private static bool ReadYButtonHeld()
        {
            var poller = ControllerInputPoller.instance;
            if (poller != null && poller.leftControllerSecondaryButton)
                return true;

            InputDevice leftDev = InputDevices.GetDeviceAtXRNode(XRNode.LeftHand);
            if (leftDev.isValid && leftDev.TryGetFeatureValue(CommonUsages.secondaryButton, out bool yBtn) && yBtn)
                return true;

            if (BepInEx.UnityInput.Current.GetKey(KeyCode.Y))
                return true;

            return false;
        }

        private void UpdateMenuAnchor()
        {
            if (_menuRoot == null) return;

            Transform leftHand = GetLeftHandAnchor();
            if (leftHand == null) return;

            // Sit directly on the left palm/wrist and rotate 1:1 with the hand (never floats in mid-air)
            float handScale = Mathf.Clamp(leftHand.lossyScale.x, 0.20f, 6.0f);
            _menuRoot.transform.position = leftHand.TransformPoint(new Vector3(0.056f, 0.016f, 0.048f));
            _menuRoot.transform.rotation = leftHand.rotation * Quaternion.Euler(0f, -90f, 0f);
            _menuRoot.transform.localScale = Vector3.one * (MenuScale * handScale);
        }

        private void UpdateFingerPointerAndClicks()
        {
            Vector3 tipWorld = GetRightIndexTipWorld();
            if (_fingerTipDot != null)
            {
                _fingerTipDot.transform.position = tipWorld;
            }

            if (_menuRoot == null || Time.unscaledTime < _nextClickTime) return;

            Vector3 tipLocal = _menuRoot.transform.InverseTransformPoint(tipWorld);

            if (TryClickButtonList(_navButtons, tipLocal)) return;
            if (TryClickButtonList(_bottomButtons, tipLocal)) return;
            TryClickButtonList(_pageButtons, tipLocal);
        }

        private bool TryClickButtonList(List<VRButtonEntry> list, Vector3 tipLocal)
        {
            for (int i = 0; i < list.Count; i++)
            {
                VRButtonEntry btn = list[i];
                if (btn.BarObj == null || !btn.BarObj.activeSelf) continue;

                Vector3 d = tipLocal - btn.LocalCenter;
                if (Mathf.Abs(d.x) <= btn.HalfSize.x + 0.016f &&
                    Mathf.Abs(d.y) <= btn.HalfSize.y + 0.010f &&
                    Mathf.Abs(d.z) <= btn.HalfSize.z + 0.036f)
                {
                    _nextClickTime = Time.unscaledTime + 0.24f;
                    btn.OnClick?.Invoke();
                    RefreshButtons();
                    if (GorillaTagger.Instance != null)
                        GorillaTagger.Instance.StartVibration(false, 0.18f, 0.05f);
                    return true;
                }
            }
            return false;
        }

        private static Transform GetLeftHandAnchor()
        {
            if (GorillaTagger.Instance != null)
            {
                if (GorillaTagger.Instance.leftHandTransform != null)
                    return GorillaTagger.Instance.leftHandTransform;
                if (GorillaTagger.Instance.offlineVRRig != null && GorillaTagger.Instance.offlineVRRig.leftHandTransform != null)
                    return GorillaTagger.Instance.offlineVRRig.leftHandTransform;
            }
            return null;
        }

        private Vector3 GetRightIndexTipWorld()
        {
            // When Spider Pose or Emote overrides VRRig arms, track real rightHandTransform directly so every button stays clickable
            if ((Plugin.BodyPoseMode != 0 || Plugin.ActiveEmote != 0) && GorillaTagger.Instance != null)
            {
                Transform realRight = GorillaTagger.Instance.rightHandTransform;
                if (realRight != null)
                    return realRight.TransformPoint(new Vector3(0f, 0f, 0.065f));
            }

            if (_cachedRightIndexTip == null && GorillaTagger.Instance != null && GorillaTagger.Instance.offlineVRRig != null)
            {
                Transform rigRight = GorillaTagger.Instance.offlineVRRig.rightHandTransform;
                if (rigRight != null)
                {
                    _cachedRightIndexTip = FindIndexTipBone(rigRight);
                }
            }

            if (_cachedRightIndexTip != null)
            {
                return _cachedRightIndexTip.position;
            }

            if (GorillaTagger.Instance != null && GorillaTagger.Instance.rightHandTriggerCollider != null)
            {
                return GorillaTagger.Instance.rightHandTriggerCollider.transform.position;
            }

            if (GorillaTagger.Instance != null)
            {
                Transform rh = GorillaTagger.Instance.rightHandTransform != null
                    ? GorillaTagger.Instance.rightHandTransform
                    : (GorillaTagger.Instance.offlineVRRig != null ? GorillaTagger.Instance.offlineVRRig.rightHandTransform : null);
                if (rh != null)
                {
                    return rh.position + rh.forward * 0.12f;
                }
            }

            return Vector3.zero;
        }

        private static Transform FindIndexTipBone(Transform root)
        {
            Transform best = null;
            Transform[] children = root.GetComponentsInChildren<Transform>(true);
            for (int i = 0; i < children.Length; i++)
            {
                string n = children[i].name.ToLowerInvariant();
                if (n.Contains("index"))
                {
                    best = children[i];
                    if (n.Contains("03") || n.Contains(".3") || n.Contains("tip") || n.Contains("end"))
                    {
                        return children[i];
                    }
                }
            }
            return best;
        }

        private Font GetFont()
        {
            if (_uiFont != null) return _uiFont;
            _uiFont = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            if (_uiFont == null)
                _uiFont = Font.CreateDynamicFontFromOSFont("Arial", 20);
            return _uiFont;
        }

        private void BuildBlueBlackHandMenu()
        {
            _menuRoot = new GameObject("GorillaLegs_HandMenu");
            _menuRoot.transform.localScale = Vector3.one * MenuScale;
            DontDestroyOnLoad(_menuRoot);

            Shader unlitShader = Shader.Find("Unlit/Color") ?? Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Standard");
            _blueBoardMat = new Material(unlitShader) { color = new Color(0.02f, 0.08f, 0.96f, 1f) };
            _blackBarMat = new Material(unlitShader) { color = new Color(0.04f, 0.04f, 0.04f, 1f) };
            _blackActiveMat = new Material(unlitShader) { color = new Color(0.07f, 0.09f, 0.08f, 1f) };

            CreateBoxPart("BlueBackBoard", _menuRoot.transform, Vector3.zero, new Vector3(BoardW, BoardH, BoardDepth), _blueBoardMat);

            float topBarY = (BoardH * 0.5f) + 0.024f;
            CreateBoxPart("TopTitleBar", _menuRoot.transform, new Vector3(0f, topBarY, 0f), new Vector3(BoardW, 0.028f, BoardDepth), _blackBarMat);

            _fingerTipDot = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            Destroy(_fingerTipDot.GetComponent<Collider>());
            _fingerTipDot.name = "GorillaLegs_FingerTipDot";
            _fingerTipDot.layer = 0;
            DontDestroyOnLoad(_fingerTipDot);
            _fingerTipDot.transform.localScale = Vector3.one * 0.024f;
            var dotMat = new Material(unlitShader) { color = new Color(0.85f, 1f, 0.35f, 1f) };
            _fingerTipDot.GetComponent<Renderer>().sharedMaterial = dotMat;

            GameObject canvasGo = new GameObject("HandMenuCanvas");
            canvasGo.layer = 0;
            canvasGo.transform.SetParent(_menuRoot.transform, false);
            canvasGo.transform.localPosition = new Vector3(0f, 0f, -0.0085f);
            canvasGo.transform.localScale = Vector3.one * CanvasScale;

            Canvas canvas = canvasGo.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            _canvasRect = canvasGo.GetComponent<RectTransform>();
            _canvasRect.sizeDelta = new Vector2(360f, 380f);

            _headerText = CreateTextLabel(_canvasRect, "MAIN MENU", 0f, topBarY / CanvasScale, 205f, 24f, 15, Color.white);

            float bottomBarY = -(BoardH * 0.5f) - 0.024f;
            AddBlackBarButton(_bottomButtons, _canvasRect, 0f, bottomBarY, BoardW, 0.028f,
                () => _activeTab == MenuTab.Home ? "<color=#93c5fd>SELECT A TAB</color>" : "<color=#fde047>← MAIN MENU</color>",
                () => false,
                () =>
                {
                    if (_activeTab != MenuTab.Home)
                    {
                        _activeTab = MenuTab.Home;
                        _subPage = 0;
                        RebuildPageButtons();
                    }
                },
                13);

            float sideBarW = 0.038f;
            float sideBarH = 0.255f;
            float sideX = (BoardW * 0.5f) + 0.008f + (sideBarW * 0.5f);

            AddBlackBarButton(_navButtons, _canvasRect, -sideX, 0f, sideBarW, sideBarH,
                () => "<",
                () => false,
                () =>
                {
                    int pageCount = GetTabPageCount(_activeTab);
                    if (pageCount > 1)
                    {
                        _subPage = (_subPage - 1 + pageCount) % pageCount;
                        RebuildPageButtons();
                    }
                },
                24);

            AddBlackBarButton(_navButtons, _canvasRect, sideX, 0f, sideBarW, sideBarH,
                () => ">",
                () => false,
                () =>
                {
                    int pageCount = GetTabPageCount(_activeTab);
                    if (pageCount > 1)
                    {
                        _subPage = (_subPage + 1) % pageCount;
                        RebuildPageButtons();
                    }
                },
                24);

            RebuildPageButtons();
        }

        private int GetTabPageCount(MenuTab tab)
        {
            switch (tab)
            {
                case MenuTab.Legs:
                    return 2;
                case MenuTab.Pose:
                    return 2;
                case MenuTab.Emote:
                    int totalDances = BodyPoseManager.EmoteCount - 1;
                    return Mathf.Max(1, Mathf.CeilToInt(totalDances / (float)EmotesPerPage));
                case MenuTab.Visuals:
                    return Mathf.Max(1, Mathf.CeilToInt(BuildVisualItems().Count / (float)MaxButtonsPerPage));
                default:
                    return 1;
            }
        }

        private void OpenTab(MenuTab tab)
        {
            _activeTab = tab;
            _subPage = 0;
            RebuildPageButtons();
        }

        private void SetNavArrowsVisible(bool visible)
        {
            for (int i = 0; i < _navButtons.Count; i++)
            {
                if (_navButtons[i].BarObj != null) _navButtons[i].BarObj.SetActive(visible);
                if (_navButtons[i].TextObj != null) _navButtons[i].TextObj.SetActive(visible);
            }
        }

        private void RebuildPageButtons()
        {
            for (int i = 0; i < _pageButtons.Count; i++)
            {
                if (_pageButtons[i].BarObj != null) Destroy(_pageButtons[i].BarObj);
                if (_pageButtons[i].TextObj != null) Destroy(_pageButtons[i].TextObj);
            }
            _pageButtons.Clear();

            float barW = BoardW - 0.022f;

            if (_activeTab == MenuTab.Home)
            {
                if (_headerText != null) _headerText.text = "MAIN MENU";
                SetNavArrowsVisible(false);

                // 4 spacious main category tabs + quick B-stop bar
                float tabH = 0.043f;
                float tabPitch = 0.052f;
                float tabStartY = 0.092f;

                AddBlackBarButton(_pageButtons, _canvasRect, 0f, tabStartY - tabPitch * 0, barW, tabH,
                    () => $"LEGS   <color=#93c5fd>({(Plugin.LegsEnabled.Value ? "ON" : "OFF")} • 2p)</color>",
                    () => Plugin.LegsEnabled.Value,
                    () => OpenTab(MenuTab.Legs),
                    15);

                AddBlackBarButton(_pageButtons, _canvasRect, 0f, tabStartY - tabPitch * 1, barW, tabH,
                    () =>
                    {
                        string status = Plugin.BodyPoseMode == 1
                            ? "Spider ON"
                            : (Plugin.SizeChangerEnabled.Value ? $"{Plugin.PlayerScale.Value:F2}x" : "2p");
                        return $"POSE   <color=#93c5fd>({status})</color>";
                    },
                    () => Plugin.BodyPoseMode == 1 || Plugin.SizeChangerEnabled.Value,
                    () => OpenTab(MenuTab.Pose),
                    15);

                AddBlackBarButton(_pageButtons, _canvasRect, 0f, tabStartY - tabPitch * 2, barW, tabH,
                    () =>
                    {
                        string status = Plugin.ActiveEmote != 0
                            ? BodyPoseManager.GetEmoteName(Plugin.ActiveEmote)
                            : "8 dances";
                        return $"EMOTE   <color=#93c5fd>({status})</color>";
                    },
                    () => Plugin.ActiveEmote != 0,
                    () => OpenTab(MenuTab.Emote),
                    14);

                AddBlackBarButton(_pageButtons, _canvasRect, 0f, tabStartY - tabPitch * 3, barW, tabH,
                    () => $"VISUALS   <color=#93c5fd>({ShoeManager.GetShoeName(Plugin.ShoeStyle.Value)})</color>",
                    () => Plugin.ShoeStyle.Value > 0 || Plugin.FootprintsEnabled.Value,
                    () => OpenTab(MenuTab.Visuals),
                    14);

                AddBlackBarButton(_pageButtons, _canvasRect, 0f, -0.112f, barW, 0.028f,
                    () => "<color=#fca5a5>Stop Pose / Emote [B]</color>",
                    () => Plugin.BodyPoseMode != 0 || Plugin.ActiveEmote != 0,
                    () =>
                    {
                        Plugin.BodyPoseMode = 0;
                        Plugin.ActiveEmote = 0;
                    },
                    12);

                RefreshButtons();
                return;
            }

            int pageCount = GetTabPageCount(_activeTab);
            _subPage = Mathf.Clamp(_subPage, 0, pageCount - 1);
            SetNavArrowsVisible(pageCount > 1);

            string tabTitle = _activeTab == MenuTab.Legs ? "LEGS"
                : _activeTab == MenuTab.Pose ? "POSE"
                : _activeTab == MenuTab.Emote ? "EMOTE"
                : "VISUALS";

            if (_headerText != null)
            {
                _headerText.text = pageCount > 1 ? $"{tabTitle} [{_subPage + 1}/{pageCount}]" : tabTitle;
            }

            List<MenuItemDef> items = BuildActiveTabPageItems();
            float barH = items.Count >= 7 ? 0.027f : 0.031f;
            float pitchY = items.Count >= 7 ? 0.0335f : 0.0395f;
            float startY = items.Count >= 7 ? 0.1005f : 0.0985f;

            for (int i = 0; i < items.Count; i++)
            {
                MenuItemDef item = items[i];
                AddBlackBarButton(
                    _pageButtons,
                    _canvasRect,
                    0f,
                    startY - pitchY * i,
                    barW,
                    barH,
                    item.GetText,
                    item.IsActive,
                    item.OnClick,
                    item.FontSize
                );
            }

            RefreshButtons();
        }

        private List<MenuItemDef> BuildActiveTabPageItems()
        {
            if (_activeTab == MenuTab.Legs)
            {
                return BuildLegsPageItems(_subPage);
            }
            if (_activeTab == MenuTab.Pose)
            {
                return BuildPosePageItems(_subPage);
            }
            if (_activeTab == MenuTab.Emote)
            {
                return BuildEmotePageItems(_subPage);
            }

            // Visuals auto-paginates cleanly by MaxButtonsPerPage
            List<MenuItemDef> all = BuildVisualItems();
            int start = _subPage * MaxButtonsPerPage;
            int count = Mathf.Min(MaxButtonsPerPage, Mathf.Max(0, all.Count - start));
            return all.GetRange(start, count);
        }

        private List<MenuItemDef> BuildLegsPageItems(int page)
        {
            if (page == 0)
            {
                return new List<MenuItemDef>
                {
                    new MenuItemDef
                    {
                        GetText = () => $"3D Legs: {(Plugin.LegsEnabled.Value ? "<color=#4ade80>ON</color>" : "<color=#f87171>OFF</color>")}",
                        IsActive = () => Plugin.LegsEnabled.Value,
                        OnClick = () => Plugin.LegsEnabled.Value = !Plugin.LegsEnabled.Value
                    },
                    new MenuItemDef
                    {
                        GetText = () => $"Stand on Legs: {(Plugin.StandOnLegs.Value ? "<color=#4ade80>ON</color>" : "<color=#f87171>OFF</color>")}",
                        IsActive = () => Plugin.StandOnLegs.Value,
                        OnClick = () => Plugin.StandOnLegs.Value = !Plugin.StandOnLegs.Value
                    },
                    new MenuItemDef
                    {
                        GetText = () => $"Leg Skin: {(Plugin.UseHumanLegTextures.Value ? "<color=#4ade80>HUMAN L/R</color>" : "<color=#93c5fd>GORILLA FUR</color>")}",
                        IsActive = () => Plugin.UseHumanLegTextures.Value,
                        OnClick = () => Plugin.UseHumanLegTextures.Value = !Plugin.UseHumanLegTextures.Value
                    },
                    new MenuItemDef
                    {
                        GetText = () => $"Multiplayer Sync: {(Plugin.SyncMultiplayer.Value ? "<color=#4ade80>ON</color>" : "<color=#f87171>OFF</color>")}",
                        IsActive = () => Plugin.SyncMultiplayer.Value,
                        OnClick = () => Plugin.SyncMultiplayer.Value = !Plugin.SyncMultiplayer.Value
                    },
                    new MenuItemDef
                    {
                        GetText = () => $"Jump (A Button): {(Plugin.JumpEnabled.Value ? "<color=#4ade80>ON</color>" : "<color=#f87171>OFF</color>")}",
                        IsActive = () => Plugin.JumpEnabled.Value,
                        OnClick = () => Plugin.JumpEnabled.Value = !Plugin.JumpEnabled.Value
                    },
                    new MenuItemDef
                    {
                        GetText = () => $"Stick Walk: {(Plugin.JoystickMoveEnabled.Value ? "<color=#4ade80>ON</color>" : "<color=#f87171>OFF</color>")}",
                        IsActive = () => Plugin.JoystickMoveEnabled.Value,
                        OnClick = () => Plugin.JoystickMoveEnabled.Value = !Plugin.JoystickMoveEnabled.Value
                    }
                };
            }

            return new List<MenuItemDef>
            {
                new MenuItemDef
                {
                    GetText = () =>
                    {
                        int c = Plugin.StickChoice.Value;
                        string s = c == 1 ? "Left" : c == 2 ? "Right" : "Both";
                        return $"Active Stick: {s}";
                    },
                    IsActive = () => true,
                    OnClick = () => Plugin.StickChoice.Value = (Plugin.StickChoice.Value + 1) % 3
                },
                new MenuItemDef
                {
                    GetText = () => $"Speed +1.0  ({Plugin.WalkSpeed.Value:F1} m/s)",
                    IsActive = () => false,
                    OnClick = () =>
                    {
                        float next = Mathf.Round(Plugin.WalkSpeed.Value) + 1.0f;
                        Plugin.WalkSpeed.Value = Mathf.Clamp(next, 2.0f, 100.0f);
                    }
                },
                new MenuItemDef
                {
                    GetText = () => $"Speed -1.0  ({Plugin.WalkSpeed.Value:F1} m/s)",
                    IsActive = () => false,
                    OnClick = () =>
                    {
                        float next = Mathf.Round(Plugin.WalkSpeed.Value) - 1.0f;
                        Plugin.WalkSpeed.Value = Mathf.Clamp(next, 2.0f, 100.0f);
                    }
                },
                new MenuItemDef
                {
                    GetText = () => $"Leg Length +0.10 ({Plugin.LegLength.Value:F2}x)",
                    IsActive = () => false,
                    OnClick = () =>
                    {
                        float next = Mathf.Round((Plugin.LegLength.Value + 0.10f) * 100f) / 100f;
                        Plugin.LegLength.Value = Mathf.Clamp(next, 0.70f, 5.00f);
                    }
                },
                new MenuItemDef
                {
                    GetText = () => $"Leg Length -0.10 ({Plugin.LegLength.Value:F2}x)",
                    IsActive = () => false,
                    OnClick = () =>
                    {
                        float next = Mathf.Round((Plugin.LegLength.Value - 0.10f) * 100f) / 100f;
                        Plugin.LegLength.Value = Mathf.Clamp(next, 0.70f, 5.00f);
                    }
                }
            };
        }

        private List<MenuItemDef> BuildPosePageItems(int page)
        {
            if (page == 0)
            {
                return new List<MenuItemDef>
                {
                    new MenuItemDef
                    {
                        GetText = () => $"Spider Pose: {(Plugin.BodyPoseMode == 1 ? "<color=#4ade80>ON</color>" : "<color=#f87171>OFF</color>")}",
                        IsActive = () => Plugin.BodyPoseMode == 1,
                        OnClick = () =>
                        {
                            Plugin.ActiveEmote = 0;
                            Plugin.BodyPoseMode = (Plugin.BodyPoseMode == 1) ? 0 : 1;
                        }
                    },
                    new MenuItemDef
                    {
                        GetText = () => $"Invisible Hands: {(Plugin.InvisibleMenuHands.Value ? "<color=#4ade80>ON</color>" : "<color=#f87171>OFF</color>")}",
                        IsActive = () => Plugin.InvisibleMenuHands.Value,
                        OnClick = () => Plugin.InvisibleMenuHands.Value = !Plugin.InvisibleMenuHands.Value
                    },
                    new MenuItemDef
                    {
                        GetText = () => $"Menu Mode: {(Plugin.HoldToOpenMenu.Value ? "Hold Y" : "Toggle Y")}",
                        IsActive = () => !Plugin.HoldToOpenMenu.Value,
                        OnClick = () => Plugin.HoldToOpenMenu.Value = !Plugin.HoldToOpenMenu.Value
                    },
                    new MenuItemDef
                    {
                        GetText = () => "<color=#fca5a5>Stop Spider Pose [B Key]</color>",
                        IsActive = () => false,
                        OnClick = () => Plugin.BodyPoseMode = 0
                    },
                    new MenuItemDef
                    {
                        GetText = () => "Reset Body Pose",
                        IsActive = () => false,
                        OnClick = () =>
                        {
                            Plugin.BodyPoseMode = 0;
                            Plugin.ActiveEmote = 0;
                        }
                    }
                };
            }

            return new List<MenuItemDef>
            {
                new MenuItemDef
                {
                    GetText = () => $"Size Changer: {(Plugin.SizeChangerEnabled.Value ? "<color=#4ade80>ON</color>" : "<color=#f87171>OFF</color>")}",
                    IsActive = () => Plugin.SizeChangerEnabled.Value,
                    OnClick = () => Plugin.SizeChangerEnabled.Value = !Plugin.SizeChangerEnabled.Value
                },
                new MenuItemDef
                {
                    GetText = () => $"Size +0.10 ({Plugin.PlayerScale.Value:F2}x)",
                    IsActive = () => false,
                    OnClick = () =>
                    {
                        float next = Mathf.Round((Plugin.PlayerScale.Value + 0.10f) * 100f) / 100f;
                        Plugin.PlayerScale.Value = Mathf.Clamp(next, 0.25f, 5.00f);
                    }
                },
                new MenuItemDef
                {
                    GetText = () => $"Size -0.10 ({Plugin.PlayerScale.Value:F2}x)",
                    IsActive = () => false,
                    OnClick = () =>
                    {
                        float next = Mathf.Round((Plugin.PlayerScale.Value - 0.10f) * 100f) / 100f;
                        Plugin.PlayerScale.Value = Mathf.Clamp(next, 0.25f, 5.00f);
                    }
                },
                new MenuItemDef
                {
                    GetText = () => "<color=#93c5fd>Reset Size (1.00x)</color>",
                    IsActive = () => false,
                    OnClick = () =>
                    {
                        Plugin.PlayerScale.Value = 1.00f;
                        Plugin.SizeChangerEnabled.Value = false;
                    }
                }
            };
        }

        private List<MenuItemDef> BuildEmotePageItems(int page)
        {
            var items = new List<MenuItemDef>();
            int startId = 1 + page * EmotesPerPage;
            int endId = Mathf.Min(BodyPoseManager.EmoteCount - 1, startId + EmotesPerPage - 1);

            for (int id = startId; id <= endId; id++)
            {
                int emoteId = id;
                string label = emoteId == 2 ? "Backflip (1x)"
                    : emoteId == 3 ? "Griddy (Fortnite)"
                    : BodyPoseManager.GetEmoteName(emoteId);

                items.Add(new MenuItemDef
                {
                    GetText = () => $"{label}: {(Plugin.ActiveEmote == emoteId ? "<color=#4ade80>ON</color>" : "<color=#f87171>OFF</color>")}",
                    IsActive = () => Plugin.ActiveEmote == emoteId,
                    OnClick = () =>
                    {
                        Plugin.BodyPoseMode = 0;
                        Plugin.ActiveEmote = (Plugin.ActiveEmote == emoteId) ? 0 : emoteId;
                    },
                    FontSize = 12
                });
            }

            items.Add(new MenuItemDef
            {
                GetText = () => "<color=#fca5a5>Stop Emote [B Key]</color>",
                IsActive = () => false,
                OnClick = () => Plugin.ActiveEmote = 0,
                FontSize = 12
            });

            return items;
        }

        private List<MenuItemDef> BuildVisualItems()
        {
            return new List<MenuItemDef>
            {
                new MenuItemDef
                {
                    GetText = () => $"Footprints (5s): {(Plugin.FootprintsEnabled.Value ? "<color=#4ade80>ON</color>" : "<color=#f87171>OFF</color>")}",
                    IsActive = () => Plugin.FootprintsEnabled.Value,
                    OnClick = () => Plugin.FootprintsEnabled.Value = !Plugin.FootprintsEnabled.Value
                },
                new MenuItemDef
                {
                    GetText = () => $"Print Color: {VisualEffectsManager.GetCurrentColorName()}",
                    IsActive = () => true,
                    OnClick = () => Plugin.FootprintColorIndex.Value = (Plugin.FootprintColorIndex.Value + 1) % 6
                },
                new MenuItemDef
                {
                    GetText = () => "<color=#93c5fd>Clear Footprints</color>",
                    IsActive = () => false,
                    OnClick = () => VisualEffectsManager.ClearAllFootprints()
                },
                new MenuItemDef
                {
                    GetText = () => $"Leg Hair: {(Plugin.LegHairEnabled.Value ? "<color=#4ade80>ON</color>" : "<color=#f87171>OFF</color>")}",
                    IsActive = () => Plugin.LegHairEnabled.Value,
                    OnClick = () => Plugin.LegHairEnabled.Value = !Plugin.LegHairEnabled.Value
                },
                new MenuItemDef
                {
                    GetText = () => $"Shoes: <color=#93c5fd>{ShoeManager.GetShoeName(Plugin.ShoeStyle.Value)}</color>",
                    IsActive = () => Plugin.ShoeStyle.Value > 0,
                    OnClick = () => ShoeManager.EquipShoe((Plugin.ShoeStyle.Value + 1) % ShoeManager.ShoeCount)
                },
                new MenuItemDef
                {
                    GetText = () => "<color=#fde047>Spawn Shoe Table Here</color>",
                    IsActive = () => false,
                    OnClick = () => ShoeManager.SpawnTableInFrontOfPlayer()
                },
                new MenuItemDef
                {
                    GetText = () => "<color=#93c5fd>Reset Table to Hill</color>",
                    IsActive = () => false,
                    OnClick = () => ShoeManager.ResetTableToForestHill()
                }
            };
        }

        private static Renderer CreateBoxPart(string name, Transform parent, Vector3 localPos, Vector3 scale, Material mat)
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

        private Text CreateTextLabel(RectTransform parent, string initialText, float px, float py, float pw, float ph, int fontSize, Color color)
        {
            var go = new GameObject("Txt");
            go.transform.SetParent(parent, false);
            var rect = go.AddComponent<RectTransform>();
            rect.anchoredPosition = new Vector2(px, py);
            rect.sizeDelta = new Vector2(pw, ph);

            var txt = go.AddComponent<Text>();
            txt.font = GetFont();
            txt.fontSize = fontSize;
            txt.fontStyle = FontStyle.Bold;
            txt.alignment = TextAnchor.MiddleCenter;
            txt.supportRichText = true;
            txt.color = color;
            txt.text = initialText;
            return txt;
        }

        private void AddBlackBarButton(
            List<VRButtonEntry> targetList,
            RectTransform canvasRect,
            float xMeters,
            float yMeters,
            float wMeters,
            float hMeters,
            Func<string> getText,
            Func<bool> isActive,
            Action onClick,
            int fontSize = 11)
        {
            Vector3 barCenter = new Vector3(xMeters, yMeters, -0.0045f);
            Vector3 barScale = new Vector3(wMeters, hMeters, 0.005f);
            Renderer barRenderer = CreateBoxPart("BtnBar", _menuRoot.transform, barCenter, barScale, _blackBarMat);

            Text label = CreateTextLabel(
                canvasRect,
                getText(),
                xMeters / CanvasScale,
                yMeters / CanvasScale,
                (wMeters - 0.004f) / CanvasScale,
                (hMeters - 0.002f) / CanvasScale,
                fontSize,
                Color.white
            );

            targetList.Add(new VRButtonEntry
            {
                BarObj = barRenderer.gameObject,
                TextObj = label.gameObject,
                LocalCenter = barCenter,
                HalfSize = barScale * 0.5f,
                BarRenderer = barRenderer,
                Label = label,
                GetText = getText,
                IsActive = isActive,
                OnClick = onClick
            });
        }

        private void RefreshButtons()
        {
            RefreshButtonList(_navButtons);
            RefreshButtonList(_bottomButtons);
            RefreshButtonList(_pageButtons);
        }

        private void RefreshButtonList(List<VRButtonEntry> list)
        {
            for (int i = 0; i < list.Count; i++)
            {
                VRButtonEntry btn = list[i];
                if (btn.BarRenderer == null || btn.Label == null) continue;
                bool active = btn.IsActive();
                btn.BarRenderer.sharedMaterial = active ? _blackActiveMat : _blackBarMat;
                btn.Label.text = btn.GetText();
            }
        }
    }
}
