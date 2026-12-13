using System;
using System.IO;

namespace SP2MissileOptimization
{
    // The v2 header and missile payload stay unchanged. Earlier readers reject kind 4.
    internal enum MissileRelayKind : byte { Probe = 1, Ready = 2, Intercept = 3, BombIntercept = 4 }

    internal struct RelayPoint : IEquatable<RelayPoint>
    {
        internal readonly float X, Y, Z;
        internal RelayPoint(float x, float y, float z) { X = x; Y = y; Z = z; }
        internal bool IsFinite => MissileRelayRules.Finite(X) && MissileRelayRules.Finite(Y) && MissileRelayRules.Finite(Z);
        internal float LengthSquared => X * X + Y * Y + Z * Z;
        public bool Equals(RelayPoint point) => X == point.X && Y == point.Y && Z == point.Z;
        public override int GetHashCode() => unchecked((X.GetHashCode() * 397 ^ Y.GetHashCode()) * 397 ^ Z.GetHashCode());
        public static RelayPoint operator -(RelayPoint a, RelayPoint b) => new RelayPoint(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
        public static RelayPoint operator *(RelayPoint p, float t) => new RelayPoint(p.X * t, p.Y * t, p.Z * t);
    }

    internal struct RelayWeaponId : IEquatable<RelayWeaponId>
    {
        internal readonly int Player, Aircraft, Part, Body;
        internal RelayWeaponId(int player, int aircraft, int part, int body)
        { Player = player; Aircraft = aircraft; Part = part; Body = body; }
        public bool Equals(RelayWeaponId id) => Player == id.Player && Aircraft == id.Aircraft && Part == id.Part && Body == id.Body;
        public override int GetHashCode() => unchecked(((Player * 397 ^ Aircraft) * 397 ^ Part) * 397 ^ Body);
    }

    internal struct RelayBlastKey : IEquatable<RelayBlastKey>
    {
        internal readonly int Player;
        internal readonly RelayPoint Center;
        internal readonly float Scale;
        internal RelayBlastKey(int player, RelayPoint center, float scale) { Player = player; Center = center; Scale = scale; }
        public bool Equals(RelayBlastKey key) => Player == key.Player && Center.Equals(key.Center) && Scale == key.Scale;
        public override int GetHashCode() => unchecked((Player * 397 ^ Center.GetHashCode()) * 397 ^ Scale.GetHashCode());
    }

    internal struct MissileRelayPacket
    {
        private const uint Magic = 0x524F4D53; // SMOR
        private const byte Version = 2;
        private const int HeaderSize = 30, InterceptSize = HeaderSize + 64;
        internal MissileRelayKind Kind;
        internal bool IsIntercept => Kind == MissileRelayKind.Intercept || Kind == MissileRelayKind.BombIntercept;
        internal int Sender, Recipient;
        internal Guid Ticket;
        internal RelayWeaponId Interceptor, Target;
        internal RelayPoint Center, LocalOffset;
        internal float Time, Scale;

        internal byte[] Encode()
        {
            using (var stream = new MemoryStream(InterceptSize))
            using (var writer = new BinaryWriter(stream))
            {
                writer.Write(Magic); writer.Write(Version); writer.Write((byte)Kind);
                writer.Write(Sender); writer.Write(Recipient); writer.Write(Ticket.ToByteArray());
                if (IsIntercept)
                {
                    Write(writer, Interceptor); Write(writer, Target);
                    Write(writer, Center); Write(writer, LocalOffset);
                    writer.Write(Time); writer.Write(Scale);
                }
                return stream.ToArray();
            }
        }

        internal static bool TryDecode(ArraySegment<byte> bytes, out MissileRelayPacket packet)
        {
            packet = default;
            if (bytes.Array == null || (bytes.Count != HeaderSize && bytes.Count != InterceptSize)) return false;
            using (var stream = new MemoryStream(bytes.Array, bytes.Offset, bytes.Count, false))
            using (var reader = new BinaryReader(stream))
            {
                if (reader.ReadUInt32() != Magic || reader.ReadByte() != Version) return false;
                packet.Kind = (MissileRelayKind)reader.ReadByte();
                packet.Sender = reader.ReadInt32(); packet.Recipient = reader.ReadInt32();
                packet.Ticket = new Guid(reader.ReadBytes(16));
                if (packet.Sender < 0 || packet.Recipient < 0 || packet.Sender == packet.Recipient ||
                    packet.Ticket == Guid.Empty) return false;
                if (packet.Kind == MissileRelayKind.Probe || packet.Kind == MissileRelayKind.Ready)
                    return bytes.Count == HeaderSize;
                if (!packet.IsIntercept || bytes.Count != InterceptSize) return false;
                packet.Interceptor = ReadWeapon(reader); packet.Target = ReadWeapon(reader);
                packet.Center = ReadPoint(reader); packet.LocalOffset = ReadPoint(reader);
                packet.Time = reader.ReadSingle(); packet.Scale = reader.ReadSingle();
                return packet.Interceptor.Player == packet.Sender && packet.Target.Player == packet.Recipient &&
                    packet.Center.IsFinite && packet.LocalOffset.IsFinite && MissileRelayRules.Finite(packet.Time) &&
                    MissileRelayRules.Finite(packet.Scale) && packet.Scale > 0f;
            }
        }

        private static void Write(BinaryWriter w, RelayWeaponId id)
        { w.Write(id.Player); w.Write(id.Aircraft); w.Write(id.Part); w.Write(id.Body); }
        private static void Write(BinaryWriter w, RelayPoint p) { w.Write(p.X); w.Write(p.Y); w.Write(p.Z); }
        private static RelayWeaponId ReadWeapon(BinaryReader r) =>
            new RelayWeaponId(r.ReadInt32(), r.ReadInt32(), r.ReadInt32(), r.ReadInt32());
        private static RelayPoint ReadPoint(BinaryReader r) => new RelayPoint(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
    }

    internal sealed class MissileRelayPeer
    {
        private const float Lease = 12f;
        private float _nextProbe, _confirmedUntil, _remoteTicketUntil;
        private Guid _remoteTicket;
        internal Guid LocalTicket { get; } = Guid.NewGuid();

        internal bool ShouldProbe(float now)
        {
            if (now < _nextProbe) return false;
            _nextProbe = now + (now < _confirmedUntil ? 4f : 1f);
            return true;
        }

        internal void Learn(Guid ticket, float now)
        {
            if (_remoteTicket != Guid.Empty && _remoteTicket != ticket)
            {
                _confirmedUntil = 0f;
                _nextProbe = now;
            }
            _remoteTicket = ticket;
            _remoteTicketUntil = now + Lease;
        }

        internal void Confirm(Guid echo, float now)
        {
            if (echo == LocalTicket) _confirmedUntil = now + Lease;
        }

        internal Guid SendTicket(float now) =>
            now < _confirmedUntil && now < _remoteTicketUntil ? _remoteTicket : Guid.Empty;

        internal bool Accept(Guid ticket, float now) => ticket == LocalTicket && now < _confirmedUntil;
    }

    internal static class MissileRelayRules
    {
        internal const float EventLife = 1.25f;
        internal static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
        internal static bool IsCurrent(float now, float eventTime) =>
            Finite(now) && Finite(eventTime) && now - eventTime <= EventLife && eventTime - now <= 0.2f;

        internal static float BlastForce(float force, float radius, float core, float distance)
        {
            if (!Finite(force) || !Finite(radius) || !Finite(core) || !Finite(distance) ||
                force <= 0f || radius <= 0f || distance < 0f || distance >= radius)
                return 0f;
            return core >= radius || distance <= core ? force : force * (radius - distance) / (radius - core);
        }
    }

    internal sealed class MissilePositionHistory
    {
        private const int Capacity = 112;
        private readonly float[] _times = new float[Capacity];
        private readonly RelayPoint[] _points = new RelayPoint[Capacity];
        private int _next, _count;
        internal float LastTime { get; private set; } = float.NegativeInfinity;

        internal void Add(float time, RelayPoint position)
        {
            if (!position.IsFinite || !MissileRelayRules.Finite(time) || time - LastTime < 0.015f) return;
            _times[_next] = time; _points[_next] = position;
            _next = (_next + 1) % Capacity;
            _count = Math.Min(Capacity, _count + 1);
            LastTime = time;
        }

        internal bool PassedNear(float time, RelayPoint center, float radius)
        {
            for (int i = 1; i < _count; i++)
            {
                int after = (_next - i + Capacity) % Capacity;
                int before = (after + Capacity - 1) % Capacity;
                float end = _times[after], start = _times[before];
                if (end < time - 0.16f || start > time + 0.16f || end - start > 0.15f) continue;
                RelayPoint origin = _points[before], step = _points[after] - origin, delta = center - origin;
                float length = step.LengthSquared;
                float position = length <= 0f ? 0f : Math.Max(0f, Math.Min(1f,
                    (delta.X * step.X + delta.Y * step.Y + delta.Z * step.Z) / length));
                if ((delta - step * position).LengthSquared <= radius * radius) return true;
            }
            return false;
        }
    }
}
