using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using System;
using Vintagestory.API.Config;

namespace FoundriesFrontiers
{
    /// <summary>
    /// The watch (BUILD_ORDER E12). A guard looks round every few seconds, awake or asleep,
    /// for anything the game calls hostile inside the village's claim, and takes the
    /// nearest as their threat. The fight itself is ffreact's, which outranks sleep, so a
    /// guard in bed gets up for a drifter in the street.
    ///
    /// "Hostile" is the game's word, not ours: the spawn group in the entity's own
    /// spawn conditions, the same test E11 refuses spawns by.
    /// </summary>
    public partial class FFVillager
    {
        private float watchAccum;

        // Not the archer: there is no ranged work yet, and an archer swinging a bow is not one.
        public static bool IsGuard(EnumTrade t) => t == EnumTrade.Spearman || t == EnumTrade.Swordsman;

        /// <summary>
        /// First code parts of every entity type any variant of which the game spawns in
        /// the "hostile" group, built once from the loaded types. By kind rather than by
        /// variant: a wolf pack's females carry no spawn conditions of their own, and only
        /// one locust variant names the group, but all of them bite.
        /// </summary>
        // Static for the process: built from the first world's entity types. A second world
        // with another mod set in the same singleplayer session keeps the first list. Pups of
        // a hostile kind count too; they come with the pack.
        private static System.Collections.Generic.HashSet<string> hostileKinds;

        private static System.Collections.Generic.HashSet<string> HostileKinds(IWorldAccessor world)
        {
            if (hostileKinds != null) return hostileKinds;
            var set = new System.Collections.Generic.HashSet<string>();
            foreach (EntityProperties p in world.EntityTypes)
                if (p?.Server?.SpawnConditions?.Runtime?.Group == "hostile" && p.Code != null)
                    set.Add(p.Code.Domain + ":" + p.Code.FirstCodePart());
            return hostileKinds = set;
        }

        public static bool IsHostile(Entity e)
            => e != null && e.Alive && e is not FFVillager && e is not EntityPlayer && e.Code != null
               && HostileKinds(e.World).Contains(e.Code.Domain + ":" + e.Code.FirstCodePart());

        /// <summary>Hostiles this guard keeps seeing and never reaching, and until when they are let be.</summary>
        private readonly System.Collections.Generic.Dictionary<long, (int Times, double Until, float Health)> watchedFor = new System.Collections.Generic.Dictionary<long, (int, double, float)>();

        private static float HealthOf(Entity e)
            => e.WatchedAttributes.GetTreeAttribute("health")?.GetFloat("currenthealth", -1f) ?? -1f;

        private void TickWatch(float dt)
        {
            if (!IsGuard(Trade) || VillageId == 0 || IsChild) return;
            var cfg = FFConfig.Current.Guards;
            if (!cfg.Enabled) return;
            watchAccum += dt;
            if (watchAccum < cfg.WatchIntervalSec) return;
            watchAccum = 0;
            if (IsThreatened || TooHurtToFight || IsLeaving) return;
            double nowSec = World.ElapsedMilliseconds / 1000.0;

            Village v = Registry?.Get(VillageId);
            if (v == null) return;
            float r = cfg.WatchRangeBlocks;
            Entity best = null;
            double bestD = double.MaxValue;
            foreach (Entity e in World.GetEntitiesAround(Pos.XYZ, r, r / 2, IsHostile))
            {
                if (!v.Contains(e.Pos.AsBlockPos)) continue;
                // Level with the guard, near enough: a drifter in a cave under the street is
                // not one they can reach, and chasing it pinned every guard all night.
                if (Math.Abs(e.Pos.Y - Pos.Y) > 4) continue;
                if (watchedFor.TryGetValue(e.EntityId, out var w) && nowSec < w.Until) continue;
                double d = e.Pos.SquareDistanceTo(Pos.XYZ);
                if (d < bestD) { bestD = d; best = e; }
            }
            if (best == null) return;
            // Taken up three times and still alive: let it be for five minutes, so one they
            // cannot get at does not keep them chasing.
            // A strike is a pick-up with nothing to show for the last one: the hostile was
            // not hurt since. A fight going well never counts against it.
            float hp = HealthOf(best);
            int times = 1;
            if (watchedFor.TryGetValue(best.EntityId, out var seen) && seen.Until <= nowSec)
                times = hp >= 0 && seen.Health >= 0 && hp < seen.Health ? 1 : seen.Times + 1;
            watchedFor[best.EntityId] = times >= 3 ? (0, nowSec + 300, hp) : (times, 0, hp);
            if (watchedFor.Count > 64) watchedFor.Clear();
            NoteThreat(best);
            FFLog.VillageVerbose(v, FFLog.Cat.Work, "{0} saw a {1} in the village and went for it.", LogName, best.Code?.Path ?? "hostile");
        }
    }
}
