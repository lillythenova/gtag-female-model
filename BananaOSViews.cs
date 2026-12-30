using System.Text;
using BananaOS;
using BananaOS.Pages;
using UnityEngine;

namespace GTagFemaleModel
{
    /// <summary>
    /// Native BananaOS watch menu integration (auto-discovered by BananaOS v1.1+ when installed;
    /// soft dependency so GTagFemaleModel still loads cleanly without BananaOS).
    /// Shares the exact same clean 7-row controls and live profile state as ComputerInterface.
    /// </summary>
    public sealed class FemaleModelBananaPage : WatchPage
    {
        public override string Title => "Female Model";
        public override bool DisplayOnMainMenu => true;

        public override void OnPostModSetup()
        {
            selectionHandler.maxIndex = 6;
            selectionHandler.selectionText = " <color=#f274a8>></color> ";
        }

        public override void OnPageOpen()
        {
            selectionHandler.maxIndex = 6;
            selectionHandler.CheckSelection();
        }

        public override string OnGetScreenContent()
        {
            FemaleModelProfile p = GetProfile();
            StringBuilder sb = new StringBuilder();

            sb.AppendLine("<color=#f274a8>==</color> Female Model <color=#f274a8>==</color><size=0.65>");
            sb.AppendLine();

            string cup = FemaleModelProfile.GetCupSizeName(p.ChestSize);
            int waistPct = Mathf.RoundToInt(p.WaistTaper * 100f);
            int jigglePct = Mathf.RoundToInt(p.PhysicsStrength * 100f);

            sb.AppendLine(FormatRow(0, $"Enabled: {(p.Enabled ? "<color=#7ef29a>ON</color>" : "<color=#ff7b7b>OFF</color>")}"));
            sb.AppendLine(FormatRow(1, $"Cup Size: < {cup} >"));
            sb.AppendLine(FormatRow(2, $"Waist: {waistPct}%"));
            sb.AppendLine(FormatRow(3, $"Crop Tops: {(p.CropTopShirts ? "<color=#7ef29a>ON</color>" : "OFF")}"));
            sb.AppendLine(FormatRow(4, $"Jiggle: {(p.JigglePhysicsEnabled ? "<color=#7ef29a>ON</color>" : "OFF")}"));
            sb.AppendLine(FormatRow(5, $"Jiggle Power: {jigglePct}%"));
            sb.AppendLine(FormatRow(6, $"Network: {GetNetworkLabel()}"));

            sb.AppendLine();
            sb.Append("</size><size=0.42><color=#ffffff80> L/R: Adjust  ENTER: Toggle  BACK</color></size>");
            return sb.ToString();
        }

        public override void OnButtonPressed(WatchButtonType buttonType)
        {
            switch (buttonType)
            {
                case WatchButtonType.Up:
                    selectionHandler.MoveSelectionUp();
                    return;

                case WatchButtonType.Down:
                    selectionHandler.MoveSelectionDown();
                    return;

                case WatchButtonType.Back:
                    ReturnToMainMenu();
                    return;

                case WatchButtonType.Left:
                    StepRow(selectionHandler.currentIndex, -1);
                    return;

                case WatchButtonType.Right:
                    StepRow(selectionHandler.currentIndex, +1);
                    return;

                case WatchButtonType.Enter:
                    ToggleOrCycleRow(selectionHandler.currentIndex);
                    return;
            }
        }

        private string FormatRow(int index, string text)
        {
            return selectionHandler.IsSelectionIndex(index)
                ? " <color=#f274a8>></color> " + text
                : "   " + text;
        }

        private static void ToggleOrCycleRow(int idx)
        {
            FemaleModelProfile p = GetProfile();
            switch (idx)
            {
                case 0:
                    p.Enabled = !p.Enabled;
                    SetProfile(p);
                    break;
                case 1:
                    p.ChestSize = FemaleModelProfile.CycleCupSize(p.ChestSize);
                    SetProfile(p);
                    break;
                case 2:
                    p.WaistTaper = p.WaistTaper > 0.05f ? 0f : 0.70f;
                    p.HipCurve = p.WaistTaper;
                    SetProfile(p);
                    break;
                case 3:
                    p.CropTopShirts = !p.CropTopShirts;
                    SetProfile(p);
                    break;
                case 4:
                    p.JigglePhysicsEnabled = !p.JigglePhysicsEnabled;
                    SetProfile(p);
                    break;
                case 5:
                    p.PhysicsStrength = p.PhysicsStrength >= 0.95f ? 0.25f : Mathf.Clamp01(Mathf.Round((p.PhysicsStrength + 0.15f) * 20f) / 20f);
                    SetProfile(p);
                    break;
                case 6:
                    CycleNetworkScope(1);
                    break;
            }
        }

        private static void StepRow(int idx, int dir)
        {
            FemaleModelProfile p = GetProfile();
            switch (idx)
            {
                case 0:
                    p.Enabled = !p.Enabled;
                    SetProfile(p);
                    break;
                case 1:
                    p.ChestSize = FemaleModelProfile.StepCupSize(p.ChestSize, dir);
                    SetProfile(p);
                    break;
                case 2:
                    p.WaistTaper = Mathf.Clamp01(Mathf.Round((p.WaistTaper + dir * 0.05f) * 20f) / 20f);
                    p.HipCurve = p.WaistTaper;
                    SetProfile(p);
                    break;
                case 3:
                    p.CropTopShirts = !p.CropTopShirts;
                    SetProfile(p);
                    break;
                case 4:
                    p.JigglePhysicsEnabled = !p.JigglePhysicsEnabled;
                    SetProfile(p);
                    break;
                case 5:
                    p.PhysicsStrength = Mathf.Clamp(Mathf.Round((p.PhysicsStrength + dir * 0.05f) * 20f) / 20f, 0.10f, 1.0f);
                    SetProfile(p);
                    break;
                case 6:
                    CycleNetworkScope(dir);
                    break;
            }
        }

        private static string GetNetworkLabel()
        {
            NetworkSafetyScope scope = ModConfig.NetworkScope != null ? ModConfig.NetworkScope.Value : NetworkSafetyScope.AllLobbies;
            int peers = SafeNetChannelSync.Instance != null ? SafeNetChannelSync.Instance.ConfirmedPeerCount : 0;
            switch (scope)
            {
                case NetworkSafetyScope.AllLobbies: return $"All ({peers})";
                case NetworkSafetyScope.ModdedOnly: return $"Modded ({peers})";
                case NetworkSafetyScope.ModdedAndPrivate: return $"Priv+Mod ({peers})";
                default: return "Off";
            }
        }

        private static void CycleNetworkScope(int dir)
        {
            if (ModConfig.NetworkScope == null) return;
            int cur = (int)ModConfig.NetworkScope.Value;
            ModConfig.NetworkScope.Value = (NetworkSafetyScope)((cur + dir + 4) % 4);
            SafeNetChannelSync.Instance?.NotifyRoomStateChanged();
        }

        private static FemaleModelProfile GetProfile()
        {
            return FemaleModelManager.Instance != null
                ? FemaleModelManager.Instance.LocalProfile
                : FemaleModelProfile.CreateDefault();
        }

        private static void SetProfile(FemaleModelProfile profile)
        {
            if (FemaleModelManager.Instance != null)
            {
                FemaleModelManager.Instance.SetLocalProfile(profile, persistToConfig: true, broadcastToNetwork: true);
            }
        }
    }
}
