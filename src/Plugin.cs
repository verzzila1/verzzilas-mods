using BepInEx;
using BepInEx.Configuration;
using UnityEngine;

namespace GorillaLegsJoystick
{
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    public class Plugin : BaseUnityPlugin
    {
        public const string PluginGuid = "com.gtagmodder.gorillalegsjoystick";
        public const string PluginName = "GorillaLegsJoystick";
        public const string PluginVersion = "4.9.0";

        public static Plugin Instance { get; private set; }

        // Leg settings
        public static ConfigEntry<bool> LegsEnabled;
        public static ConfigEntry<bool> StandOnLegs;
        public static ConfigEntry<bool> SyncMultiplayer;
        public static ConfigEntry<bool> UseHumanLegTextures;
        public static ConfigEntry<float> LegLength;
        public static ConfigEntry<float> StrideAmplitude;
        public static ConfigEntry<bool> MatchFurColor;

        // Locomotion & Jump settings
        public static ConfigEntry<bool> JoystickMoveEnabled;
        public static ConfigEntry<int> StickChoice; // 0 = Both, 1 = Left, 2 = Right
        public static ConfigEntry<float> WalkSpeed;
        public static ConfigEntry<float> SprintMultiplier;
        public static ConfigEntry<bool> JumpEnabled;
        public static ConfigEntry<float> JumpForce;

        // Menu & Body Tracking settings
        public static ConfigEntry<bool> HoldToOpenMenu;
        public static ConfigEntry<bool> InvisibleMenuHands;
        public static ConfigEntry<bool> SizeChangerEnabled;
        public static ConfigEntry<float> PlayerScale;

        // Visuals settings
        public static ConfigEntry<bool> FootprintsEnabled;
        public static ConfigEntry<int> FootprintColorIndex; // 0=Cyan, 1=Purple, 2=Lime, 3=Gold, 4=White, 5=Fur
        public static ConfigEntry<bool> LegHairEnabled;
        public static ConfigEntry<int> ShoeStyle; // 0=Barefoot, 1=Jordan1, 2=Balenciaga, 3=NewRock, 4=Timberland, 5=Cyber
        public static ConfigEntry<bool> HasSavedTablePos;
        public static ConfigEntry<float> TablePosX;
        public static ConfigEntry<float> TablePosY;
        public static ConfigEntry<float> TablePosZ;
        public static ConfigEntry<float> TableYaw;

        // Runtime pose & emote states (0=None; BodyPoseMode: 1=Spider; ActiveEmote: 1=ForwardRoll, 2=Backflip, 3=Griddy, 4=Floss, 5=Moonwalk, 6=Robot, 7=TakeTheL, 8=BreakdanceSpin)
        public static int BodyPoseMode = 0;
        public static int ActiveEmote = 0;

        private GameObject _modRoot;

        private void Awake()
        {
            Instance = this;

            LegsEnabled = Config.Bind("Legs", "Enabled", true, "Enable 3D gorilla legs");
            StandOnLegs = Config.Bind("Legs", "StandOnLegs", true, "Stand physically on legs");
            SyncMultiplayer = Config.Bind("Legs", "SyncMultiplayer", true, "Sync legs, poses, and emotes in lobby with other mod users");
            UseHumanLegTextures = Config.Bind("Legs", "HumanSkinTextures", true, "Use split Left & Right human leg/foot textures (false = gorilla pixel fur)");
            LegLength = Config.Bind("Legs", "LegLength", 1.00f, "Leg length multiplier (0.70 - 5.00, step 0.10x)");
            StrideAmplitude = Config.Bind("Legs", "StrideAmplitude", 1.00f, "Walking stride amplitude");
            MatchFurColor = Config.Bind("Legs", "MatchFurColor", true, "Match VRRig fur color when fur mode is active");

            JoystickMoveEnabled = Config.Bind("Joystick", "Enabled", true, "Enable grounded thumbstick walking (no air flying)");
            StickChoice = Config.Bind("Joystick", "StickChoice", 0, "Thumbstick: 0=Both, 1=Left, 2=Right");
            WalkSpeed = Config.Bind("Joystick", "WalkSpeed", 6.00f, "Thumbstick walk speed (2.0 - 100.0 m/s, step 1.0 m/s)");
            SprintMultiplier = Config.Bind("Joystick", "SprintMultiplier", 1.50f, "Trigger sprint multiplier");
            JumpEnabled = Config.Bind("Joystick", "JumpEnabled", true, "Enable jumping with right controller A button");
            JumpForce = Config.Bind("Joystick", "JumpForce", 6.80f, "Jump upward velocity (m/s)");

            HoldToOpenMenu = Config.Bind("Menu", "HoldToOpen", true, "Hold Y on left controller to open palm Leg Menu (false = toggle)");
            InvisibleMenuHands = Config.Bind("Poses", "InvisibleMenuHands", true, "Show invisible/ghost VR menu hands while Spider Pose or Emote locks your arms");
            SizeChangerEnabled = Config.Bind("Size", "Enabled", false, "Enable player Size Changer");
            PlayerScale = Config.Bind("Size", "PlayerScale", 1.00f, "Player size multiplier (0.25 - 5.00, step 0.10x)");

            FootprintsEnabled = Config.Bind("Visuals", "FootprintsEnabled", true, "Leave glowing paw footprints that vanish after 5 seconds");
            FootprintColorIndex = Config.Bind("Visuals", "FootprintColorIndex", 0, "Footprint tint preset (0=Cyan, 1=Purple, 2=Lime, 3=Gold, 4=White, 5=Fur)");
            LegHairEnabled = Config.Bind("Visuals", "LegHairEnabled", true, "Add dense dark hair strands and 3D hairs on human legs");
            ShoeStyle = Config.Bind("Shoes", "Style", 0, "Equipped shoe style (0=Barefoot, 1=Jordan1, 2=Balenciaga, 3=NewRock, 4=Timberland, 5=Cyber)");
            HasSavedTablePos = Config.Bind("Shoes", "HasSavedTablePos", false, "Whether the Shoe Closet table position was manually placed");
            TablePosX = Config.Bind("Shoes", "TablePosX", 0f, "Saved Shoe Closet table X");
            TablePosY = Config.Bind("Shoes", "TablePosY", 0f, "Saved Shoe Closet table Y");
            TablePosZ = Config.Bind("Shoes", "TablePosZ", 0f, "Saved Shoe Closet table Z");
            TableYaw = Config.Bind("Shoes", "TableYaw", 0f, "Saved Shoe Closet table rotation Y");

            _modRoot = new GameObject("GorillaLegsJoystick_Runtime");
            DontDestroyOnLoad(_modRoot);

            _modRoot.AddComponent<PoseRestorePass>();
            _modRoot.AddComponent<LegManager>();
            _modRoot.AddComponent<JoystickLocomotion>();
            _modRoot.AddComponent<BodyPoseManager>();
            _modRoot.AddComponent<SizeManager>();
            _modRoot.AddComponent<ShoeManager>();
            _modRoot.AddComponent<VisualEffectsManager>();
            _modRoot.AddComponent<HandMenu>();

            Logger.LogInfo($"[{PluginName}] v4.9 Loaded! Hold Y on left hand for Main Menu, B to stop Pose or Emotes.");
        }

        private void OnDestroy()
        {
            if (_modRoot != null)
            {
                Destroy(_modRoot);
            }
        }
    }
}
