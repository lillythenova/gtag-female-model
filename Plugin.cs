using System;
using System.Collections;
using System.Reflection;
using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Logging;
using Photon.Pun;
using UnityEngine;

[assembly: AssemblyVersion(GTagFemaleModel.Plugin.PluginVersion + ".0")]
[assembly: AssemblyFileVersion(GTagFemaleModel.Plugin.PluginVersion + ".0")]
[assembly: AssemblyInformationalVersion(GTagFemaleModel.Plugin.PluginVersion)]

namespace GTagFemaleModel
{
    [GorillaLibrary.Attributes.ModdedGamemode]
    [BepInDependency("dev.gorillalibrary", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("tonimacaroni.computerinterface", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("Husky.BananaOS", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    public class Plugin : BaseUnityPlugin
    {
        public const string PluginGuid = "com.lilly.gorillatag.femalemodel";
        public const string PluginName = "GTag Female Model";
        public const string PluginVersion = "1.0.0";

        internal static ManualLogSource Log;
        internal static bool HasGorillaLibrary { get; private set; }
        internal static bool InModdedGamemodeCallback { get; private set; }

        private GameObject _runtimeRoot;

        /// <summary>
        /// True when currently inside a verified modded lobby (either via GorillaLibrary/Utilla callback
        /// or room gameMode string containing "MODDED").
        /// </summary>
        public static bool IsInModdedRoom
        {
            get
            {
                if (!IsInAnyRoom) return false;
                if (InModdedGamemodeCallback) return true;

                try
                {
                    if (NetworkSystem.Instance != null)
                    {
                        string gm = NetworkSystem.Instance.GameModeString;
                        if (!string.IsNullOrEmpty(gm) && gm.IndexOf("MODDED", StringComparison.OrdinalIgnoreCase) >= 0)
                            return true;
                    }
                }
                catch (Exception) { }

                try
                {
                    var room = PhotonNetwork.CurrentRoom;
                    if (room != null && room.CustomProperties != null
                        && room.CustomProperties.TryGetValue("gameMode", out object gmObj)
                        && gmObj != null
                        && gmObj.ToString().IndexOf("MODDED", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        return true;
                    }
                }
                catch (Exception) { }

                return false;
            }
        }

        public static bool IsInPrivateRoom
        {
            get
            {
                if (!IsInAnyRoom) return false;
                try
                {
                    if (NetworkSystem.Instance != null && NetworkSystem.Instance.SessionIsPrivate)
                        return true;
                }
                catch (Exception) { }

                try
                {
                    var room = PhotonNetwork.CurrentRoom;
                    if (room != null && !room.IsVisible)
                        return true;
                }
                catch (Exception) { }

                return false;
            }
        }

        public static bool IsInAnyRoom
        {
            get
            {
                try
                {
                    if (NetworkSystem.Instance != null && NetworkSystem.Instance.InRoom)
                        return true;
                }
                catch (Exception) { }

                try
                {
                    return PhotonNetwork.InRoom && PhotonNetwork.CurrentRoom != null;
                }
                catch (Exception) { }

                return false;
            }
        }

        /// <summary>
        /// Enforces our ban-safe networking policy (ephemeral RaiseEvent / NetChannel EventCode 71 only —
        /// ZERO CustomProperties, ZERO Photon RPCs, peer-targeted TargetActors updates):
        /// - Respects user's NetworkSafetyScope (default: AllLobbies, just like GorillaShirts!).
        /// </summary>
        public static bool IsSafeNetworkingAllowedNow
        {
            get
            {
                if (!IsInAnyRoom) return false;
                NetworkSafetyScope scope = ModConfig.NetworkScope != null
                    ? ModConfig.NetworkScope.Value
                    : NetworkSafetyScope.AllLobbies;

                switch (scope)
                {
                    case NetworkSafetyScope.DisabledLocalOnly:
                        return false;
                    case NetworkSafetyScope.ModdedOnly:
                        return IsInModdedRoom;
                    case NetworkSafetyScope.ModdedAndPrivate:
                        return IsInModdedRoom || IsInPrivateRoom;
                    case NetworkSafetyScope.AllLobbies:
                        return true;
                    default:
                        return false;
                }
            }
        }

        private void Awake()
        {
            Log = Logger;
            ModConfig.Bind(Config);
            HasGorillaLibrary = Chainloader.PluginInfos != null && Chainloader.PluginInfos.ContainsKey("dev.gorillalibrary");

            _runtimeRoot = new GameObject("GTagFemaleModel_Runtime");
            DontDestroyOnLoad(_runtimeRoot);

            _runtimeRoot.AddComponent<FemaleModelManager>();
            _runtimeRoot.AddComponent<SafeNetChannelSync>();

            if (HasGorillaLibrary)
            {
                TryHookGorillaLibraryEvents();
            }

            Log.LogInfo($"{PluginName} v{PluginVersion} loaded! Open 'Female Model' on ComputerInterface or your BananaOS Watch. " +
                        $"Networking: GorillaLibrary NetChannel (Zero CustomProperties, Scope={ModConfig.NetworkScope.Value}).");
        }

        private void Start()
        {
            StartCoroutine(WaitForGorillaRigReady());
        }

        private IEnumerator WaitForGorillaRigReady()
        {
            float waited = 0f;
            while (waited < 20f && (GorillaTagger.Instance == null || GorillaTagger.Instance.offlineVRRig == null))
            {
                yield return new WaitForSeconds(0.4f);
                waited += 0.4f;
            }
            yield return new WaitForSeconds(0.4f);

            if (FemaleModelManager.Instance != null)
            {
                FemaleModelManager.Instance.OnGameReady();
            }
            if (SafeNetChannelSync.Instance != null)
            {
                SafeNetChannelSync.Instance.EnsureChannelInitialized();
            }
        }

        private void TryHookGorillaLibraryEvents()
        {
            try
            {
                GorillaLibraryHookBridge.Subscribe(
                    onGameInit: () =>
                    {
                        if (FemaleModelManager.Instance != null) FemaleModelManager.Instance.OnGameReady();
                        if (SafeNetChannelSync.Instance != null) SafeNetChannelSync.Instance.EnsureChannelInitialized();
                    },
                    onRigAdded: (rig, player) =>
                    {
                        if (FemaleModelManager.Instance != null) FemaleModelManager.Instance.OnRigAdded(rig, player);
                    },
                    onRigRemoved: (rig) =>
                    {
                        if (FemaleModelManager.Instance != null) FemaleModelManager.Instance.OnRigRemoved(rig);
                    },
                    onColorChanged: (rig, color) =>
                    {
                        if (FemaleModelManager.Instance != null) FemaleModelManager.Instance.OnRigColorChanged(rig, color);
                    },
                    onRoomJoined: () =>
                    {
                        if (SafeNetChannelSync.Instance != null) SafeNetChannelSync.Instance.NotifyRoomStateChanged();
                    },
                    onRoomLeft: () =>
                    {
                        InModdedGamemodeCallback = false;
                        if (SafeNetChannelSync.Instance != null) SafeNetChannelSync.Instance.NotifyRoomLeft();
                    },
                    onPlayerEntered: (player) =>
                    {
                        if (SafeNetChannelSync.Instance != null) SafeNetChannelSync.Instance.NotifyPlayerEntered(player);
                    },
                    onPlayerLeft: (player) =>
                    {
                        if (SafeNetChannelSync.Instance != null) SafeNetChannelSync.Instance.NotifyPlayerLeft(player);
                    }
                );
            }
            catch (Exception ex)
            {
                Log.LogWarning($"GorillaLibrary event bridge fallback (will use runtime polling): {ex.Message}");
            }
        }

        [GorillaLibrary.Attributes.ModdedGamemodeJoin]
        private void OnModdedJoin(string gamemode)
        {
            InModdedGamemodeCallback = true;
            Log.LogInfo($"Joined modded lobby ({gamemode}) — safe NetChannel networking enabled.");
            if (SafeNetChannelSync.Instance != null) SafeNetChannelSync.Instance.NotifyRoomStateChanged();
        }

        [GorillaLibrary.Attributes.ModdedGamemodeLeave]
        private void OnModdedLeave(string gamemode)
        {
            InModdedGamemodeCallback = false;
            if (SafeNetChannelSync.Instance != null) SafeNetChannelSync.Instance.NotifyRoomLeft();
        }
    }

    /// <summary>
    /// Isolated static helper so GorillaLibrary types are only JIT-touched when GorillaLibrary is present.
    /// </summary>
    internal static class GorillaLibraryHookBridge
    {
        public static void Subscribe(
            Action onGameInit,
            Action<VRRig, NetPlayer> onRigAdded,
            Action<VRRig> onRigRemoved,
            Action<VRRig, Color> onColorChanged,
            Action onRoomJoined,
            Action onRoomLeft,
            Action<NetPlayer> onPlayerEntered,
            Action<NetPlayer> onPlayerLeft)
        {
            if (GorillaLibrary.Events.Core != null)
                GorillaLibrary.Events.Core.OnGameInitialized += onGameInit;
            if (GorillaLibrary.Events.Rig != null)
            {
                GorillaLibrary.Events.Rig.OnRigAdded += onRigAdded;
                GorillaLibrary.Events.Rig.OnRigRemoved += onRigRemoved;
                GorillaLibrary.Events.Rig.OnColourChanged += onColorChanged;
            }
            if (GorillaLibrary.Events.Room != null)
            {
                GorillaLibrary.Events.Room.OnRoomJoined += onRoomJoined;
                GorillaLibrary.Events.Room.OnRoomLeft += onRoomLeft;
            }
            if (GorillaLibrary.Events.Player != null)
            {
                GorillaLibrary.Events.Player.OnPlayerEnteredRoom += onPlayerEntered;
                GorillaLibrary.Events.Player.OnPlayerLeftRoom += onPlayerLeft;
            }
        }
    }
}
