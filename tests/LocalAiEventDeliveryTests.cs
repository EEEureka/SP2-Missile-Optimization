using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Assets.Scripts.Craft;
using Assets.Scripts.Craft.Parts;
using Assets.Scripts.Craft.Parts.Modifiers.Weapons;
using Assets.Scripts.Flight;
using Assets.Scripts.Flight.Combat;
using Assets.Scripts.Flight.WorldObjects.Combat.Targets;
using Assets.Scripts.Multiplayer;
using HarmonyLib;
using UnityEngine;

// The stock batcher references Unity's logger even in the offline fixture.
namespace UnityEngine
{
    internal static class Debug { internal static void Log(string message) { } }
}

namespace SP2MissileOptimization.Engagement
{
    [HarmonyPatch]
    internal static class LocalAiEventDeliveryTests
    {
        private static bool inline;
        private static int checks;

        // Match the existing solo scene dispatch prefix for compatibility checks.
        [HarmonyPrefix, HarmonyPriority(Priority.Last)]
        [HarmonyPatch(typeof(FlightSceneNetworkScript), nameof(FlightSceneNetworkScript.CreateExplosion))]
        private static bool Dispatch(FlightSceneNetworkScript __instance, CreateExplosionInfo creationExplosionInfo)
        {
            if (!inline) return true;
            __instance.CreateExplosionLocal(creationExplosionInfo);
            return false;
        }

        private static void Check(bool ok, string message)
        {
            if (!ok) throw new Exception(message);
            checks++;
        }

        public static void Main(string[] args)
        {
            AppDomain.CurrentDomain.AssemblyResolve += (sender, e) =>
            {
                string path = Path.Combine(args[0], new AssemblyName(e.Name).Name + ".dll");
                return File.Exists(path) ? Assembly.LoadFrom(path) : null;
            };
            Run();
            Console.WriteLine("PASS: " + checks + " local AI event delivery checks.");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Run()
        {
            var harmony = new Harmony("sp2.test.local-ai-event-delivery");
            harmony.PatchAll(Assembly.GetExecutingAssembly());
            try
            {
                LocalAiEventDelivery.Enabled = true;
                ExerciseDelivery();
            }
            finally { harmony.UnpatchSelf(); }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ExerciseDelivery()
        {
            inline = false;
            var queue = new ExplosionBatcher();
            var localCalls = new List<CreateExplosionInfo>();
            var net = new FlightSceneNetworkScript { SendNative = queue.AddExplosion, ApplyNative = localCalls.Add };
            var local = new MissileScript();
            FlightSceneScript.Instance = new FlightSceneScript {
                FlightSceneNetwork = net, LocalPlayer = new FlightScenePlayer { Aircraft = local.PartScript.Aircraft }
            };
            var contact = new EnemyWeaponMissileTarget { Missile = new MissileScript() };
            var owner = contact.Missile.PartScript.Aircraft;
            owner.AIScript = new object();
            local.CurrentTarget = new TrackedTarget { Target = contact };
            var sent = new List<CreateExplosionInfo>();
            var peerCalls = new List<CreateExplosionInfo>();
            var peer = new FlightSceneNetworkScript { ApplyNative = peerCalls.Add };
            void Flush(int count = 25)
            {
                sent.Clear();
                queue.GetNextExplosions(count, sent);
                // OnPostTick sends the batch to other peers, then applies the original instances locally.
                foreach (var info in sent)
                {
                    peer.CreateExplosionLocal(new CreateExplosionInfo { ExplosionScale = info.ExplosionScale });
                    net.CreateExplosionLocal(info);
                }
            }

            var first = new CreateExplosionInfo();
            local.OnExplode(contact, first);
            Check(localCalls.Single() == first && peerCalls.Count == 0, "local before batch dispatch");
            Flush();
            Check(sent.Single() == first && peerCalls.Count == 1 && localCalls.Count == 1, "queue preserved, single local callback");
            net.CreateExplosionLocal(first);
            Check(localCalls.Count == 1, "duplicate reference ignored");

            localCalls.Clear();
            peerCalls.Clear();
            local.OnExplode(contact, new CreateExplosionInfo());
            local.OnExplode(contact, new CreateExplosionInfo());
            Flush();
            Check(localCalls.Count == 2 && sent.Count == 1 && peerCalls.Single().ExplosionScale == 2f, "native network merge for immediate events");

            foreach (bool ordinaryFirst in new[] { true, false })
            {
                localCalls.Clear();
                peerCalls.Clear();
                var immediate = new CreateExplosionInfo();
                var ordinary = new CreateExplosionInfo();
                if (ordinaryFirst) net.CreateExplosion(ordinary);
                local.OnExplode(contact, immediate);
                if (!ordinaryFirst) net.CreateExplosion(ordinary);
                Check(localCalls.Single() == immediate, "ordinary stays deferred in mixed batch");
                Flush();
                Check(sent.Count == 2 && peerCalls.Count == 2 && localCalls.Count == 2 && localCalls[1] == ordinary,
                    "no mixed merge, both insertion orders");
            }

            localCalls.Clear();
            net.CreateExplosion(new CreateExplosionInfo());
            net.CreateExplosion(new CreateExplosionInfo());
            Flush();
            Check(sent.Count == 1 && localCalls.Single().ExplosionScale == 2f, "normal merge preserved");
            localCalls.Clear();
            owner.RemoteAircraft = true;
            local.OnExplode(contact, new CreateExplosionInfo());
            owner.RemoteAircraft = false;
            owner.AIScript = null;
            local.OnExplode(contact, new CreateExplosionInfo());
            owner.AIScript = new object();
            local.PartScript.Aircraft.RemoteAircraft = true;
            local.OnExplode(contact, new CreateExplosionInfo());
            local.PartScript.Aircraft.RemoteAircraft = false;
            local.OnExplode(null, new CreateExplosionInfo());
            Check(localCalls.Count == 0, "remote, human, remote origin and tracked-only events remain deferred");
            Flush();
            Check(sent.Count == 1 && localCalls.Single().ExplosionScale == 4f, "ordinary deliveries unaffected");

            localCalls.Clear();
            inline = true;
            local.OnExplode(contact, new CreateExplosionInfo());
            inline = false;
            Flush();
            Check(localCalls.Count == 1 && sent.Count == 0, "legacy solo bypass still executes once");

            localCalls.Clear();
            var outer = new CreateExplosionInfo();
            var nested = new CreateExplosionInfo();
            net.ApplyNative = info => {
                localCalls.Add(info);
                if (info == outer) net.CreateExplosion(nested);
            };
            local.OnExplode(contact, outer);
            Check(localCalls.Single() == outer, "nested event does not inherit delivery mode");
            Flush();
            Check(localCalls.Count == 2 && localCalls[1] == nested && sent.Count == 2, "nested replay isolated");

            localCalls.Clear();
            peerCalls.Clear();
            for (int i = 0; i < 32; ++i) local.OnExplode(contact, new CreateExplosionInfo { AttackerPlayerId = i });
            Check(localCalls.Count == 32, "independent of queue capacity");
            Flush();
            Check(sent.Count == 25 && peerCalls.Count == 25 && localCalls.Count == 32, "first batch");
            Flush();
            Check(sent.Count == 7 && peerCalls.Count == 32 && localCalls.Count == 32, "second batch");
        }
    }
}
