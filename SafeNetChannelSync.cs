using System;
using System.Collections.Generic;
using ExitGames.Client.Photon;
using Photon.Pun;
using Photon.Realtime;
using UnityEngine;

namespace GTagFemaleModel
{
    public struct SyncedPeerInfo
    {
        public int ActorNumber;
        public string NickName;
        public FemaleModelProfile Profile;
        public float LastSeenTime;
    }

    /// <summary>
    /// Ban-safe multiplayer networking for GTag Female Model:
    /// 1. ZERO CustomProperties — NEVER calls SetCustomProperties on players or rooms (100% compliant
    ///    with the GorillaLibrary safety policy and invisible to CustomProperty mod checkers!).
    /// 2. Official GorillaLibrary NetChannel transport (EventCode 71) with seamless receive compatibility
    ///    for BOTH GorillaLibrary 1.1.1 (working around its 3-vs-4 element receive bug) AND GorillaLibrary 1.1.2+.
    /// 3. Strictly respects NetworkSafetyScope (default: ModdedOnly — sends ZERO packets in public/vanilla rooms!).
    /// 4. Peer-targeted unicast/multicast (TargetActors) — customization updates are ONLY sent to confirmed
    ///    peers running this mod (ZERO packets sent if nobody else has it!).
    /// 5. Strict token-bucket rate limiter (max 4 pkt/s) + 0.25s edit debouncing + incoming flood guard
    ///    + 28-byte checksummed binary packets with full bounds clamping.
    /// </summary>
    public sealed class SafeNetChannelSync : MonoBehaviour
    {
        public static SafeNetChannelSync Instance { get; private set; }

        public const string ChannelName = "com.lilly.gorillatag.femalemodel.v1";
        public const byte NetChannelEventCode = 71; // Matches GorillaLibrary.Constants.NetChannelEventCode

        private const byte OpHello = 1;
        private const byte OpHelloAck = 2;
        private const byte OpProfileUpdate = 3;

        // Official GorillaLibrary NetChannel bridge (nullable when GorillaLibrary isn't installed)
        private GorillaLibraryChannelBridge _glChannel;
        private bool _rawEventSubscribed;

        // Room & peer state
        private bool _wasInSafeRoom;
        private string _lastRoomName;
        private readonly HashSet<int> _confirmedPeers = new HashSet<int>();
        private readonly HashSet<int> _knownRoomActors = new HashSet<int>();
        private readonly Dictionary<int, uint> _lastReceivedSeq = new Dictionary<int, uint>();
        private readonly Dictionary<int, float> _peerLastSeen = new Dictionary<int, float>();
        private readonly Dictionary<int, FemaleModelProfile> _peerProfiles = new Dictionary<int, FemaleModelProfile>();
        private readonly Dictionary<int, float> _rxRateWindowStart = new Dictionary<int, float>();
        private readonly Dictionary<int, int> _rxRateWindowCount = new Dictionary<int, int>();

        // Outgoing sequence & debounced dirty flag
        private uint _localSeq = 1;
        private bool _localProfileDirty;
        private float _dirtyFlushAllowedTime;

        // Paced outgoing send queue + strict token bucket (max 4 packets/sec, burst 6)
        private readonly Queue<Action> _sendQueue = new Queue<Action>();
        private float _tokens = 4f;
        private const float TokensPerSecond = 4f;
        private const float MaxTokens = 6f;
        private float _nextQueuePopTime;

        // Room scan timers
        private float _nextRoomActorScanTime;
        private float _nextInitialHelloRetryTime;
        private int _initialHelloAttempts;

        // Telemetry for UI
        public int ConfirmedPeerCount => _confirmedPeers.Count;
        public int PacketsSentCount { get; private set; }
        public int PacketsReceivedCount { get; private set; }
        public bool UsingGorillaLibraryChannel => _glChannel != null && _glChannel.IsReady;

        private void Awake()
        {
            Instance = this;
        }

        public void EnsureChannelInitialized()
        {
            if (Plugin.HasGorillaLibrary && _glChannel == null && PhotonNetwork.NetworkingClient != null)
            {
                try
                {
                    _glChannel = new GorillaLibraryChannelBridge(ChannelName, OnPacketFromGorillaLibrary);
                }
                catch (Exception ex)
                {
                    Plugin.Log?.LogWarning($"[NetChannel] GorillaLibrary NetChannel init fallback: {ex.Message}");
                    _glChannel = null;
                }
            }

            if (!_rawEventSubscribed && PhotonNetwork.NetworkingClient != null)
            {
                PhotonNetwork.NetworkingClient.EventReceived += OnRawPhotonEvent;
                _rawEventSubscribed = true;
            }
        }

        private void Update()
        {
            EnsureChannelInitialized();

            // Refill token bucket
            _tokens = Mathf.Min(MaxTokens, _tokens + TokensPerSecond * Time.deltaTime);

            bool safeRoomNow = Plugin.IsSafeNetworkingAllowedNow;
            string currentRoomName = GetCurrentRoomName();

            if (safeRoomNow && (!_wasInSafeRoom || !string.Equals(currentRoomName, _lastRoomName, StringComparison.Ordinal)))
            {
                OnEnteredSafeRoom(currentRoomName);
            }
            else if (!safeRoomNow && _wasInSafeRoom)
            {
                OnExitedSafeRoom();
            }
            _wasInSafeRoom = safeRoomNow;
            _lastRoomName = currentRoomName;

            if (!safeRoomNow) return;

            // Watch for new/departed players as a safety net alongside GorillaLibrary events
            if (Time.time >= _nextRoomActorScanTime)
            {
                _nextRoomActorScanTime = Time.time + 1.25f;
                ScanRoomPlayers();
                PruneDepartedPeers();
            }

            // Gentle 1-time follow-up discovery if nobody replied on initial join (e.g. while rigs were loading)
            if (_confirmedPeers.Count == 0 && _initialHelloAttempts < 2 && Time.time >= _nextInitialHelloRetryTime)
            {
                _initialHelloAttempts++;
                _nextInitialHelloRetryTime = Time.time + 3.5f;
                EnqueueHelloToAllOthers();
            }

            // Flush debounced local profile changes ONLY to confirmed peers!
            if (_localProfileDirty && Time.time >= _dirtyFlushAllowedTime && _tokens >= 1f)
            {
                _localProfileDirty = false;
                if (_confirmedPeers.Count > 0)
                {
                    SendProfileToConfirmedPeers(OpProfileUpdate);
                }
            }

            // Pace queued unicast/hello packets smoothly (<= 4/sec)
            if (_sendQueue.Count > 0 && Time.time >= _nextQueuePopTime && _tokens >= 1f)
            {
                _nextQueuePopTime = Time.time + 0.25f;
                Action act = _sendQueue.Dequeue();
                try { act?.Invoke(); } catch (Exception) { }
            }
        }

        public void NotifyRoomStateChanged()
        {
            // Evaluated cleanly on next Update frame
        }

        public void NotifyRoomLeft()
        {
            if (_wasInSafeRoom)
            {
                OnExitedSafeRoom();
                _wasInSafeRoom = false;
                _lastRoomName = null;
            }
        }

        public void NotifyPlayerEntered(NetPlayer player)
        {
            if (!Plugin.IsSafeNetworkingAllowedNow || player == null || player.IsLocal) return;
            int actor = player.ActorNumber;
            if (actor <= 0) return;

            if (_knownRoomActors.Add(actor) && !_confirmedPeers.Contains(actor))
            {
                int targetActor = actor;
                _sendQueue.Enqueue(() => SendProfileToSingleActor(targetActor, OpHello));
            }
        }

        public void NotifyPlayerLeft(NetPlayer player)
        {
            if (player == null) return;
            RemovePeer(player.ActorNumber);
        }

        public void MarkLocalProfileDirty()
        {
            _localProfileDirty = true;
            // Coalesce rapid slider drags into 1 tiny 28-byte packet!
            _dirtyFlushAllowedTime = Time.time + 0.25f;
        }

        public void RequestManualResync()
        {
            if (!Plugin.IsSafeNetworkingAllowedNow) return;
            _sendQueue.Clear();
            EnqueueHelloToAllOthers();
        }

        public List<SyncedPeerInfo> GetConnectedPeerSnapshots()
        {
            List<SyncedPeerInfo> list = new List<SyncedPeerInfo>(_confirmedPeers.Count);
            foreach (int actor in _confirmedPeers)
            {
                NetPlayer np = ResolveNetPlayer(actor);
                string nick = np != null && !string.IsNullOrEmpty(np.NickName) ? np.NickName : ("Player #" + actor);
                _peerProfiles.TryGetValue(actor, out FemaleModelProfile prof);
                _peerLastSeen.TryGetValue(actor, out float seen);
                list.Add(new SyncedPeerInfo
                {
                    ActorNumber = actor,
                    NickName = nick,
                    Profile = prof,
                    LastSeenTime = seen
                });
            }
            return list;
        }

        // =========================================================================
        // ROOM LIFECYCLE
        // =========================================================================
        private void OnEnteredSafeRoom(string roomName)
        {
            ClearPeerState();
            _initialHelloAttempts = 0;
            _nextInitialHelloRetryTime = Time.time + 2.5f;
            _nextRoomActorScanTime = Time.time + 1.5f;
            _localProfileDirty = false;

            // Snapshot initial players in room
            NetPlayer[] others = GetOtherNetPlayers();
            for (int i = 0; i < others.Length; i++)
            {
                if (others[i] != null && others[i].ActorNumber > 0)
                    _knownRoomActors.Add(others[i].ActorNumber);
            }

            if (others.Length > 0)
            {
                _initialHelloAttempts = 1;
                EnqueueHelloToAllOthers();
            }
        }

        private void OnExitedSafeRoom()
        {
            ClearPeerState();
            if (FemaleModelManager.Instance != null)
            {
                FemaleModelManager.Instance.ClearAllRemotePlayers();
            }
        }

        private void ClearPeerState()
        {
            _confirmedPeers.Clear();
            _knownRoomActors.Clear();
            _lastReceivedSeq.Clear();
            _peerLastSeen.Clear();
            _peerProfiles.Clear();
            _rxRateWindowStart.Clear();
            _rxRateWindowCount.Clear();
            _sendQueue.Clear();
        }

        private void ScanRoomPlayers()
        {
            NetPlayer[] others = GetOtherNetPlayers();
            for (int i = 0; i < others.Length; i++)
            {
                NetPlayer np = others[i];
                if (np == null || np.IsLocal || np.ActorNumber <= 0) continue;
                int actor = np.ActorNumber;
                if (_knownRoomActors.Add(actor) && !_confirmedPeers.Contains(actor))
                {
                    int targetActor = actor;
                    _sendQueue.Enqueue(() => SendProfileToSingleActor(targetActor, OpHello));
                }
            }
        }

        private void PruneDepartedPeers()
        {
            if (_confirmedPeers.Count == 0) return;
            List<int> stale = null;
            foreach (int actor in _confirmedPeers)
            {
                if (ResolveNetPlayer(actor) == null)
                {
                    if (stale == null) stale = new List<int>();
                    stale.Add(actor);
                }
            }
            if (stale != null)
            {
                for (int i = 0; i < stale.Count; i++)
                {
                    RemovePeer(stale[i]);
                }
            }
        }

        private void RemovePeer(int actorNumber)
        {
            if (actorNumber <= 0) return;
            _confirmedPeers.Remove(actorNumber);
            _knownRoomActors.Remove(actorNumber);
            _lastReceivedSeq.Remove(actorNumber);
            _peerLastSeen.Remove(actorNumber);
            _peerProfiles.Remove(actorNumber);
            _rxRateWindowStart.Remove(actorNumber);
            _rxRateWindowCount.Remove(actorNumber);

            if (FemaleModelManager.Instance != null)
            {
                FemaleModelManager.Instance.RemoveRemotePlayer(actorNumber);
            }
        }

        // =========================================================================
        // SAFE OUTGOING TRANSPORT (GorillaLibrary NetChannel -> EventCode 71)
        // =========================================================================
        private void EnqueueHelloToAllOthers()
        {
            _sendQueue.Enqueue(() =>
            {
                NetPlayer[] others = GetOtherNetPlayers();
                if (others.Length == 0) return;
                SendPayloadToPlayers(BuildLocalPacket(OpHello), others);
            });
        }

        private void SendProfileToSingleActor(int targetActor, byte opCode)
        {
            if (!Plugin.IsSafeNetworkingAllowedNow) return;
            NetPlayer target = ResolveNetPlayer(targetActor);
            if (target == null || target.IsLocal) return;

            byte[] packet = BuildLocalPacket(opCode);
            SendPayloadToSinglePlayer(packet, target);
        }

        private void SendProfileToConfirmedPeers(byte opCode)
        {
            if (!Plugin.IsSafeNetworkingAllowedNow || _confirmedPeers.Count == 0) return;

            List<NetPlayer> targets = new List<NetPlayer>(_confirmedPeers.Count);
            foreach (int actor in _confirmedPeers)
            {
                NetPlayer np = ResolveNetPlayer(actor);
                if (np != null && !np.IsLocal) targets.Add(np);
            }
            if (targets.Count == 0) return;

            SendPayloadToPlayers(BuildLocalPacket(opCode), targets);
        }

        private byte[] BuildLocalPacket(byte opCode)
        {
            FemaleModelProfile profile = FemaleModelManager.Instance != null
                ? FemaleModelManager.Instance.LocalProfile
                : FemaleModelProfile.CreateDefault();
            uint seq = ++_localSeq;
            return profile.EncodePacket(opCode, seq);
        }

        private void SendPayloadToSinglePlayer(byte[] payload, NetPlayer target)
        {
            if (!ConsumeSendToken()) return;
            if (!Plugin.IsSafeNetworkingAllowedNow || target == null) return;

            try
            {
                if (_glChannel != null && _glChannel.IsReady)
                {
                    _glChannel.SendUnicast(payload, target);
                }
                else
                {
                    SendRawNetChannelFormat(payload, msgType: 2, new[] { target.ActorNumber });
                }
                PacketsSentCount++;
            }
            catch (Exception) { }
        }

        private void SendPayloadToPlayers(byte[] payload, IList<NetPlayer> targets)
        {
            if (targets == null || targets.Count == 0) return;
            if (!ConsumeSendToken()) return;
            if (!Plugin.IsSafeNetworkingAllowedNow) return;

            try
            {
                if (_glChannel != null && _glChannel.IsReady)
                {
                    _glChannel.SendMulticast(payload, targets);
                }
                else
                {
                    int[] actorIds = new int[targets.Count];
                    for (int i = 0; i < targets.Count; i++) actorIds[i] = targets[i].ActorNumber;
                    SendRawNetChannelFormat(payload, msgType: 1, actorIds);
                }
                PacketsSentCount++;
            }
            catch (Exception) { }
        }

        /// <summary>
        /// Exact wire-compatible fallback if GorillaLibrary isn't installed:
        /// Uses GorillaLibrary's EventCode 71 + EventCaching.DoNotCache + TargetActors (zero CustomProperties!).
        /// </summary>
        private static void SendRawNetChannelFormat(byte[] payload, int msgType, int[] targetActors)
        {
            if (targetActors == null || targetActors.Length == 0) return;
            if (!PhotonNetwork.InRoom) return;

            object[] wire = new object[] { ChannelName, msgType, payload };
            RaiseEventOptions opts = new RaiseEventOptions
            {
                TargetActors = targetActors,
                CachingOption = EventCaching.DoNotCache
            };
            PhotonNetwork.RaiseEvent(NetChannelEventCode, wire, opts, SendOptions.SendReliable);
        }

        private bool ConsumeSendToken()
        {
            if (_tokens < 1f) return false;
            _tokens -= 1f;
            return true;
        }

        // =========================================================================
        // SAFE INCOMING RECEIVE (Supports GorillaLibrary 1.1.1 AND 1.1.2+ with Dedup!)
        // =========================================================================
        private void OnPacketFromGorillaLibrary(NetPlayer sender, byte[] payload)
        {
            if (sender == null || sender.IsLocal) return;
            HandleIncomingPacket(sender.ActorNumber, payload);
        }

        private void OnRawPhotonEvent(EventData ev)
        {
            if (ev == null || ev.Code != NetChannelEventCode) return;
            if (!Plugin.IsSafeNetworkingAllowedNow) return;

            int senderActor = ev.Sender;
            if (senderActor <= 0) return;
            if (PhotonNetwork.LocalPlayer != null && senderActor == PhotonNetwork.LocalPlayer.ActorNumber) return;

            object[] arr = ev.CustomData as object[];
            if (arr == null || (arr.Length != 3 && arr.Length != 4)) return;

            string ch = arr[0] as string;
            if (!string.Equals(ch, ChannelName, StringComparison.Ordinal)) return;

            // GorillaLibrary 1.1.1 sends payload at arr[2] (len 3); future/4-element formats use arr[3]
            byte[] payload = (arr.Length == 3 ? arr[2] : arr[3]) as byte[];
            if (payload == null) return;

            HandleIncomingPacket(senderActor, payload);
        }

        private void HandleIncomingPacket(int senderActor, byte[] payload)
        {
            if (!Plugin.IsSafeNetworkingAllowedNow) return;
            if (senderActor <= 0 || payload == null || payload.Length != FemaleModelProfile.WireByteLength) return;

            // Per-sender incoming flood guard (max 10 packets/sec per remote player)
            float now = Time.time;
            if (!_rxRateWindowStart.TryGetValue(senderActor, out float winStart) || now - winStart > 1.0f)
            {
                _rxRateWindowStart[senderActor] = now;
                _rxRateWindowCount[senderActor] = 1;
            }
            else
            {
                int count = _rxRateWindowCount[senderActor] + 1;
                _rxRateWindowCount[senderActor] = count;
                if (count > 10) return;
            }

            if (!FemaleModelProfile.TryDecodePacket(payload, out byte opCode, out uint seq, out FemaleModelProfile profile))
                return;

            // Sequence deduplication (ensures ZERO double-handling when both GL NetChannel & raw listener fire!)
            if (_lastReceivedSeq.TryGetValue(senderActor, out uint prevSeq) && seq <= prevSeq && (prevSeq - seq) < 100000u)
                return;
            _lastReceivedSeq[senderActor] = seq;

            PacketsReceivedCount++;
            bool isNewPeer = _confirmedPeers.Add(senderActor);
            _knownRoomActors.Add(senderActor);
            _peerProfiles[senderActor] = profile;
            _peerLastSeen[senderActor] = now;

            if (FemaleModelManager.Instance != null)
            {
                FemaleModelManager.Instance.ApplyRemoteProfile(senderActor, profile);
            }

            // Politely reply ONCE with our own profile when a new peer says Hello!
            if (opCode == OpHello || isNewPeer)
            {
                int replyTarget = senderActor;
                _sendQueue.Enqueue(() => SendProfileToSingleActor(replyTarget, OpHelloAck));
            }
        }

        // =========================================================================
        // PLAYER RESOLUTION HELPERS
        // =========================================================================
        private static NetPlayer[] GetOtherNetPlayers()
        {
            try
            {
                if (NetworkSystem.Instance != null && NetworkSystem.Instance.InRoom)
                {
                    NetPlayer[] others = NetworkSystem.Instance.PlayerListOthers;
                    if (others != null) return others;
                }
            }
            catch (Exception) { }

            try
            {
                if (PhotonNetwork.InRoom && PhotonNetwork.PlayerListOthers != null)
                {
                    Player[] pOthers = PhotonNetwork.PlayerListOthers;
                    List<NetPlayer> list = new List<NetPlayer>(pOthers.Length);
                    for (int i = 0; i < pOthers.Length; i++)
                    {
                        NetPlayer np = NetPlayer.Get(pOthers[i]);
                        if (np != null && !np.IsLocal) list.Add(np);
                    }
                    return list.ToArray();
                }
            }
            catch (Exception) { }

            return Array.Empty<NetPlayer>();
        }

        private static NetPlayer ResolveNetPlayer(int actorNumber)
        {
            if (actorNumber <= 0) return null;
            try
            {
                if (NetworkSystem.Instance != null && NetworkSystem.Instance.InRoom)
                {
                    NetPlayer p = NetworkSystem.Instance.GetPlayer(actorNumber);
                    if (p != null) return p;
                }
            }
            catch (Exception) { }

            try
            {
                if (PhotonNetwork.CurrentRoom != null)
                {
                    Player pp = PhotonNetwork.CurrentRoom.GetPlayer(actorNumber);
                    if (pp != null) return NetPlayer.Get(pp);
                }
            }
            catch (Exception) { }

            return null;
        }

        private static string GetCurrentRoomName()
        {
            try
            {
                if (NetworkSystem.Instance != null && NetworkSystem.Instance.InRoom)
                    return NetworkSystem.Instance.RoomName ?? "";
            }
            catch (Exception) { }

            try
            {
                if (PhotonNetwork.InRoom && PhotonNetwork.CurrentRoom != null)
                    return PhotonNetwork.CurrentRoom.Name ?? "";
            }
            catch (Exception) { }

            return "";
        }

        private void OnDestroy()
        {
            if (_rawEventSubscribed && PhotonNetwork.NetworkingClient != null)
            {
                PhotonNetwork.NetworkingClient.EventReceived -= OnRawPhotonEvent;
                _rawEventSubscribed = false;
            }
            if (_glChannel != null)
            {
                _glChannel.Dispose();
                _glChannel = null;
            }
        }
    }

    /// <summary>
    /// Isolated wrapper around GorillaLibrary.Models.NetChannel so GorillaLibrary types
    /// are only loaded by the CLR when GorillaLibrary.dll is actually present in BepInEx/plugins.
    /// </summary>
    internal sealed class GorillaLibraryChannelBridge : IDisposable
    {
        private GorillaLibrary.Models.NetChannel _channel;
        private readonly Action<NetPlayer, byte[]> _onBytes;

        public bool IsReady => _channel != null;

        public GorillaLibraryChannelBridge(string channelName, Action<NetPlayer, byte[]> onBytes)
        {
            _onBytes = onBytes;
            _channel = new GorillaLibrary.Models.NetChannel(channelName);
            _channel.OnReceivedMessage += OnChannelMessage;
        }

        public void SendUnicast(byte[] payload, NetPlayer target)
        {
            if (_channel != null && target != null)
            {
                _channel.SendMessage(payload, target);
            }
        }

        public void SendMulticast(byte[] payload, IEnumerable<NetPlayer> targets)
        {
            if (_channel != null && targets != null)
            {
                _channel.SendMessage(payload, targets);
            }
        }

        private void OnChannelMessage(GorillaLibrary.Models.NetChannelMessage message)
        {
            if (message == null || message.Sender == null) return;
            if (message.TryGetValue<byte[]>(out byte[] bytes) && bytes != null)
            {
                _onBytes?.Invoke(message.Sender, bytes);
            }
        }

        public void Dispose()
        {
            if (_channel != null)
            {
                try
                {
                    _channel.OnReceivedMessage -= OnChannelMessage;
                    _channel.Dispose();
                }
                catch (Exception) { }
                _channel = null;
            }
        }
    }
}
