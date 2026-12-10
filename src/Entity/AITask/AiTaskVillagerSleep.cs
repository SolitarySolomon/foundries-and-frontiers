using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.API.Util;
using Vintagestory.GameContent;

namespace FoundriesFrontiers
{
    /// <summary>
    /// Goes to bed at dusk and gets up at dawn.
    ///
    /// The first task that makes a village look like it has a routine rather than a
    /// crowd, and the frame every job hangs off: a job only runs during working hours,
    /// and this is what owns the rest of the day.
    ///
    /// A villager with no bed still stops working and stands down. Sleeping rough is a
    /// visible symptom of a village that has not built enough houses, which is exactly
    /// the pressure the design wants housing to apply.
    /// </summary>
    public class AiTaskVillagerSleep : FFTaskBase
    {
        private BlockPos bedPos;
        private bool mounted;
        private bool shelteringByBed;
        private SystemTemporalStability stability;
        private double gaveUpChasingAt;
        private double retryAt;

        /// <summary>Stop trying to reach a bed after this long and settle where you are.</summary>
        private const double WalkTimeoutSeconds = 120;

        public AiTaskVillagerSleep(EntityAgent entity, JsonObject taskConfig, JsonObject aiConfig)
            : base(entity, taskConfig, aiConfig) { }

        protected override float ThinkIntervalSec => 2f;

        /// <summary>
        /// Runs unwatched. A village that only goes to bed when somebody is looking is
        /// a village that never sleeps, and the daily tick reads this state.
        /// </summary>
        protected override float ObservedRangeBlocks => -1;

        private EnumDayPhase Phase => CurrentPhase();

        /// <summary>
        /// Wait this long before trying for a bed again after failing to reach one.
        ///
        /// Ending the task is not enough on its own. This task outranks both the tether
        /// and every job, and the engine re-offers a slot the instant it frees, so a
        /// villager whose bed was unreachable simply retook the slot on the next tick and
        /// started the whole chase again. Standing down is what actually lets the tether
        /// walk them somewhere they can sleep from.
        /// </summary>
        private const double GaveUpStandDownSec = 45;

        private double standDownUntil;

        protected override bool ShouldRun()
        {
            if (Villager == null) return false;
            if (Villager.CaravanId != 0) return false;   // on the road: the caravan keeps walking

            EnumDayPhase phase = Phase;
            bool bedtime = phase == EnumDayPhase.Sleep || phase == EnumDayPhase.Shelter;

            // Out of bed when it is not bedtime, whoever put them there. EntityAgent
            // re-mounts a saved seat on load (decompiled: Initialize reads "mountedOn"),
            // so a villager saved asleep comes back asleep, and the only unmount in the
            // mod was this task's own OnStop, which only fires for a mount it made. A
            // villager loaded in bed at 05:59 otherwise stayed there all day.
            //
            // Before the village check: a villager saved asleep whose village was removed
            // while they were unloaded comes back mounted with no village, and would
            // otherwise be pinned in that bed for good.
            if (!bedtime && entity.MountedOn?.MountSupplier is BlockEntityBed)
            {
                entity.TryUnmount();
            }

            if (Villager.VillageId == 0) return false;

            if (entity.World.ElapsedMilliseconds / 1000.0 < standDownUntil) return false;
            return bedtime;
        }

        protected override void OnStart()
        {
            mounted = false;
            shelteringByBed = false;
            retryAt = 0;
            gaveUpChasingAt = entity.World.ElapsedMilliseconds / 1000.0 + WalkTimeoutSeconds;

            bedPos = FindBed();
            if (bedPos != null) Villager.OrderGoto(bedPos, MoveSpeeds.Walk);
        }

        protected override bool OnTick(float dt)
        {
            EnumDayPhase phase = Phase;
            if (phase != EnumDayPhase.Sleep && phase != EnumDayPhase.Shelter) return false;

            // Still actually in it? Beds throw people out: a temporal storm, a broken
            // bed. The flag is only a record of the last mount, so check the outcome.
            if (mounted && entity.MountedOn == null) mounted = false;

            if (mounted) return true;

            double now = entity.World.ElapsedMilliseconds / 1000.0;

            if (bedPos == null)
            {
                // No bed to go to, or could not get to the one they had. End and wait a
                // while before asking again, so the tether gets a turn.
                standDownUntil = now + GaveUpStandDownSec;
                return false;
            }

            // Vec3d.SquareDistanceTo(Vec3d) written out, float cast included, so the two
            // Vec3ds it built every tick on the way to bed are not needed.
            double bx = entity.Pos.X - (bedPos.X + 0.5);
            double by = entity.Pos.InternalY - bedPos.InternalY;
            double bz = entity.Pos.Z - (bedPos.Z + 0.5);
            double distSq = (float)(bx * bx + by * by + bz * bz);
            float arrival = FFConfig.Current.Schedule.BedArrivalBlocks;

            if (distSq <= arrival * arrival)
            {
                // Got here, so the walk timeout is spent. Without this a villager tipped
                // out of bed hours after arriving was a block from the bed and already
                // past the deadline, and gave up on it as unreachable.
                gaveUpChasingAt = now + WalkTimeoutSeconds;

                // A storm the bed will not let anyone sleep through. The engine's bed
                // unmounts its sleeper on its next 200 ms rest tick and teleports them
                // to a free block beside it, so mounting here was a five-times-a-second
                // mount, unmount and teleport loop for the whole storm, per villager.
                // Detecting the unmount was never enough; the fix is not to get in.
                // Stay by the bed instead, which is indoors, which is what sheltering
                // asks for. When the storm passes the phase changes and this either
                // ends (daytime) or gets into bed (night).
                if (BedRefusesSleepers())
                {
                    Villager.CancelGoto();
                    shelteringByBed = true;
                    return true;
                }
                shelteringByBed = false;

                if (TryGetIntoBed()) return true;

                // Standing at the bed and cannot use it: somebody broke it, somebody else
                // is in it, or it is not a bed any more. This used to return true
                // regardless, and because the walk timeout below is only read while the
                // villager is still on the way, nothing ever ended the task. It held the
                // slot until dawn, blocking the tether and every job, and asked for the
                // block entity again on every tick of the night.
                //
                // Give up on the bed and stand down like a villager who has none, so the
                // next attempt is a fresh FindBed in a while rather than another grab at
                // the same bed thirty times a second.
                Villager.CancelGoto();
                bedPos = null;
                standDownUntil = now + GaveUpStandDownSec;
                return false;
            }

            if (now > gaveUpChasingAt)
            {
                // Could not get there. Sleeping on the ground beats standing in a field
                // walking into a wall all night.
                Villager.CancelGoto();
                bedPos = null;
                DevStats.Bump(StatGaveUpWalking);
                standDownUntil = now + GaveUpStandDownSec;
                return false;
            }

            // The walk ended without arriving, so ask for it again rather than standing
            // there until the timeout. One refused path should not cost a night's sleep.
            if (Villager.GotoTarget == null && now >= retryAt)
            {
                retryAt = now + 4;
                Villager.OrderGoto(bedPos, MoveSpeeds.Walk);
            }

            return true;
        }

        /// <summary>
        /// Actually lie down. The game's beds are mountable seats, so a villager uses one
        /// the same way a player does, which is why they visibly lie in it rather than
        /// standing beside it looking tired.
        ///
        /// Reports whether they are actually lying in it now, not whether they tried.
        /// </summary>
        private bool TryGetIntoBed()
        {
            Villager.CancelGoto();

            BlockEntityBed bed = entity.World.BlockAccessor.GetBlockEntity(bedPos) as BlockEntityBed;

            // The block entity sits on the head half. The facility scan only ever records
            // the head, but if this is somehow the feet, find this bed's own head and
            // nothing else. The old version took the first bed block entity in any of
            // the four neighbours, which in a row of beds is somebody else's bed.
            if (bed == null) bed = HeadOfThisBed(bedPos);

            if (bed == null) return false;

            // Already in it. A villager saved asleep is re-mounted by the engine on load,
            // before this task has run, so the occupant AnyMounted reports can be them.
            // Reading that as "somebody else is in my bed" stood them down and left them
            // mounted with nothing that would ever take them out.
            //
            // Either side of the mount counts. EntityAgent.Initialize sets MountedOn before
            // TryMount on load and leaves it set if TryMount is refused (decompiled), for
            // instance when the bed still holds a stale copy of this villager from a chunk
            // that unloaded without unmounting. Then the villager is pinned to the bed
            // while the bed thinks someone else is in it.
            if (bed.MountedBy == entity || entity.MountedOn == bed)
            {
                mounted = true;
                return true;
            }

            if (bed.AnyMounted()) return false;

            IMountableSeat seat = (bed as IMountable)?.Seats?.Length > 0
                ? ((IMountable)bed).Seats[0]
                : null;

            if (seat != null && seat.CanMount(entity) && entity.TryMount(seat))
            {
                // TryMount reports the attempt. MountedOn is the outcome.
                mounted = entity.MountedOn != null;
            }

            return mounted;
        }

        /// <summary>
        /// The head block entity belonging to the bed whose feet are at this position,
        /// or null if the block here is not a bed's feet.
        ///
        /// Uses the same pairing the game uses to break both halves together
        /// (BlockBed.OnBlockRemoved, decompiled): the other half is one block along the
        /// block's own side code, flipped for the feet. Each candidate head is checked
        /// the other way round as well, so a head that merely happens to be next door
        /// is never mistaken for this bed's.
        /// </summary>
        private BlockEntityBed HeadOfThisBed(BlockPos pos)
        {
            IBlockAccessor ba = entity.World.BlockAccessor;
            Block here = ba.GetBlock(pos);
            if (!(here is BlockBed) || here.Variant == null) return null;
            if (!here.Variant.TryGetValue("part", out string part) || part != "feet") return null;

            BlockFacing side = BlockFacing.FromCode(here.LastCodePart());
            if (side == null) return null;

            BlockPos headPos = pos.AddCopy(side.Opposite);
            Block head = ba.GetBlock(headPos);
            if (!(head is BlockBed)) return null;

            BlockFacing headSide = BlockFacing.FromCode(head.LastCodePart());
            if (headSide == null || !headPos.AddCopy(headSide).Equals(pos)) return null;

            return ba.GetBlockEntity(headPos) as BlockEntityBed;
        }

        /// <summary>
        /// Whether the game's bed would throw a sleeper out right now.
        ///
        /// Exactly the test BlockEntityBed.RestPlayer makes in 1.22.7, decompiled rather
        /// than inferred: storm sleeping off in the world config and any storm strength
        /// at all. Deliberately not VillageSchedule.IsStorming, which also asks about
        /// local stability, because what matters here is what the bed will do.
        /// </summary>
        private bool BedRefusesSleepers()
        {
            if (entity.World.Config.GetString("temporalStormSleeping", "0").ToInt() != 0) return false;

            stability ??= entity.Api.ModLoader.GetModSystem<SystemTemporalStability>();
            return stability != null && stability.StormStrength > 0f;
        }

        protected override void OnStop(bool cancelled)
        {
            if (mounted) entity.TryUnmount();
            mounted = false;
            shelteringByBed = false;

            // Deliberately does not cancel the walk. Something that preempts this task
            // and wants the villager elsewhere orders its own walk, which replaces this
            // one. An older version that cancelled here, when walking shared this slot,
            // tore up the order the instant it was given and nobody ever arrived.
            bedPos = null;
        }

        private BlockPos FindBed()
        {
            var registry = CachedRegistry;
            Village village = registry?.Get(Villager.VillageId);
            if (village == null) return null;

            VillageFacility bed = VillageRegistry.BedOf(village, entity.EntityId);
            if (bed != null) return bed.Pos;

            // Not assigned one yet. Ask now rather than standing around until the daily
            // tick gets round to it, because it is already bedtime.
            return registry.AssignBed(village, Villager)?.Pos;
        }

        public override string DebugLabel()
            => Phase == EnumDayPhase.Shelter
                ? (mounted ? "sheltering in bed" : shelteringByBed ? "sheltering by bed" : "sheltering")
                : (mounted ? "asleep" : bedPos == null ? "no bed" : "going to bed");
    }
}
