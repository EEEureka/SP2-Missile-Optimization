using System;
using System.Collections.Generic;
using Assets.Scripts;
using Assets.Scripts.Craft.Parts.Modifiers.Weapons;
using Assets.Scripts.Flight;
using Assets.Scripts.Flight.WorldObjects.Combat.Targets;
using Assets.Scripts.Multiplayer;
using FishNet.Connection;
using UnityEngine;

namespace SP2MissileOptimization
{
    internal sealed class MissileRelayHost : MonoBehaviour
    {
        // Extends the byte-valued client message namespace at the two modded endpoints.
        internal const FlightSceneClientRpcType RelayType = (FlightSceneClientRpcType)178;
        private const int EventLimit = 128, WeaponLimit = 1024;
        private const string MissileExplosion = "MissileExplosion";
        internal static MissileRelayHost Instance { get; private set; }

        private sealed class Peer
        {
            internal NetworkPlayerScript Player;
            internal NetworkConnection Connection;
            internal readonly MissileRelayPeer Support = new MissileRelayPeer();
        }

        private sealed class WeaponTrack
        {
            internal MissileScript Missile;
            internal readonly MissilePositionHistory Path = new MissilePositionHistory();
        }

        internal sealed class NativeBlast
        {
            internal MissileRelayHost Owner;
            internal RelayBlastKey Key;
            internal float ArrivedAt, Force, Radius, Core;
            internal bool Ready, Used;
            internal List<MissileScript> AlreadyHit;
        }

        private readonly Dictionary<int, Peer> _peers = new Dictionary<int, Peer>();
        private readonly HashSet<int> _present = new HashSet<int>();
        private readonly List<int> _leaving = new List<int>();
        private readonly Dictionary<RelayWeaponId, WeaponTrack> _weapons = new Dictionary<RelayWeaponId, WeaponTrack>();
        private readonly List<RelayWeaponId> _staleWeapons = new List<RelayWeaponId>();
        private readonly Dictionary<RelayBlastKey, NativeBlast> _blasts = new Dictionary<RelayBlastKey, NativeBlast>();
        private readonly Dictionary<RelayBlastKey, MissileRelayPacket> _pending = new Dictionary<RelayBlastKey, MissileRelayPacket>();
        private readonly List<RelayBlastKey> _expired = new List<RelayBlastKey>();
        private FlightSceneNetworkScript _network;
        private float _scanAt, _lastPhysicsTime;
        private int _localId = -1;
        private bool _warned;

        private void Awake()
        {
            Instance = this;
        }

        private void OnDestroy()
        {
            Instance = null;
            Bind(null);
        }

        private void Update()
        {
            var scene = FlightSceneScript.Instance;
            var network = scene != null ? scene.FlightSceneNetwork : null;
            if (network == null || !network.IsClientInitialized) network = null;
            if (!ReferenceEquals(_network, network)) Bind(network);
            if (_network == null) return;

            float now = Time.unscaledTime, physics = _network.PhysicsTime;
            if (physics < _lastPhysicsTime - 0.2f) ClearHistory();
            _lastPhysicsTime = physics;
            if (now >= _scanAt)
            {
                _scanAt = now + 0.25f;
                ScanPlayers(scene, now);
                CleanBlasts(now);
                CleanWeapons(physics);
            }
            if (_pending.Count != 0) ApplyPending(physics);
        }

        private void Bind(FlightSceneNetworkScript network)
        {
            if (_network != null) _network.UnsubscribeFromClientRpc(RelayType, Receive);
            _network = network;
            _localId = -1;
            _scanAt = 0f;
            _lastPhysicsTime = 0f;
            _peers.Clear();
            ClearHistory();
            if (_network != null) _network.SubscribeToClientRpc(RelayType, Receive, allowMultipleSubscribers: true);
        }

        private void ClearHistory()
        {
            _weapons.Clear(); _blasts.Clear(); _pending.Clear();
        }

        private void ScanPlayers(FlightSceneScript scene, float now)
        {
            int local = -1;
            foreach (var player in scene.LocalPlayers)
            {
                var networkPlayer = player?.NetworkPlayer;
                if (networkPlayer != null && !networkPlayer.IsNPC && !player.IsUnloaded && player.IsPrimaryLocal)
                {
                    local = networkPlayer.PlayerId;
                    break;
                }
            }
            if (local != _localId)
            {
                _localId = local;
                _peers.Clear();
                ClearHistory();
            }
            if (_localId < 0) return;
            _present.Clear();
            foreach (var flightPlayer in scene.AllPlayers)
            {
                var player = flightPlayer?.NetworkPlayer;
                if (player == null || player.IsNPC || flightPlayer.IsUnloaded || flightPlayer.IsLocal) continue;
                var owner = player.Owner;
                if (owner == null || !owner.IsValid) continue;
                int id = player.PlayerId;
                if (id < 0 || !_present.Add(id)) continue;
                if (!_peers.TryGetValue(id, out var peer) || peer.Player != player || !Equals(peer.Connection, owner))
                    _peers[id] = peer = new Peer { Player = player, Connection = owner };
                if (peer.Support.ShouldProbe(now))
                    Send(peer, new MissileRelayPacket { Kind = MissileRelayKind.Probe, Sender = _localId,
                        Recipient = id, Ticket = peer.Support.LocalTicket });
            }
            _leaving.Clear();
            foreach (var entry in _peers)
                if (!_present.Contains(entry.Key)) _leaving.Add(entry.Key);
            foreach (int id in _leaving) _peers.Remove(id);
        }

        private void Receive(ArraySegment<byte> bytes)
        {
            if (_localId < 0 || !MissileRelayPacket.TryDecode(bytes, out var packet) || packet.Recipient != _localId ||
                !_peers.TryGetValue(packet.Sender, out var peer)) return;
            float now = Time.unscaledTime;
            switch (packet.Kind)
            {
                case MissileRelayKind.Probe:
                    peer.Support.Learn(packet.Ticket, now);
                    Send(peer, new MissileRelayPacket { Kind = MissileRelayKind.Ready, Sender = _localId,
                        Recipient = packet.Sender, Ticket = packet.Ticket });
                    break;
                case MissileRelayKind.Ready:
                    peer.Support.Confirm(packet.Ticket, now);
                    break;
                case MissileRelayKind.Intercept:
                    if (peer.Support.Accept(packet.Ticket, now) && _pending.Count < EventLimit &&
                        MissileRelayRules.IsCurrent(_network.PhysicsTime, packet.Time))
                    {
                        var key = new RelayBlastKey(packet.Sender, packet.Center, packet.Scale);
                        if (!_pending.ContainsKey(key)) _pending.Add(key, packet);
                    }
                    break;
            }
        }

        private void Send(Peer peer, MissileRelayPacket packet)
        {
            if (_network == null || !_network.IsClientInitialized || peer.Player == null ||
                peer.Connection == null || !peer.Connection.IsValid || !Equals(peer.Connection, peer.Player.Owner)) return;
            try
            {
                _network.SendTargetRpc(RelayType, new ArraySegment<byte>(packet.Encode()), peer.Connection);
            }
            catch (Exception error)
            {
                // A disconnect can race the send. The native explosion always goes through.
                if (!_warned) Debug.LogWarning("Missile Optimization relay unavailable: " + error.GetType().Name);
                _warned = true;
            }
        }

        internal void Observe(MissileScript missile)
        {
            if (_network == null || _localId < 0 || !TryIdentify(missile, out var id)) return;
            float time = _network.PhysicsTime;
            if (!_weapons.TryGetValue(id, out var track) || !ReferenceEquals(track.Missile, missile))
            {
                if (_weapons.Count >= WeaponLimit) return;
                _weapons[id] = track = new WeaponTrack { Missile = missile };
            }
            var position = missile.PartScript.Body.RigidBody.position;
            track.Path.Add(time, Point(Utility.ConvertFloatingOriginToAbsolutePosition(position)));
        }

        internal void NotifyIntercept(FlightSceneNetworkScript network, CreateExplosionInfo info,
            MissileScript interceptor, EnemyWeaponMissileTarget target)
        {
            if (network != _network || _localId < 0 || info?.ExplosionPrefabName != MissileExplosion ||
                info.AttackerPlayerId != _localId ||
                !TryIdentify(interceptor, out var source, allowDetonated: true) || source.Player != _localId ||
                !TryIdentify(target.Missile, out var destination) || destination.Player == _localId ||
                !_peers.TryGetValue(destination.Player, out var peer)) return;
            Guid ticket = peer.Support.SendTicket(Time.unscaledTime);
            if (ticket == Guid.Empty) return;

            // Keep the stock center for event correlation and encode the separate
            // blast offset in the target's axes, without applying part scale.
            Vector3 center = info.GlobalPosition.ToVector3();
            var anchor = target.Missile.PartScript.transform;
            Vector3 offset = center - Utility.ConvertFloatingOriginToAbsolutePosition(anchor.position);
            Send(peer, new MissileRelayPacket { Kind = MissileRelayKind.Intercept, Sender = _localId,
                Recipient = destination.Player, Ticket = ticket, Interceptor = source, Target = destination,
                Center = Point(center), LocalOffset = Point(anchor.InverseTransformDirection(offset)),
                Time = _network.PhysicsTime, Scale = info.ExplosionScale });
        }

        internal NativeBlast BeginBlast(FlightSceneNetworkScript network, CreateExplosionInfo info)
        {
            if (network != _network || _localId < 0 || info?.ExplosionPrefabName != MissileExplosion ||
                !info.AttackerPlayerId.HasValue || info.AttackerPlayerId.Value == _localId ||
                !_peers.ContainsKey(info.AttackerPlayerId.Value) || !info.IsValid()) return null;
            return new NativeBlast { Owner = this, ArrivedAt = Time.unscaledTime,
                Key = new RelayBlastKey(info.AttackerPlayerId.Value, Point(info.GlobalPosition.ToVector3()), info.ExplosionScale) };
        }

        internal void EndBlast(NativeBlast blast)
        {
            if (!blast.Ready || _blasts.Count >= EventLimit) return;
            if (_blasts.TryGetValue(blast.Key, out var previous))
            {
                // Identical native explosions cannot be attributed to separate intercepts safely.
                previous.Used = true;
            }
            else _blasts.Add(blast.Key, blast);
        }

        private void ApplyPending(float physics)
        {
            _expired.Clear();
            foreach (var entry in _pending)
            {
                var packet = entry.Value;
                if (!MissileRelayRules.IsCurrent(physics, packet.Time) || FlightSceneScript.IsPeacefulMode ||
                    !_peers.TryGetValue(packet.Sender, out var peer) || !peer.Support.Accept(packet.Ticket, Time.unscaledTime))
                {
                    _expired.Add(entry.Key);
                    continue;
                }
                if (!_blasts.TryGetValue(entry.Key, out var blast) ||
                    Time.unscaledTime - blast.ArrivedAt > MissileRelayRules.EventLife) continue;
                if (blast.Used) { _expired.Add(entry.Key); continue; }
                if (!_weapons.TryGetValue(packet.Target, out var target) || !IsLocalLiveTarget(target.Missile, packet.Target))
                {
                    _expired.Add(entry.Key);
                    continue;
                }
                if (blast.AlreadyHit?.Contains(target.Missile) == true)
                {
                    blast.Used = true;
                    _expired.Add(entry.Key);
                    continue;
                }
                // History confirms the two weapons were near the same native explosion.
                // It is not used to place the directed blast or measure its damage.
                float evidenceRadius = Mathf.Max(6f, blast.Radius);
                if (!_weapons.TryGetValue(packet.Interceptor, out var source) ||
                    !source.Path.PassedNear(packet.Time, packet.Center, evidenceRadius) ||
                    !target.Path.PassedNear(packet.Time, packet.Center, evidenceRadius)) continue;

                var part = target.Missile.PartScript;
                var offset = packet.LocalOffset;
                Vector3 currentOffset = part.transform.TransformDirection(new Vector3(offset.X, offset.Y, offset.Z));
                // The directed center is part.transform.position + currentOffset.
                // Use the offset directly to avoid subtracting two world positions.
                float distance = currentOffset.magnitude;
                float force = MissileRelayRules.BlastForce(blast.Force, blast.Radius, blast.Core, distance);
                blast.Used = true;
                _expired.Add(entry.Key);
                if (force <= 0f) continue;
                var direction = distance > 0.001f ? -currentOffset / distance : Vector3.up;
                FiredMissileExplosionDamagePatch.ApplyBlastForce(part, target.Missile, force, direction, packet.Sender);
            }
            foreach (var key in _expired) _pending.Remove(key);
        }

        private void CleanBlasts(float now)
        {
            _expired.Clear();
            foreach (var entry in _blasts)
                if (now - entry.Value.ArrivedAt > MissileRelayRules.EventLife) _expired.Add(entry.Key);
            foreach (var key in _expired) _blasts.Remove(key);
        }

        private void CleanWeapons(float now)
        {
            _staleWeapons.Clear();
            foreach (var entry in _weapons)
                if (now - entry.Value.Path.LastTime > MissileRelayRules.EventLife + 0.25f) _staleWeapons.Add(entry.Key);
            foreach (var key in _staleWeapons) _weapons.Remove(key);
        }

        private static bool IsLocalLiveTarget(MissileScript missile, RelayWeaponId key) =>
            TryIdentify(missile, out var actual) && actual.Equals(key) && missile.Fired && !missile.PartScript.Aircraft.RemoteAircraft;

        private static bool TryIdentify(MissileScript missile, out RelayWeaponId id, bool allowDetonated = false)
        {
            id = default;
            if (missile == null || (!allowDetonated && missile.Detonated) || !missile.Launched) return false;
            var part = missile.PartScript;
            var body = part?.Body;
            var network = part?.Aircraft?.NetworkAircraft as NetworkAircraftScript;
            if (part == null || body == null || body.RigidBody == null || network == null ||
                !part.gameObject.activeInHierarchy || part.Part == null) return false;
            id = new RelayWeaponId(network.PlayerId, network.NetworkSpawnId, part.Part.Id, body.Id);
            return true;
        }

        private static RelayPoint Point(Vector3 p) => new RelayPoint(p.x, p.y, p.z);
    }
}
