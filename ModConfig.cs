using BepInEx.Configuration;
using UnityEngine;

namespace GTagFemaleModel
{
    public static class ModConfig
    {
        public static ConfigEntry<bool> ModelEnabled;
        public static ConfigEntry<float> ChestSize;
        public static ConfigEntry<float> WaistTaper;
        public static ConfigEntry<float> HipCurve;
        public static ConfigEntry<float> ShoulderSlim;
        public static ConfigEntry<bool> JigglePhysicsEnabled;
        public static ConfigEntry<float> PhysicsStrength;
        public static ConfigEntry<bool> CropTopShirts;

        public static ConfigEntry<bool> ShowRemoteFemaleModels;
        public static ConfigEntry<NetworkSafetyScope> NetworkScope;

        public static void Bind(ConfigFile config)
        {
            FemaleModelProfile def = FemaleModelProfile.CreateDefault();

            ModelEnabled = config.Bind("Appearance", "ModelEnabled", def.Enabled,
                "Enable the female Gorilla player model.");
            ChestSize = config.Bind("Appearance", "ChestSize", def.ChestSize,
                new ConfigDescription("Cup size scale (Flat=0.0, AA=0.22, A=0.40, B=0.58, C=0.78, D=0.98, DD=1.18, E=1.38).",
                    new AcceptableValueRange<float>(0f, 1.4f)));
            WaistTaper = config.Bind("Appearance", "WaistTaper", def.WaistTaper,
                new ConfigDescription("Waist taper amount.", new AcceptableValueRange<float>(0f, 1f)));
            HipCurve = config.Bind("Appearance", "HipCurve", def.HipCurve,
                new ConfigDescription("Lower hip curve.", new AcceptableValueRange<float>(0f, 1f)));
            ShoulderSlim = config.Bind("Appearance", "ShoulderSlim", def.ShoulderSlim,
                new ConfigDescription("Shoulder and upper-arm slimming.", new AcceptableValueRange<float>(0f, 1f)));
            JigglePhysicsEnabled = config.Bind("Appearance", "JigglePhysicsEnabled", def.JigglePhysicsEnabled,
                "Enable subtle jiggle physics.");
            PhysicsStrength = config.Bind("Appearance", "PhysicsStrength", def.PhysicsStrength,
                new ConfigDescription("Subtle jiggle physics amount.", new AcceptableValueRange<float>(0.1f, 1f)));
            CropTopShirts = config.Bind("Appearance", "CropTopShirts", def.CropTopShirts,
                "Turns all in-game shirts, hoodies, and jackets into clean crop tops.");

            ShowRemoteFemaleModels = config.Bind("Networking", "ShowRemoteFemaleModels", true,
                "Display networked female models on other players using this mod.");
            NetworkScope = config.Bind("Networking", "NetworkScope", NetworkSafetyScope.AllLobbies,
                "GorillaLibrary NetChannel scope (AllLobbies like GorillaShirts, ModdedAndPrivate, ModdedOnly, or DisabledLocalOnly; zero CustomProperties).");
        }

        public static FemaleModelProfile ReadLocalProfile()
        {
            FemaleModelProfile p = FemaleModelProfile.CreateDefault();
            p.Enabled = ModelEnabled.Value;
            p.ChestSize = ChestSize.Value;
            p.WaistTaper = WaistTaper.Value;
            p.HipCurve = HipCurve.Value;
            p.ShoulderSlim = ShoulderSlim.Value;
            p.JigglePhysicsEnabled = JigglePhysicsEnabled.Value;
            p.PhysicsStrength = PhysicsStrength.Value;
            p.CropTopShirts = CropTopShirts.Value;
            return p.Sanitize();
        }

        public static void SaveLocalProfile(FemaleModelProfile profile)
        {
            FemaleModelProfile p = profile.Sanitize();
            if (ModelEnabled != null) ModelEnabled.Value = p.Enabled;
            if (ChestSize != null) ChestSize.Value = p.ChestSize;
            if (WaistTaper != null) WaistTaper.Value = p.WaistTaper;
            if (HipCurve != null) HipCurve.Value = p.HipCurve;
            if (ShoulderSlim != null) ShoulderSlim.Value = p.ShoulderSlim;
            if (JigglePhysicsEnabled != null) JigglePhysicsEnabled.Value = p.JigglePhysicsEnabled;
            if (PhysicsStrength != null) PhysicsStrength.Value = p.PhysicsStrength;
            if (CropTopShirts != null) CropTopShirts.Value = p.CropTopShirts;
        }
    }
}
