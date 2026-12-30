using System;
using System.Collections.Generic;
using UnityEngine;

namespace GTagFemaleModel
{
    /// <summary>
    /// Coordinates the local player's female Gorilla model and all networked remote players' female models.
    /// Handles rig attachment, live customization updates, config persistence, cosmetic refresh hooks,
    /// and clean restoration when players leave or disable their model.
    /// </summary>
    public sealed class FemaleModelManager : MonoBehaviour
    {
        public static FemaleModelManager Instance { get; private set; }

        private FemaleModelProfile _localProfile;
        private FemaleModelRig _localRigController;

        // Remote players indexed by Photon ActorNumber
        private readonly Dictionary<int, FemaleModelProfile> _remoteProfiles = new Dictionary<int, FemaleModelProfile>();
        private readonly Dictionary<int, FemaleModelRig> _remoteControllers = new Dictionary<int, FemaleModelRig>();
        private readonly List<int> _pruneBuffer = new List<int>();

        private float _nextRigScanTime;
        private bool _gameReady;

        public FemaleModelProfile LocalProfile => _localProfile;
        public int ActiveRemoteModelCount => _remoteControllers.Count;

        private void Awake()
        {
            Instance = this;
            _localProfile = ModConfig.ReadLocalProfile();
        }

        public void OnGameReady()
        {
            _gameReady = true;
            EnsureLocalRigAttached();

            // Subscribe to GorillaLibrary's worn cosmetic change event if loaded so clothing adapts instantly!
            if (Plugin.HasGorillaLibrary)
            {
                TrySubscribeCosmeticEvent();
            }
        }

        private void TrySubscribeCosmeticEvent()
        {
            try
            {
                if (GorillaLibrary.Events.Cosmetics != null)
                {
                    GorillaLibrary.Events.Cosmetics.OnWornCosmeticsUpdated += OnLocalCosmeticsUpdated;
                }
            }
            catch (Exception) { }
        }

        private void OnLocalCosmeticsUpdated()
        {
            if (_localRigController != null)
            {
                _localRigController.OnCosmeticsChanged();
            }
        }

        private void Update()
        {
            if (!_gameReady && GorillaTagger.Instance != null && GorillaTagger.Instance.offlineVRRig != null)
            {
                OnGameReady();
            }

            if (_gameReady && Time.time >= _nextRigScanTime)
            {
                _nextRigScanTime = Time.time + 0.75f;
                EnsureLocalRigAttached();
                ReconcileRemoteRigs();
            }
        }

        public void SetLocalProfile(FemaleModelProfile newProfile, bool persistToConfig = true, bool broadcastToNetwork = true)
        {
            FemaleModelProfile clean = newProfile.Sanitize();
            bool changed = !clean.Equals(_localProfile);
            _localProfile = clean;

            if (persistToConfig)
            {
                ModConfig.SaveLocalProfile(_localProfile);
            }

            EnsureLocalRigAttached();
            if (_localRigController != null)
            {
                _localRigController.ApplyProfile(_localProfile, forceRebuild: false);
            }

            if (changed && broadcastToNetwork && SafeNetChannelSync.Instance != null)
            {
                SafeNetChannelSync.Instance.MarkLocalProfileDirty();
            }
        }

        public void ForceRefreshAllVisuals()
        {
            if (_localRigController != null)
            {
                _localRigController.ApplyProfile(_localProfile, forceRebuild: true);
            }

            bool showRemote = ModConfig.ShowRemoteFemaleModels == null || ModConfig.ShowRemoteFemaleModels.Value;
            foreach (var kv in _remoteControllers)
            {
                if (kv.Value == null) continue;
                if (!showRemote)
                {
                    FemaleModelProfile hidden = _remoteProfiles.TryGetValue(kv.Key, out FemaleModelProfile p) ? p : FemaleModelProfile.CreateDefault();
                    hidden.Enabled = false;
                    kv.Value.ApplyProfile(hidden, forceRebuild: true);
                }
                else if (_remoteProfiles.TryGetValue(kv.Key, out FemaleModelProfile p))
                {
                    kv.Value.ApplyProfile(p, forceRebuild: true);
                }
            }
        }

        public void ApplyRemoteProfile(int actorNumber, FemaleModelProfile profile)
        {
            if (actorNumber <= 0) return;

            FemaleModelProfile clean = profile.Sanitize();
            _remoteProfiles[actorNumber] = clean;

            bool showRemote = ModConfig.ShowRemoteFemaleModels == null || ModConfig.ShowRemoteFemaleModels.Value;
            FemaleModelProfile displayProfile = clean;
            if (!showRemote) displayProfile.Enabled = false;

            VRRig rig = FindRemoteRigByActor(actorNumber);
            if (rig != null)
            {
                AttachOrUpdateRemoteRig(actorNumber, rig, displayProfile);
            }
        }

        public void RemoveRemotePlayer(int actorNumber)
        {
            _remoteProfiles.Remove(actorNumber);
            if (_remoteControllers.TryGetValue(actorNumber, out FemaleModelRig ctrl))
            {
                if (ctrl != null) ctrl.RestoreAndDestroy();
                _remoteControllers.Remove(actorNumber);
            }
        }

        public void ClearAllRemotePlayers()
        {
            foreach (var kv in _remoteControllers)
            {
                if (kv.Value != null) kv.Value.RestoreAndDestroy();
            }
            _remoteControllers.Clear();
            _remoteProfiles.Clear();
        }

        public void OnRigAdded(VRRig rig, NetPlayer player)
        {
            if (rig == null || player == null || player.IsLocal) return;
            int actor = player.ActorNumber;
            if (actor > 0 && _remoteProfiles.TryGetValue(actor, out FemaleModelProfile p))
            {
                bool showRemote = ModConfig.ShowRemoteFemaleModels == null || ModConfig.ShowRemoteFemaleModels.Value;
                if (!showRemote) p.Enabled = false;
                AttachOrUpdateRemoteRig(actor, rig, p);
            }
        }

        public void OnRigRemoved(VRRig rig)
        {
            if (rig == null) return;
            FemaleModelRig ctrl = rig.GetComponent<FemaleModelRig>();
            if (ctrl != null && ctrl != _localRigController)
            {
                _pruneBuffer.Clear();
                foreach (var kv in _remoteControllers)
                {
                    if (kv.Value == ctrl) _pruneBuffer.Add(kv.Key);
                }
                for (int i = 0; i < _pruneBuffer.Count; i++)
                {
                    _remoteControllers.Remove(_pruneBuffer[i]);
                }
                ctrl.RestoreAndDestroy();
            }
        }

        public void OnRigColorChanged(VRRig rig, Color color)
        {
            if (rig == null) return;
            FemaleModelRig ctrl = rig.GetComponent<FemaleModelRig>();
            if (ctrl != null)
            {
                ctrl.OnRigColorUpdated(color);
            }
        }

        private void EnsureLocalRigAttached()
        {
            if (GorillaTagger.Instance == null || GorillaTagger.Instance.offlineVRRig == null) return;
            VRRig localRig = GorillaTagger.Instance.offlineVRRig;

            if (_localRigController == null || _localRigController.gameObject != localRig.gameObject)
            {
                _localRigController = localRig.GetComponent<FemaleModelRig>();
                if (_localRigController == null)
                {
                    _localRigController = localRig.gameObject.AddComponent<FemaleModelRig>();
                }
                _localRigController.Initialize(localRig);
                _localRigController.ApplyProfile(_localProfile, forceRebuild: true);
            }
        }

        private void ReconcileRemoteRigs()
        {
            if (_remoteProfiles.Count == 0) return;

            bool showRemote = ModConfig.ShowRemoteFemaleModels == null || ModConfig.ShowRemoteFemaleModels.Value;

            foreach (var kv in _remoteProfiles)
            {
                int actor = kv.Key;
                VRRig rig = FindRemoteRigByActor(actor);
                if (rig == null) continue;

                if (!_remoteControllers.TryGetValue(actor, out FemaleModelRig ctrl) || ctrl == null || ctrl.gameObject != rig.gameObject)
                {
                    FemaleModelProfile display = kv.Value;
                    if (!showRemote) display.Enabled = false;
                    AttachOrUpdateRemoteRig(actor, rig, display);
                }
            }
        }

        private void AttachOrUpdateRemoteRig(int actorNumber, VRRig rig, FemaleModelProfile profile)
        {
            if (rig == null || rig.isOfflineVRRig) return;

            if (_remoteControllers.TryGetValue(actorNumber, out FemaleModelRig existing) && existing != null && existing.gameObject != rig.gameObject)
            {
                existing.RestoreAndDestroy();
                _remoteControllers.Remove(actorNumber);
            }

            FemaleModelRig ctrl = rig.GetComponent<FemaleModelRig>();
            if (ctrl == null)
            {
                ctrl = rig.gameObject.AddComponent<FemaleModelRig>();
            }
            ctrl.Initialize(rig);
            ctrl.ApplyProfile(profile, forceRebuild: false);
            _remoteControllers[actorNumber] = ctrl;
        }

        public static VRRig FindRemoteRigByActor(int actorNumber)
        {
            try
            {
                var rigs = VRRigCache.ActiveRigs;
                if (rigs != null)
                {
                    for (int i = 0; i < rigs.Count; i++)
                    {
                        VRRig r = rigs[i];
                        if (r == null || r.isOfflineVRRig) continue;
                        NetPlayer owner = r.Creator;
                        if (owner != null && !owner.IsLocal && owner.ActorNumber == actorNumber)
                            return r;
                    }
                }
            }
            catch (Exception) { }
            return null;
        }

        private void OnDestroy()
        {
            ClearAllRemotePlayers();
            if (_localRigController != null)
            {
                _localRigController.RestoreAndDestroy();
                _localRigController = null;
            }
        }
    }
}
