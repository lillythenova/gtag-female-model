using System;
using System.Text;
using ComputerInterface.Behaviors.UI;
using ComputerInterface.Enumerations;
using ComputerInterface.Extensions;
using ComputerInterface.Interfaces;
using ComputerInterface.Models;
using UnityEngine;

namespace GTagFemaleModel
{
    public sealed class FemaleModelComputerEntry : IComputerViewEntry
    {
        public string EntryName => "Female Model";
        public Type EntryComputerView => typeof(FemaleModelMainView);
    }

    public sealed class FemaleModelMainView : ComputerView
    {
        private readonly UISelectionHandler _sel;

        public FemaleModelMainView()
        {
            PrimaryColor = "f274a8";
            _sel = new UISelectionHandler(EKeyboardButton.Up, EKeyboardButton.Down, EKeyboardButton.Enter);
            _sel.MaxIndex = 6;
            _sel.ConfigureSelectionIndicator("<color=#f274a8>></color> ", "", "  ", "");
            _sel.OnSelected += OnRowSelected;
        }

        public override void OnViewShown(object[] arguments)
        {
            base.OnViewShown(arguments);
            UpdateViewScreen();
        }

        protected override string GetViewText()
        {
            FemaleModelProfile p = GetProfile();
            StringBuilder sb = new StringBuilder();

            sb.AppendLine("<color=#f274a8>FEMALE MODEL</color>");
            sb.AppendLine();

            string cup = FemaleModelProfile.GetCupSizeName(p.ChestSize);
            int waistPct = Mathf.RoundToInt(p.WaistTaper * 100f);
            int jigglePct = Mathf.RoundToInt(p.PhysicsStrength * 100f);
            string netLabel = GetNetworkLabel();

            sb.AppendLine(_sel.GetIndicatedText(0, $"Enabled       {(p.Enabled ? "ON" : "OFF")}"));
            sb.AppendLine(_sel.GetIndicatedText(1, $"Cup Size      < {cup} >"));
            sb.AppendLine(_sel.GetIndicatedText(2, $"Waist         {waistPct}%"));
            sb.AppendLine(_sel.GetIndicatedText(3, $"Crop Tops     {(p.CropTopShirts ? "ON" : "OFF")}"));
            sb.AppendLine(_sel.GetIndicatedText(4, $"Jiggle        {(p.JigglePhysicsEnabled ? "ON" : "OFF")}"));
            sb.AppendLine(_sel.GetIndicatedText(5, $"Jiggle Power  {jigglePct}%"));
            sb.AppendLine(_sel.GetIndicatedText(6, $"Networking    {netLabel}"));

            sb.AppendLine();
            sb.Append("<color=#ffffff70>UP/DOWN: Move  OPT1/OPT2: Adjust  BACK</color>");
            return sb.ToString();
        }

        private static string GetNetworkLabel()
        {
            NetworkSafetyScope scope = ModConfig.NetworkScope != null ? ModConfig.NetworkScope.Value : NetworkSafetyScope.AllLobbies;
            int peers = SafeNetChannelSync.Instance != null ? SafeNetChannelSync.Instance.ConfirmedPeerCount : 0;
            switch (scope)
            {
                case NetworkSafetyScope.AllLobbies: return $"All Lobbies ({peers})";
                case NetworkSafetyScope.ModdedOnly: return $"Modded Only ({peers})";
                case NetworkSafetyScope.ModdedAndPrivate: return $"Private + Modded ({peers})";
                default: return "Off";
            }
        }

        private void OnRowSelected(int idx)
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
            UpdateViewScreen();
        }

        public override void OnButtonPressed(EKeyboardButton pressedButton)
        {
            if (pressedButton == EKeyboardButton.Back)
            {
                ReturnToMainMenu();
                return;
            }

            if (_sel.HandleButtonPress(pressedButton))
            {
                UpdateViewScreen();
                return;
            }

            int dir = 0;
            if (pressedButton == EKeyboardButton.Left || pressedButton == EKeyboardButton.Option1) dir = -1;
            else if (pressedButton == EKeyboardButton.Right || pressedButton == EKeyboardButton.Option2) dir = 1;
            if (dir == 0) return;

            FemaleModelProfile p = GetProfile();
            switch (_sel.CurrentSelectionIndex)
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
            UpdateViewScreen();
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
