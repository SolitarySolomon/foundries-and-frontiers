using System;
using System.Collections.Generic;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;

namespace FoundriesFrontiers
{
    /// <summary>
    /// The courier's round (E19, VillageRegistry.Courier): through the working day, walk to
    /// the nearest pile a worker left, pick up a load, carry it to the storehouse, deposit
    /// it, repeat. Delivers only what it picked up itself; anything else in hand is the work
    /// tasks' to deliver. With no piles it does not run, and the courier forages.
    /// </summary>
    public class AiTaskVillagerCourier : FFTaskBase
    {
        protected override float ThinkIntervalSec => 3f;

        private CourierPile target;
        private bool hauling;
        private double since, lastGoto;
        private readonly Dictionary<(int, int, int), double> skipUntil = new Dictionary<(int, int, int), double>();

        public AiTaskVillagerCourier(EntityAgent entity, JsonObject taskConfig, JsonObject aiConfig)
            : base(entity, taskConfig, aiConfig) { }

        private double Now => entity.World.ElapsedMilliseconds / 1000.0;
        private Village Home => CachedRegistry?.Get(Villager?.VillageId ?? 0);

        private bool Skipped(CourierPile p) => skipUntil.TryGetValue((p.X, p.Y, p.Z), out double t) && Now < t;

        protected override bool ShouldRun()
        {
            if (NotAWorker || Villager.Trade != EnumTrade.Courier || Villager.VillageId == 0) return false;
            if (CurrentPhase() != EnumDayPhase.Work) return false;
            Village v = Home;
            if (v == null || CachedRegistry == null) return false;

            // Only a load it picked up itself; a forage load is the forager task's.
            if (Villager.IsCarrying) return hauling;
            hauling = false;

            target = CachedRegistry.NearestPile(v, entity.Pos.XYZ, Skipped);
            return target != null;
        }

        protected override void OnStart()
        {
            since = lastGoto = Now;
            Go();
        }

        private void Go()
        {
            Village v = Home;
            BlockPos to = hauling ? CachedRegistry?.DeliveryPoint(v) : target?.Pos;
            if (to != null) Villager.OrderGoto(to, hauling ? MoveSpeeds.Laden : MoveSpeeds.Walk);
            lastGoto = Now;
        }

        private bool Near(BlockPos p, double r)
        {
            double dx = entity.Pos.X - (p.X + 0.5), dy = entity.Pos.Y - p.Y, dz = entity.Pos.Z - (p.Z + 0.5);
            return dx * dx + dy * dy + dz * dz <= r * r;
        }

        protected override bool OnTick(float dt)
        {
            if (NotAWorker) return false;
            Village v = Home;
            VillageRegistry reg = CachedRegistry;
            if (v == null || reg == null) return false;

            if (Villager.IsCarrying)
            {
                if (!hauling) return false;
                BlockPos drop = reg.DeliveryPoint(v);
                if (drop == null) return false;
                if (Near(drop, 3.0))
                {
                    Villager.CancelGoto();
                    if (!reg.DepositCarried(Villager, out _))
                    {
                        // Nothing piled is refused at the stores (ShouldPile checks), but if it
                        // is, it goes down at the door rather than stay in hand.
                        ItemStack unwanted = Villager.TakeCarried();
                        if (unwanted != null) entity.World.SpawnItemEntity(unwanted, drop.ToVec3d().Add(0.5, 1, 0.5));
                    }
                    hauling = false;
                    target = null;
                    since = Now;
                    return CurrentPhase() == EnumDayPhase.Work;
                }
                if (Now - since > FFConfig.Current.Work.GiveUpAfterSec)
                {
                    // Cannot get home with it: back on a pile, and away from this one for a while.
                    Villager.CancelGoto();
                    CourierPile back = reg.RepileCarried(v, Villager);
                    hauling = false;
                    if (back != null) skipUntil[(back.X, back.Y, back.Z)] = Now + 600;
                    return false;
                }
                if (Villager.GotoTarget == null && Now - lastGoto > 3) Go();
                return true;
            }

            hauling = false;
            if (CurrentPhase() != EnumDayPhase.Work) return false;
            if (!reg.PileStands(v, target))
            {
                target = reg.NearestPile(v, entity.Pos.XYZ, Skipped);
                if (target == null) return false;
                since = Now;
                Go();
            }

            if (Near(target.Pos, 2.5))
            {
                Villager.CancelGoto();
                if (reg.TakeFromPile(v, target, Villager) > 0)
                {
                    hauling = true;
                    since = Now;
                    Go();
                }
                else
                {
                    // Nothing came off it: do not walk straight back to it.
                    skipUntil[(target.X, target.Y, target.Z)] = Now + 600;
                    target = null;
                }
                return true;
            }

            if (Now - since > FFConfig.Current.Work.GiveUpAfterSec)
            {
                skipUntil[(target.X, target.Y, target.Z)] = Now + 600;
                target = null;
                Villager.CancelGoto();
                return false;
            }
            if (Villager.GotoTarget == null && Now - lastGoto > 3) Go();
            return true;
        }

        protected override void OnStop(bool cancelled) => target = null;

        public override string DebugLabel()
            => hauling ? "courier: carrying a load home"
             : target != null ? "courier: fetching the pile at " + target.X + "," + target.Z
             : "courier";
    }
}
