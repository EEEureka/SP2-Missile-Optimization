using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Assets.Scripts.Craft;
using Assets.Scripts.Craft.Parts;
using Assets.Scripts.Craft.Parts.Modifiers.Weapons;
using Assets.Scripts.Flight;
using Assets.Scripts.Flight.Combat.Bullets;
using Assets.Scripts.Flight.Explosions;
using Assets.Scripts.Flight.WorldObjects.Combat.Targets;
using Assets.Scripts.Multiplayer;
using FishNet.Connection;
using HarmonyLib;
using UnityEngine;

namespace SP2MissileOptimization
{
    internal static class MissileRelayTests
    {
        private static int _checks;
        private static readonly MethodInfo UpdateHost = typeof(MissileRelayHost).GetMethod("Update", BindingFlags.NonPublic | BindingFlags.Instance);
        private static readonly PropertyInfo ActiveHost = typeof(MissileRelayHost).GetProperty("Instance", BindingFlags.NonPublic | BindingFlags.Static);

        public static int Main(string[] args)
        {
            AppDomain.CurrentDomain.AssemblyResolve += (sender, eventArgs) =>
            {
                string path = Path.Combine(args[0], new AssemblyName(eventArgs.Name).Name + ".dll");
                return File.Exists(path) ? Assembly.LoadFrom(path) : null;
            };
            try { Run(); Console.WriteLine("PASS: " + _checks + " relay and detached-weapon assertions."); return 0; }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Run()
        {
            var harmony = new Harmony("local.sp2.relay.acceptance");
            harmony.PatchAll(Assembly.GetExecutingAssembly());
            try
            {
                CheckCodec();
                TestRelay();
                TestBullet();
            }
            finally { harmony.UnpatchSelf(); }
        }

        private static void CheckCodec()
        {
            var packet = new MissileRelayPacket { Kind = MissileRelayKind.Probe, Sender = 1, Recipient = 2, Ticket = Guid.NewGuid() };
            byte[] wire = packet.Encode();
            Check(MissileRelayPacket.TryDecode(new ArraySegment<byte>(wire), out var decoded) && decoded.Ticket == packet.Ticket, "round-trip packet");
            wire[4] = 1;
            Check(!MissileRelayPacket.TryDecode(new ArraySegment<byte>(wire), out _), "old world-offset protocol is ignored");
            Check(!MissileRelayPacket.TryDecode(new ArraySegment<byte>(wire, 0, wire.Length - 1), out _), "truncated packet is ignored");
            var access = new MissileRelayPeer();
            access.Learn(packet.Ticket, 0f);
            access.Confirm(Guid.NewGuid(), 0f);
            Check(access.SendTicket(1f) == Guid.Empty, "a reply for another connection does not negotiate support");
            access.Confirm(access.LocalTicket, 1f);
            Check(access.SendTicket(2f) == packet.Ticket && !access.Accept(Guid.NewGuid(), 2f), "only the matching exchange permits relay events");
            Check(access.SendTicket(13f) == Guid.Empty && !access.Accept(access.LocalTicket, 13f), "expired leases revert to native mode");
            access.Confirm(access.LocalTicket, 3f);
            access.Learn(Guid.NewGuid(), 4f);
            Check(access.SendTicket(4f) == Guid.Empty && access.ShouldProbe(4f), "peer reload invalidates support and prompts a fresh probe");
        }

        private static void TestRelay()
        {
            using (var lobby = new Lobby())
            {
                var a = lobby.Add(1, true, 1f);
                var b = lobby.Add(2, true, 3.5f);
                var vanilla = lobby.Add(3, false, 0f);
                lobby.RunUntil(2.0f);
                Check(lobby.ProbesTo(2) > 0 && lobby.ReadiesFrom(2) == 0, "first probes reach a late-loading peer before it can answer");
                lobby.Shot(a, b, "peer-not-ready");
                Check(lobby.Intercepts == 0 && lobby.NativePackets == 1, "unconfirmed peer uses the native explosion");
                lobby.RunUntil(5f);
                Check(lobby.ProbesTo(2) >= 2 && lobby.ReadiesFrom(2) > 0 && lobby.ReadiesFrom(1) > 0,
                    "automatic probes recover once both clients have loaded");
                var confirmed = lobby.Shot(a, b, "head-on, delayed");
                lobby.RunUntil(5.4f);
                Check(confirmed.Detonated && confirmed.PartScript.Body.RigidBody.Impulses == 1,
                    "unmodified relay, target-relative blast still applies after the target has moved");
                Check(lobby.Intercepts == 1, "one checked intercept message traversed the neutral relay");

                var gone = lobby.Shot(a, b, "target disappeared");
                gone.PartScript.gameObject.activeInHierarchy = false;
                lobby.RunUntil(5.8f);
                Check(!gone.Detonated && gone.PartScript.Body.RigidBody.Impulses == 0, "target despawn is a no-op");

                lobby.Shot(a, vanilla, "no plugin");
                Check(lobby.Intercepts == 2, "vanilla peer never receives a directed event");
                lobby.RunUntil(6.2f);

                var joined = lobby.Add(4, true, 7.0f);
                lobby.RunUntil(8f);
                Check(lobby.ProbesTo(4) >= 2 && lobby.ReadiesFrom(4) > 0, "late join is discovered and probed after loading");

                lobby.DirectDelay = 0.32f;
                lobby.NativeDelay = 0.12f;
                lobby.DuplicateIntercept = true;
                var reversed = lobby.Shot(a, joined, "native event before duplicated sidecar");
                lobby.RunUntil(8.5f);
                Check(reversed.Detonated && reversed.PartScript.Body.RigidBody.Impulses == 1,
                    "native-first ordering and duplicate packets settle exactly once");

                lobby.Force = 8f;
                var alreadyHit = lobby.Shot(a, b, "ordinary blast already applied", targetSpeed: 0f);
                lobby.RunUntil(9f);
                Check(!alreadyHit.Detonated && alreadyHit.Hits == 1 && alreadyHit.PartScript.Body.RigidBody.Impulses == 1,
                    "native nonlethal damage is not duplicated by compensation");

                lobby.Force = 60f;
                var recycled = lobby.Shot(a, b, "part released under a different rigid body before receipt");
                recycled.PartScript.Body.Id += 1000;
                lobby.RunUntil(9.5f);
                Check(!recycled.Detonated && recycled.Hits == 0, "part and player identifiers cannot hit a different release instance");

                var rotated = lobby.Shot(a, b, "target translates and turns before paired receipt",
                    targetOffset: 47f, proxyOffset: 10f, rotateOnReception: true);
                lobby.RunUntil(10f);
                var impulse = rotated.PartScript.Body.RigidBody.LastImpulse;
                Console.WriteLine($"POSE: reversed={rotated.PartScript.transform.Reversed}, detonated={rotated.Detonated}, impulses={rotated.PartScript.Body.RigidBody.Impulses}, x={impulse.x:F3}");
                Check(rotated.Detonated && rotated.PartScript.Body.RigidBody.Impulses == 1 && Math.Abs(impulse.x + 37.5f) < 0.01f,
                    "the offset rotates with the current target and its 10 m radius determines force, even when the old separation exceeded range");

                var unrelated = lobby.Shot(a, b, "claimed target never passed near the corroborating native blast", targetOffset: 200f);
                lobby.RunUntil(10.5f);
                Check(!unrelated.Detonated && unrelated.Hits == 0, "relative placement cannot select an unrelated target");

                var tooFar = lobby.Shot(a, b, "target passed near but the transmitted local offset lies outside the blast", proxyOffset: 25f);
                lobby.RunUntil(11f);
                Check(!tooFar.Detonated && tooFar.Hits == 0, "target alignment does not enlarge the native blast radius");

                lobby.MergeNative = true;
                var merged = lobby.Shot(a, b, "native event batched under a different fingerprint");
                lobby.RunUntil(12.6f);
                Check(!merged.Detonated && merged.Hits == 0, "an unmatched batched native event does not authorize compensation");
                Console.WriteLine("PASS: real loopback delivers both directions through a relay with no plugin handlers.");
            }
        }

        private static void TestBullet()
        {
            var pool = new BulletPool { BulletData = new BulletData { RemoteBullet = true, Damage = 15,
                Owner = new AircraftScript { RemoteAircraft = true } } };
            var handle = GCHandle.Alloc(pool);
            try
            {
                var bullet = new Bullet { RemoteId = 9, BulletPool = GCHandle.ToIntPtr(handle) };
                var manager = new BulletPoolManager();
                var missile = new MissileScript();
                var bomb = new BombScript();
                var collider = new Collider { Part = missile.PartScript };
                manager.OnBulletHit(in bullet, collider, new Vector3(), Vector3.up);
                Check(missile.Detonated && missile.Hits == 1 && missile.PartScript.Aircraft.TotalHits == 0, "detached local missile and no parent-aircraft damage");
                manager.OnBulletHit(in bullet, collider, new Vector3(), Vector3.up);
                Check(missile.Hits == 1, "detonated missile cannot settle another hit");
                collider.Part = bomb.PartScript;
                pool.BulletData.Damage = 8f;
                manager.OnBulletHit(in bullet, collider, new Vector3(), Vector3.up);
                Check(!bomb.Detonated && bomb.Hits == 1 && bomb.PartScript.PartDamage == 8f,
                    "damage below the detonation threshold accumulates on the detached bomb");
                manager.OnBulletHit(in bullet, collider, new Vector3(), Vector3.up);
                Check(!bomb.Detonated && bomb.PartScript.PartDamageLevel == PartDamageLevel.Light &&
                    bomb.PartScript.PartDamage == 16f, "successive nonlethal hits advance the stock part damage level");
                pool.BulletData.Damage = 15f;
                manager.OnBulletHit(in bullet, collider, new Vector3(), Vector3.up);
                Check(bomb.Detonated && bomb.PartScript.Aircraft.TotalHits == 0 && bomb.PartScript.PartDamage == 31f,
                    "detached bomb detonates through its own modifier without harming its parent aircraft");

                var blocked = new MissileScript();
                collider.Part = blocked.PartScript;
                blocked.PartScript.ConnectedToMainCockpit = true;
                manager.OnBulletHit(in bullet, collider, new Vector3(), Vector3.up);
                Check(blocked.Hits == 0, "still attached");
                blocked.PartScript.ConnectedToMainCockpit = false;
                blocked.PartScript.Aircraft.RemoteAircraft = true;
                manager.OnBulletHit(in bullet, collider, new Vector3(), Vector3.up);
                Check(blocked.Hits == 0, "remote target authority");
                blocked.PartScript.Aircraft.RemoteAircraft = false;
                FlightSceneScript.IsPeacefulMode = true;
                manager.OnBulletHit(in bullet, collider, new Vector3(), Vector3.up);
                FlightSceneScript.IsPeacefulMode = false;
                Check(blocked.Hits == 0, "peaceful mode");
                manager.ValidContact = false;
                manager.OnBulletHit(in bullet, collider, new Vector3(), Vector3.up);
                Check(blocked.Hits == 0, "a rejected native contact cannot apply damage");
                manager.ValidContact = true;
                pool.BulletData.RemoteBullet = false;
                manager.OnBulletHit(in bullet, collider, new Vector3(), Vector3.up);
                Check(blocked.Hits == 0, "local bullets stay on the stock path");
            }
            finally { handle.Free(); }
        }

        private sealed class Endpoint : IDisposable
        {
            internal readonly int Id;
            internal readonly float ReadyAt;
            internal readonly MissileRelayHost Plugin;
            internal readonly FlightSceneScript Scene = new FlightSceneScript();
            internal readonly FlightSceneNetworkScript Network = new FlightSceneNetworkScript();
            internal readonly List<MissileScript> Weapons = new List<MissileScript>();
            internal readonly List<Action<float>> Motion = new List<Action<float>>();
            internal readonly UdpClient Socket = SocketOnLoopback();
            internal Endpoint(int id, bool modded, float readyAt)
            {
                Id = id; ReadyAt = readyAt; Scene.FlightSceneNetwork = Network;
                Plugin = modded ? new MissileRelayHost() : null;
            }
            internal void Enter(float time)
            {
                Time.unscaledTime = time;
                FlightSceneScript.Instance = Scene;
                ActiveHost.SetValue(null, Plugin);
                Network.PhysicsTime = time;
                Network.IsClientInitialized = time >= ReadyAt;
            }
            internal void Tick(float time)
            {
                Enter(time);
                foreach (var move in Motion) move(time);
                if (Plugin != null)
                {
                    UpdateHost.Invoke(Plugin, null);
                    if (Network.IsClientInitialized)
                        foreach (var weapon in Weapons) Plugin.Observe(weapon);
                }
            }
            public void Dispose() => Socket.Dispose();
        }

        private sealed class Lobby : IDisposable
        {
            private sealed class Delivery { internal float Time; internal Action Send; }
            private readonly UdpClient _host = SocketOnLoopback();
            private readonly List<Endpoint> _peers = new List<Endpoint>();
            private readonly List<Delivery> _queue = new List<Delivery>();
            private readonly Dictionary<int, int> _probes = new Dictionary<int, int>();
            private readonly Dictionary<int, int> _readies = new Dictionary<int, int>();
            private float _now;
            private int _partId = 10;
            internal int Intercepts, NativePackets;
            internal float DirectDelay = 0.18f, NativeDelay = 0.23f, Force = 60f;
            internal bool DuplicateIntercept, MergeNative;
            internal int ProbesTo(int id) => Count(_probes, id);
            internal int ReadiesFrom(int id) => Count(_readies, id);

            internal Endpoint Add(int id, bool modded, float readyAt)
            {
                var peer = new Endpoint(id, modded, readyAt);
                foreach (var other in _peers) { AddView(other, peer); AddView(peer, other); }
                AddView(peer, peer);
                _peers.Add(peer);
                peer.Network.Relay = (owner, bytes) =>
                {
                    var target = _peers.Single(p => p.Id == owner.ClientId);
                    // The harness inspects packets for counters, the relay socket does not.
                    Check(MissileRelayPacket.TryDecode(new ArraySegment<byte>(bytes), out var packet), "valid outbound packet");
                    if (packet.Kind == MissileRelayKind.Probe) _probes[target.Id] = ProbesTo(target.Id) + 1;
                    if (packet.Kind == MissileRelayKind.Ready) _readies[peer.Id] = ReadiesFrom(peer.Id) + 1;
                    if (packet.Kind == MissileRelayKind.Intercept) Intercepts++;
                    Later(packet.Kind == MissileRelayKind.Intercept ? DirectDelay : 0.075f, () => Deliver(peer, target, bytes));
                    if (DuplicateIntercept && packet.Kind == MissileRelayKind.Intercept)
                        Later(DirectDelay + 0.035f, () => Deliver(peer, target, bytes));
                };
                peer.Network.SendNative = info =>
                {
                    NativePackets++;
                    foreach (var recipient in _peers)
                    {
                        var relayed = new CreateExplosionInfo { AttackerPlayerId = info.AttackerPlayerId,
                            GlobalPosition = info.GlobalPosition, ExplosionScale = MergeNative ? info.ExplosionScale * 1.2f : info.ExplosionScale };
                        Later(NativeDelay, () =>
                        {
                            recipient.Enter(_now);
                            if (recipient.Network.IsClientInitialized) recipient.Network.CreateExplosionLocal(relayed);
                        });
                    }
                };
                peer.Network.ApplyNative = info => new ExplosiveForceScript { BlastForce = Force,
                    Origin = info.GlobalPosition, Parts = peer.Weapons.Where(x => !x.PartScript.Aircraft.RemoteAircraft)
                        .Select(x => x.PartScript).ToList() }.Detonate(null, null, null, info.AttackerPlayerId);
                return peer;
            }

            internal MissileScript Shot(Endpoint a, Endpoint b, string name, float targetSpeed = 600f,
                float targetOffset = 3f, float proxyOffset = 3f, bool rotateOnReception = false)
            {
                float fireAt = _now + 0.1f, center = 300f * ++_partId;
                var bRound = Round(b, b.Id, part: _partId, center, fireAt, targetSpeed, targetOffset);
                var aView = Round(a, b.Id, part: _partId, center, fireAt, targetSpeed, proxyOffset);
                var aRound = Round(a, a.Id, part: ++_partId, center, fireAt, -800f, 0f);
                var bView = Round(b, a.Id, part: _partId, center, fireAt, -800f, 0f);
                if (rotateOnReception) b.Motion.Add(t => bRound.PartScript.transform.Reversed = t >= fireAt + 0.03f);
                RunUntil(fireAt);
                a.Enter(_now);
                aRound.OnExplode(new EnemyWeaponMissileTarget { Missile = aView }, new CreateExplosionInfo
                    { AttackerPlayerId = a.Id, GlobalPosition = new Vector3(center, 0f, 0f) });
                aRound.Detonated = true;
                bView.PartScript.gameObject.activeInHierarchy = false;
                Console.WriteLine("SIM " + name + " at " + _now.ToString("F2") + "s");
                return bRound;
            }

            private static MissileScript Round(Endpoint endpoint, int owner, int part, float center, float time, float speed, float offset)
            {
                var missile = new MissileScript();
                missile.PartScript.Part.Id = part;
                missile.PartScript.Body.Id = part + 300;
                missile.PartScript.Aircraft.RemoteAircraft = owner != endpoint.Id;
                missile.PartScript.Aircraft.NetworkAircraft = new NetworkAircraftScript { PlayerId = owner, NetworkSpawnId = (ushort)owner };
                endpoint.Weapons.Add(missile);
                endpoint.Motion.Add(t =>
                {
                    if (!missile.Detonated) missile.PartScript.Body.RigidBody.position = missile.PartScript.transform.position =
                        new Vector3(center + offset + speed * (t - time), 0f, 0f);
                });
                return missile;
            }

            private static void AddView(Endpoint viewer, Endpoint player)
            {
                var value = new FlightScenePlayer { IsLocal = viewer == player, IsPrimaryLocal = viewer == player,
                    NetworkPlayer = new NetworkPlayerScript { PlayerId = player.Id, Owner = new NetworkConnection { ClientId = player.Id } } };
                viewer.Scene.AllPlayers.Add(value);
                if (value.IsLocal) viewer.Scene.LocalPlayers.Add(value);
            }

            internal void RunUntil(float end)
            {
                while (_now + 0.0001f < end)
                {
                    _now = Math.Min(end, _now + 0.025f);
                    foreach (var peer in _peers) peer.Tick(_now);
                    var due = _queue.Where(item => item.Time <= _now + 0.0001f).ToArray();
                    foreach (var item in due) { _queue.Remove(item); item.Send(); }
                }
            }

            private void Later(float seconds, Action send) => _queue.Add(new Delivery { Time = _now + seconds, Send = send });

            private void Deliver(Endpoint from, Endpoint to, byte[] bytes)
            {
                IPEndPoint sender = null;
                from.Socket.Send(bytes, bytes.Length, (IPEndPoint)_host.Client.LocalEndPoint);
                byte[] opaque = _host.Receive(ref sender);
                _host.Send(opaque, opaque.Length, (IPEndPoint)to.Socket.Client.LocalEndPoint);
                byte[] received = to.Socket.Receive(ref sender);
                to.Enter(_now);
                if (to.Network.IsClientInitialized) to.Network.Receive(received);
            }

            private static int Count(Dictionary<int, int> values, int id) => values.TryGetValue(id, out int count) ? count : 0;
            public void Dispose() { foreach (var peer in _peers) peer.Dispose(); _host.Dispose(); }
        }

        private static UdpClient SocketOnLoopback()
        {
            var socket = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            socket.Client.ReceiveTimeout = 1000;
            return socket;
        }

        private static void Check(bool condition, string scenario)
        {
            if (!condition) throw new InvalidOperationException("FAIL: " + scenario);
            _checks++;
        }
    }
}
