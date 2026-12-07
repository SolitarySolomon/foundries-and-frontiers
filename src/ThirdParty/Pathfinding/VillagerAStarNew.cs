// Adapted from VS Village (https://github.com/G3rste/vsvillage), MIT licensed.
// See src/ThirdParty/LICENSE-vsvillage.txt. Changes: namespace, the coupling to
// VS Village's own village types replaced with IPathCrowdPolicy, instrumentation,
// the pathfinding entity passed per call rather than held on the instance,
// crowding made a cost rather than a wall, and doors judged per position (open,
// openable by a villager, or shut to it) rather than forced through by block code.

using System;
using System.Collections.Generic;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace FoundriesFrontiers;

public class VillagerAStarNew
{
	public List<string> doorCodes;

	// CHANGED FROM UPSTREAM: climbableCodes and steppableCodes removed. Neither was read
	// anywhere. There is no vertical move generator (Cardinal.ALL is the eight horizontal
	// directions, and the only height changes are a 1.2 step up and a fall of up to
	// maxFallHeight), so a villager cannot climb a ladder, and a "ladder" in
	// traversableCodes below only lets a path pass through a ladder cell on the level.

	public ICachingBlockAccessor blockAccessor;

	// Held so traversable() can ask about door locks and land claims.
	public IWorldAccessor world;

	// Cached at construction so the per-door lock check skips the ModLoader.GetModSystem lookup.
	private ModSystemBlockReinforcement reinforcement;

	// CHANGED FROM UPSTREAM: what a door costs to path through when the walker has to
	// open it on the way. It is a pause and a swing, a couple of steps' worth; a choice,
	// not a measurement. Enough that an open doorway beside a shut one is preferred, and
	// small enough that a house is entered by its door rather than walked around.
	public const float ClosedDoorPathPenalty = 2f;

	// CHANGED FROM UPSTREAM: upstream forced every block whose code contained "door",
	// "gate" or "multiblock" through as passable, open or shut, then refused it only if a
	// padlock said so. So a villager planned through every closed door, walked into it,
	// and stood there until the stuck check gave up; and the upper half of any multiblock
	// at all, not just a door's, counted as air. Now the block code only says "ask", and
	// the answer comes from the door at that position: open is passable, shut but
	// openable by a villager (DoorPassage.MayOpen) is passable at ClosedDoorPathPenalty,
	// anything else is a wall, and a block that turns out to be no door at all goes to
	// the ordinary collision test like any other block.
	//
	// The answer is remembered for the length of one search and no longer. A search runs
	// to completion on the server thread with nothing else able to touch a door in the
	// middle of it, and the lock and claim checks deserialise chunk moddata, which is not
	// something to do eight times per door per search. Cleared at the start of each search.
	private const byte DoorNone = 1;
	private const byte DoorOpen = 2;
	private const byte DoorOpenable = 3;
	private const byte DoorShut = 4;
	// A wide door's back cell (where its wings swing to) while the door stands open.
	// Decompiled getColSelBoxes: the open wing's boxes sit in the hinge column's back
	// cell, which the 0.8 probe hits though the walker's body clears it. Without this an
	// open 2x2 gate lost half its routes that the same gate shut still had.
	private const byte DoorSwingOpen = 5;
	private readonly Dictionary<(int, int, int, int), byte> doorVerdicts = new Dictionary<(int, int, int, int), byte>();

	// The walker's village for this search, for the door claim test. Null for none.
	private Village claimVillage;

	// CHANGED FROM UPSTREAM: upstream kept the pathfinding entity in a field and set it
	// once, because upstream had one pathfinder per villager. This mod has one shared
	// pathfinder for the whole server, so there was no correct value to put in a field,
	// nothing ever assigned it, and every line of crowd avoidance was dead. The entity
	// now comes in with each FindPath call and the cells below are rebuilt for it.
	//
	// Nearby villager and player foot cells for the current search, or null for none.
	private HashSet<BlockPos> occupiedCells;

	// CHANGED FROM UPSTREAM: upstream made an occupied cell impassable, with a one-shot
	// "ignore the crowd" flag for callers to retry with. On a shared instance a one-shot
	// flag belongs to whoever calls next, and a hard block means one villager standing in
	// a doorway makes the building unreachable for everybody else, which with a full
	// failed search costing thousands of expansions is the expensive way to be wrong.
	// A cost instead: paths bend around people where there is room and go through them
	// where there is not, and repulseagents does the shoving. The figure is a choice,
	// not a measurement: about a dozen blocks of detour is worth avoiding one person.
	public const float CrowdPathPenalty = 12f;

	// CHANGED FROM UPSTREAM: three limits on what a refused search costs. Upstream was
	// bounded only by searchDepth, and a refusal is the worst case: every one of the
	// 12,000 expansions generates eight neighbours, each with collision probes and block
	// reads, synchronously on the server tick. The callers retry (the tether every four
	// seconds, bedtime the same), so one villager with no route paid that over and over.
	//
	// (A "no closer in N expansions" bail was tried and removed after review: a goal
	// inside a walled compound with its gate on the far side keeps the same distance the
	// whole way round, and needs most of the depth to find the gate.)
	//
	// 1. The same start and goal refused within this long are refused again at once.
	//    Nothing a retry four seconds later could change is likely to have changed, and
	//    a villager stuck in place asks from the same cell every time. Short enough that
	//    a door opened or a wall finished is noticed on the next try or the one after.
	public const long RefusalMemoryMs = 20000;

	// 2. A goal or start in an unloaded chunk is refused without searching. Unloaded
	//    chunks read as air through this accessor (decompiled: GetBlockId returns 0 with
	//    no chunk), which can never be stood on, so no path can reach one anyway.

	private readonly Dictionary<(int, int, int, int, int, int), long> recentRefusals = new Dictionary<(int, int, int, int, int, int), long>();

	public const string StatRefusedCached = "path.search_refused_cached";
	public const string StatUnloaded = "path.search_unloaded";
	public const string StatExhausted = "path.search_exhausted";

	// Nodes taken off the open set, summed over every search. Divided by path.found plus
	// path.failed it is the average size of a search, the number that decides what the
	// pathfinder costs.
	public const string StatExpansions = "path.expansions";

	public const float stepHeight = 1.2f;

	// Capped at 2 so villagers don't ragdoll off 3-5 block ledges. The traversable()
	// loop reads this constant directly; bump it here to widen drops in the future.
	public const int maxFallHeight = 2;

	// Extra A* cost per node at foot-level liquid. Picks dry detours over wading when one exists.
	public const float LiquidPathPenalty = 150f;

	// Extra A* cost per node at head-level liquid. Stacks with foot-level so fully-submerged swimming costs ~2x wading.
	public const float SubmergedPathPenalty = 100f;

	protected CollisionTester collTester;

	// The probe the collision tests use. Fixed, not the walker's hitbox, on purpose:
	// - wider than a seraph's 0.6, which with the near-centre offset below is what stops
	//   paths slipping between fence posts;
	// - 1.8 tall although the villager is 1.85, because the step-up test below lifts the
	//   probe 0.2 above the step. At 1.8 its top just touches the block two above a full
	//   step, which the strict collision test (alsoCheckTouch false) allows; at 1.85 it
	//   overlaps, and every one-block step with two blocks of headroom, a raised doorway
	//   included, became impassable. Tried and reverted after review.
	protected Cuboidf entityCollBox = new Cuboidf(-0.4f, 0f, -0.4f, 0.4f, 1.8f, 0.4f);

	protected double centerOffsetX = 0.5;

	protected double centerOffsetZ = 0.5;

	protected Vec3d tmpVec;

	protected BlockPos tmpPos;

	protected BlockPos tmpCornerA;

	protected BlockPos tmpCornerB;

	public List<string> traversableCodes;

	// Single shared Random per pathfinder instance - avoids two new Random() calls per
	// FindPath invocation which could produce correlated seeds when called in the same ms.
	private readonly Random _rng = new Random();

	// Stands in for a neighbour when asking the closed set, so a closed one costs no
	// allocation. Main thread only, like the rest of this instance.
	private readonly VillagerPathNode closedProbe = new VillagerPathNode(new BlockPos(0), new BlockPos(0), false);

	public VillagerAStarNew(ICachingBlockAccessor blockAccessor, IWorldAccessor world)
	{
		this.blockAccessor = blockAccessor;
		this.world = world;
		reinforcement = world?.Api?.ModLoader?.GetModSystem<ModSystemBlockReinforcement>();
		collTester = new CollisionTester();
		// CHANGED FROM UPSTREAM: "door", "gate" and "multiblock" were here as well, which
		// made every one of them passable whatever its state. They are asked about per
		// position through doorCodes instead; see DoorVerdictAt.
		traversableCodes = new List<string> { "ladder" };
		doorCodes = new List<string> { "door", "gate", "multiblock" };
		tmpVec = new Vec3d();
		tmpPos = new BlockPos(0);
		tmpCornerA = new BlockPos(0);
		tmpCornerB = new BlockPos(0);
	}

	/// <param name="owner">The entity that will walk the path, or null for no crowd
	/// avoidance. Excluded from its own crowd.</param>
	public List<VillagerPathNode> FindPath(BlockPos start, BlockPos end, Vintagestory.API.Common.Entities.Entity owner = null, int searchDepth = 12000)
	{
		// CHANGED FROM UPSTREAM: timed, for /ff debug perf.
		long t0 = DevStats.PathSearch.Begin();
		try { return FindPathUntimed(start, end, owner, searchDepth); }
		finally { DevStats.PathSearch.End(t0); }
	}

	private List<VillagerPathNode> FindPathUntimed(BlockPos start, BlockPos end, Vintagestory.API.Common.Entities.Entity owner, int searchDepth)
	{
		if (start == null || end == null) return null;

		// CHANGED FROM UPSTREAM: Begin() was never called. The accessor caches the last two
		// chunk objects it read by index (BlockAccessorCaching, decompiled), not block
		// values, and this one lives as long as the server. Without a Begin it could carry a
		// chunk reference from a search minutes ago into this one, including a chunk that
		// has since unloaded. Begin forgets the indexes, so each search looks its chunks up
		// fresh. It costs one lookup per chunk crossed.
		blockAccessor.Begin();

		long nowMs = world?.ElapsedMilliseconds ?? 0;
		var refusalKey = (start.X, start.Y, start.Z, end.X, end.Y, end.Z);
		if (recentRefusals.TryGetValue(refusalKey, out long refusedUntil))
		{
			if (nowMs < refusedUntil)
			{
				DevStats.Bump(StatRefusedCached);
				return null;
			}
			recentRefusals.Remove(refusalKey);
		}

		if (blockAccessor.GetChunkAtBlockPos(end) == null || blockAccessor.GetChunkAtBlockPos(start) == null)
		{
			DevStats.Bump(StatUnloaded);
			Refuse(refusalKey, nowMs);
			return null;
		}

		// Refresh nearby villager positions for soft crowd-avoidance. Bounded radius around start.
		RefreshOccupiedCells(start, owner);

		// Door state is read fresh for every search; see doorVerdicts.
		doorVerdicts.Clear();
		// CHANGED FROM UPSTREAM: whose doors these are depends on who walks. A land claim
		// of the village's founder lets that village through; see LandClaims.
		claimVillage = LandClaims.VillageOf(owner);

		// Probe near block centre so narrow collision (fences, posts) is reliably detected, no diagonal slip-through.
		centerOffsetX = 0.45 + _rng.NextDouble() * 0.10;
		centerOffsetZ = 0.45 + _rng.NextDouble() * 0.10;

		// SortedSet (O log n min) + Dictionary (O 1 lookup) for the open set.
		SortedSet<VillagerPathNode> openSet    = new SortedSet<VillagerPathNode>();
		Dictionary<BlockPos, VillagerPathNode> openLookup = new Dictionary<BlockPos, VillagerPathNode>();
		HashSet<VillagerPathNode> closedSet    = new HashSet<VillagerPathNode>();

		VillagerPathNode startNode = new VillagerPathNode(start, end, IsDoorCell(start));
		openSet.Add(startNode);
		openLookup[start] = startNode;

		int iterations = 0;
		while (iterations++ < searchDepth && openSet.Count > 0)
		{
			VillagerPathNode current = openSet.Min;
			openSet.Remove(current);
			openLookup.Remove(current.BlockPos);
			closedSet.Add(current);

			if (current.BlockPos.Equals(end))
			{
				DevStats.Bump(StatExpansions, iterations);
				return current.RetracePath();
			}

			foreach (Cardinal cardinal in Cardinal.ALL)
			{
				// CHANGED FROM UPSTREAM: asks the closed set with a reused probe before
				// building the node. Node equality is its BlockPos (X, Y, Z, dimension), and
				// the probe carries exactly what the new node's AddCopy would, so the answer
				// is the same; in the middle of a search most neighbours are closed, and
				// each of those used to cost a node and a BlockPos for nothing.
				closedProbe.BlockPos.Set(current.BlockPos.X + cardinal.Normali.X, current.BlockPos.Y + cardinal.Normali.Y, current.BlockPos.Z + cardinal.Normali.Z);
				closedProbe.BlockPos.dimension = current.BlockPos.dimension;
				if (closedSet.Contains(closedProbe)) continue;

				VillagerPathNode neighbour = new VillagerPathNode(current, cardinal);

				float extraCost = 0f;
				if (!traversable(neighbour, end, cardinal, ref extraCost)) continue;

				// traversable() moves the node down a ledge or up a step, so it may now be
				// a cell already expanded. Re-expanding it was wasted work in exactly the
				// searches that already cost the most.
				if (closedSet.Contains(neighbour)) continue;

				// Villager- or player-occupied cells cost extra so paths bend around them.
				// Charged here, on the cell the node finally landed on, not inside
				// traversable() where it would hit the cell before a step or a drop moved it.
				// Never on the goal: that is where the walker is going, whoever stands there.
				if (occupiedCells != null && !neighbour.BlockPos.Equals(end) && occupiedCells.Contains(neighbour.BlockPos))
				{
					extraCost += CrowdPathPenalty;
				}

				neighbour.SetGCostFromParent(current, extraCost);
				neighbour.Init(end, IsDoorCell(neighbour.BlockPos));

				if (openLookup.TryGetValue(neighbour.BlockPos, out VillagerPathNode existing))
				{
					if (neighbour.gCost < existing.gCost - 0.0001f)
					{
						openSet.Remove(existing);
						openSet.Add(neighbour);
						openLookup[neighbour.BlockPos] = neighbour;
					}
				}
				else
				{
					openSet.Add(neighbour);
					openLookup[neighbour.BlockPos] = neighbour;
				}
			}
		}

		DevStats.Bump(StatExhausted);
		// The loop condition counts one past the last expansion on its way out.
		DevStats.Bump(StatExpansions, iterations - 1);
		Refuse(refusalKey, nowMs);
		return null;
	}

	private void Refuse((int, int, int, int, int, int) key, long nowMs)
	{
		// Bounded: drop what has expired, and if a crowd of distinct refusals still fills
		// it, start again rather than grow without limit.
		if (recentRefusals.Count >= 512)
		{
			List<(int, int, int, int, int, int)> expired = new List<(int, int, int, int, int, int)>();
			foreach (KeyValuePair<(int, int, int, int, int, int), long> kv in recentRefusals)
			{
				if (kv.Value <= nowMs) expired.Add(kv.Key);
			}
			foreach ((int, int, int, int, int, int) k in expired) recentRefusals.Remove(k);
			if (recentRefusals.Count >= 512) recentRefusals.Clear();
		}
		recentRefusals[key] = nowMs + RefusalMemoryMs;
	}

	// Builds the occupiedCells set from nearby villagers AND players so traversable() can
	// charge for walking through them. Skipped when owner is null (no avoidance) or when
	// the owner says crowding does not apply to it right now.
	private void RefreshOccupiedCells(BlockPos start, Vintagestory.API.Common.Entities.Entity owner)
	{
		if (owner == null || world == null) { occupiedCells = null; return; }
		// CHANGED FROM UPSTREAM: was a check on VS Village's own Village.IsGatherActive.
		// Replaced with an interface this mod owns, so the pathfinder has no knowledge of
		// villages at all - anything that wants crowd avoidance switched off says so.
		if ((owner as IPathCrowdPolicy)?.IgnoreCrowding == true)
		{
			occupiedCells = null;
			return;
		}
		if (occupiedCells == null) occupiedCells = new HashSet<BlockPos>();
		else occupiedCells.Clear();
		Vec3d center = start.ToVec3d();
		Vintagestory.API.Common.Entities.Entity[] nearby = world.GetEntitiesAround(center, 50f, 10f,
			// CHANGED FROM UPSTREAM: was HasBehavior<EntityBehaviorVillager>().
			e => e != owner
				&& (e is EntityPlayer || e is FFVillager));
		if (nearby == null) return;
		for (int i = 0; i < nearby.Length; i++)
		{
			occupiedCells.Add(nearby[i].Pos.AsBlockPos.Copy());
		}
	}

	// CHANGED FROM UPSTREAM: what a block is, for pathing, worked out once per block id.
	//
	// The door-code test, the traversable-code test and IsNarrowBarrier depend only on the block's
	// code and attributes, never on where it stands, and upstream answered them afresh
	// for every neighbour of every expansion: up to fifteen substring searches, a closure
	// for List.Exists and a JsonObject wrapper for the isFence lookup, per neighbour, and
	// a refused search considers up to 96,000 neighbours. The answers are kept here by
	// block id instead. Block ids belong to one world and this instance is built per
	// server start (PathfindingSystem), so the table never outlives its world.
	// traversableCodes and doorCodes are read once per id: nothing changes them after
	// construction, and anything that did would need to clear this.
	//
	// Only what a block IS goes in here. Whether a door at a position is open, shut or
	// locked is a different question with a different answer every time it is asked, and
	// is answered by DoorVerdictAt from the world.
	private const byte FlagKnown = 1;
	private const byte FlagDoor = 2;
	private const byte FlagTraversable = 4;
	private const byte FlagNarrow = 8;
	private byte[] blockFlags = new byte[4096];

	private byte FlagsOf(Block block)
	{
		if (block == null) return FlagKnown;
		int id = block.Id;
		if (id < 0) return ClassifyUncached(block);
		if (id >= blockFlags.Length)
		{
			Array.Resize(ref blockFlags, Math.Max(id + 1, blockFlags.Length * 2));
		}
		byte flags = blockFlags[id];
		if (flags == 0)
		{
			flags = ClassifyUncached(block);
			blockFlags[id] = flags;
		}
		return flags;
	}

	private byte ClassifyUncached(Block block)
	{
		byte flags = FlagKnown;
		if (isDoorUncached(block)) flags |= FlagDoor;
		if (block.Code != null && traversableCodes.Exists((string c) => block.Code.Path.Contains(c))) flags |= FlagTraversable;
		if (IsNarrowBarrierUncached(block)) flags |= FlagNarrow;
		return flags;
	}

	// Whether a block's code says it might be a door, a gate or part of one, and so has
	// to be asked about at its position. Not whether it is one.
	private bool isDoor(Block block) => (FlagsOf(block) & FlagDoor) != 0;

	/// <summary>
	/// Whether a door or gate fills this cell, open or shut. Marks the path node so the
	/// walking task knows where it may have to open one.
	/// </summary>
	private bool IsDoorCell(BlockPos pos)
	{
		Block block = blockAccessor.GetBlock(pos);
		if (!isDoor(block)) return false;
		byte verdict = DoorVerdictAt(pos, block);
		return verdict == DoorOpen || verdict == DoorOpenable || verdict == DoorShut;
	}

	private byte DoorVerdictAt(BlockPos pos, Block block)
	{
		var key = (pos.X, pos.Y, pos.Z, pos.dimension);
		if (doorVerdicts.TryGetValue(key, out byte known)) return known;

		byte verdict;
		DoorRef door = DoorPassage.Resolve(blockAccessor, pos, block);
		if (door == null) verdict = DoorNone;
		else if (door.SwingCell) verdict = door.IsOpen ? DoorSwingOpen : DoorNone;
		else if (door.IsOpen) verdict = DoorOpen;
		else if (DoorPassage.MayOpen(world, reinforcement, door, claimVillage)) verdict = DoorOpenable;
		else verdict = DoorShut;

		doorVerdicts[key] = verdict;
		return verdict;
	}

	private bool IsNarrowBarrier(Block block) => (FlagsOf(block) & FlagNarrow) != 0;

	private bool isDoorUncached(Block block)
	{
		bool result;
		if (block == null || block.Code == null)
		{
			result = false;
		}
		else
		{
			foreach (string doorCode in doorCodes)
			{
				if (block.Code.Path.Contains(doorCode))
				{
					return true;
				}
			}
			result = false;
		}
		return result;
	}

	public BlockPos GetStartPos(Vec3d startPos)
	{
		blockAccessor.Begin();
		BlockPos asBlockPos = startPos.AsBlockPos;
		tmpVec.Set(startPos.X, startPos.Y, startPos.Z);
		BlockPos result;
		if (!collTester.IsColliding(blockAccessor, entityCollBox, tmpVec, alsoCheckTouch: false))
		{
			result = asBlockPos;
		}
		else
		{
			double num = startPos.X - Math.Truncate(startPos.X);
			double num2 = startPos.Z - Math.Truncate(startPos.Z);
			BlockPos[] array = new BlockPos[4]
			{
				asBlockPos.NorthCopy(),
				asBlockPos.SouthCopy(),
				asBlockPos.WestCopy(),
				asBlockPos.EastCopy()
			};
			BlockPos[] array2 = array;
			BlockPos[] array3 = array2;
			foreach (BlockPos blockPos in array3)
			{
				tmpVec.Set((double)blockPos.X + 0.5, blockPos.Y, (double)blockPos.Z + 0.5);
				if (!collTester.IsColliding(blockAccessor, entityCollBox, tmpVec, alsoCheckTouch: false))
				{
					return blockPos;
				}
			}
			result = startPos.AsBlockPos;
		}
		return result;
	}

	// True if the block is a narrow barrier (fence/post/handrail/glasspane) that slips past the AABB probe. Gates and doors are allowed.
	protected bool IsNarrowBarrier(BlockPos pos) => IsNarrowBarrier(blockAccessor.GetBlock(pos));

	// The test itself, asked once per block id by FlagsOf.
	private static bool IsNarrowBarrierUncached(Block b)
	{
		string path = b?.Code?.Path;
		if (path == null) return false;

		// Allow gates/doors/trapdoors through the substring filter below.
		if (path.Contains("gate") || path.Contains("door")) return false;

		// isFence is vanilla's canonical fence attribute. Wattle fence sets it but
		// its code path is "wattle-..." with no "fence" substring; without this
		// check villagers walked through wattle fences and wandered out of town.
		if (b.Attributes?["isFence"].AsBool(false) == true) return true;

		// Substring fallback for blocks that don't set the attribute (modded content).
		return path.Contains("fence")
			|| path.Contains("palisade")
			|| path.Contains("glasspane")
			|| path.Contains("handrail");
	}

	// Diagonal NE move (x,z) -> (x+1,z+1) cuts between (x+1,z) and (x,z+1). True if either corner is a narrow barrier.
	private bool DiagonalCornerBlocked(BlockPos toPos, Cardinal fromDir)
	{
		tmpCornerA.Set(toPos.X - fromDir.Normali.X, toPos.Y, toPos.Z);
		tmpCornerB.Set(toPos.X, toPos.Y, toPos.Z - fromDir.Normali.Z);
		return IsNarrowBarrier(tmpCornerA) || IsNarrowBarrier(tmpCornerB);
	}

	protected virtual bool traversable(VillagerPathNode node, BlockPos target, Cardinal fromDir, ref float extraCost)
	{
		bool result;
		if (target.Equals(node.BlockPos))
		{
			// CHANGED FROM UPSTREAM: the goal was always accepted, so a goal standing in a
			// door the walker may not open was planned into and failed at the door on every
			// retry. Anything else about the goal is still taken on trust, as upstream did.
			Block goalBlock = blockAccessor.GetBlock(node.BlockPos);
			result = !isDoor(goalBlock) || DoorVerdictAt(node.BlockPos, goalBlock) != DoorShut;
		}
		else
		{
			tmpVec.Set((double)node.BlockPos.X + centerOffsetX, node.BlockPos.Y, (double)node.BlockPos.Z + centerOffsetZ);
			tmpPos.Set(node.BlockPos.X, node.BlockPos.Y, node.BlockPos.Z);
			Block nodeBlock = blockAccessor.GetBlock(tmpPos);

			// HARD BLOCK 1: the target block itself is a narrow barrier.
			// Covers fences, fence posts, handrails, glass panes - regardless of
			// centerOffset or which branch below would have run.  (The block
			// above is already covered by the entity's 1.8-tall AABB in
			// CollisionTester.IsColliding, so no need to check it explicitly.)
			// CHANGED FROM UPSTREAM: asks about nodeBlock, read from this same position
			// one line up, instead of reading the block a second time.
			if (IsNarrowBarrier(nodeBlock)) return false;

			// HARD BLOCK 2: diagonal moves must not cut across a fence corner.
			// Without this, two fences meeting at a post can be slipped through
			// diagonally because the CollisionTester probe lands just outside
			// the fence post's narrow collision box.
			if (fromDir.IsDiagonal && DiagonalCornerBlocked(node.BlockPos, fromDir))
			{
				return false;
			}

			byte nodeFlags = FlagsOf(nodeBlock);
			bool forceTraversable = (nodeFlags & FlagTraversable) != 0;

			// CHANGED FROM UPSTREAM: doors are judged where they stand; see doorVerdicts.
			// An open door is walked through whoever owns it, as a player could; one the
			// walker would have to open is passable only if it may be opened, and costs a
			// little for the stop. The probe is skipped for both, as upstream did, because
			// an open wing's box lies along the edge of its cell and the probe is wider
			// than the walker; the walker's own body clears it.
			if ((nodeFlags & FlagDoor) != 0)
			{
				byte verdict = DoorVerdictAt(node.BlockPos, nodeBlock);
				if (verdict == DoorShut) return false;
				if (verdict == DoorOpen || verdict == DoorOpenable || verdict == DoorSwingOpen)
				{
					forceTraversable = true;
					if (verdict == DoorOpenable) extraCost += ClosedDoorPathPenalty;
				}
			}


			if (forceTraversable || !collTester.IsColliding(blockAccessor, entityCollBox, tmpVec, alsoCheckTouch: false))
			{
				int num = 0;
				while (num <= maxFallHeight)
				{
					tmpPos.Set(node.BlockPos.X, node.BlockPos.Y - 1, node.BlockPos.Z);
					Block block = blockAccessor.GetBlock(tmpPos);
					if (!block.CanStep)
					{
						return false;
					}
					float traversalCost = block.GetTraversalCost(tmpPos, EnumAICreatureType.Humanoid);
					if (traversalCost > 10000f)
					{
						return false;
					}
					Cuboidf[] collisionBoxes = block.GetCollisionBoxes(blockAccessor, tmpPos);
					if (collisionBoxes != null && collisionBoxes.Length != 0)
					{
						extraCost += traversalCost;
						if (fromDir.IsDiagonal)
						{
							tmpVec.Add((0f - (float)fromDir.Normali.X) / 2f, 0.0, (0f - (float)fromDir.Normali.Z) / 2f);
							if (collTester.IsColliding(blockAccessor, entityCollBox, tmpVec, alsoCheckTouch: false))
							{
								return false;
							}
						}
						tmpPos.Set(node.BlockPos.X, node.BlockPos.Y, node.BlockPos.Z);
						Block block2 = blockAccessor.GetBlock(tmpPos, 2);
						float traversalCost2 = block2.GetTraversalCost(tmpPos, EnumAICreatureType.Humanoid);
						if (traversalCost2 > 10000f)
						{
							return false;
						}
						extraCost += traversalCost2;

						// Foot-level liquid surcharge. Not impassable; still crossable if no alternative exists in the search depth.
						if (block2.IsLiquid())
						{
							extraCost += LiquidPathPenalty;
						}

						// Head-level liquid surcharge stacks with foot, so submerged swimming costs ~2x wading (prevents preferring "swim across" over a bridge).
						tmpPos.Set(node.BlockPos.X, node.BlockPos.Y + 1, node.BlockPos.Z);
						Block headFluid = blockAccessor.GetBlock(tmpPos, 2);
						if (headFluid != null && headFluid.IsLiquid())
						{
							extraCost += SubmergedPathPenalty;
						}
						if (forceTraversable && fromDir.IsDiagonal)
						{
							extraCost += 8f;
						}
						return true;
					}
					tmpVec.Y -= 1.0;
					if (collTester.IsColliding(blockAccessor, entityCollBox, tmpVec, alsoCheckTouch: false))
					{
						return false;
					}
					num++;
					node.BlockPos.Y--;
				}
				result = false;
			}
			else
			{
				tmpPos.Set(node.BlockPos.X, node.BlockPos.Y, node.BlockPos.Z);
				// CHANGED FROM UPSTREAM: the same position nodeBlock was read from at the
				// top, with nothing written since, so it is reused rather than read twice
				// more (once here, once in the barrier test).
				Block block3 = nodeBlock;
				if (!block3.CanStep)
				{
					result = false;
				}
				else if (IsNarrowBarrier(block3))
				{
					// Never step up onto a narrow barrier.
					result = false;
				}
				else
				{
					float traversalCost3 = block3.GetTraversalCost(tmpPos, EnumAICreatureType.Humanoid);
					if (traversalCost3 > 10000f)
					{
						result = false;
					}
					else
					{
						extraCost += traversalCost3;
						float num2 = 0f;
						Cuboidf[] collisionBoxes2 = block3.GetCollisionBoxes(blockAccessor, tmpPos);
						if (collisionBoxes2 != null && collisionBoxes2.Length != 0)
						{
							Cuboidf[] array = collisionBoxes2;
							Cuboidf[] array2 = array;
							foreach (Cuboidf cuboidf in array2)
							{
								if (cuboidf.Y2 > num2)
								{
									num2 = cuboidf.Y2;
								}
							}
						}
						if (num2 > 1.2f)
						{
							return false;
						}
						tmpVec.Set((double)node.BlockPos.X + centerOffsetX, (double)node.BlockPos.Y + 1.2000000476837158 + (double)num2 - 1.0, (double)node.BlockPos.Z + centerOffsetZ);
						if (!collTester.IsColliding(blockAccessor, entityCollBox, tmpVec, alsoCheckTouch: false))
						{
							if (fromDir.IsDiagonal && collisionBoxes2 != null && collisionBoxes2.Length != 0)
							{
								tmpVec.Add((0f - (float)fromDir.Normali.X) / 2f, 0.0, (0f - (float)fromDir.Normali.Z) / 2f);
								if (collTester.IsColliding(blockAccessor, entityCollBox, tmpVec, alsoCheckTouch: false))
								{
									return false;
								}
							}
							node.BlockPos.Y += (int)(1f + num2 - 1f);
							result = true;
						}
						else
						{
							result = false;
						}
					}
				}
			}
		}
		return result;
	}

	// CHANGED FROM UPSTREAM: the two SetEntityCollisionBox overloads are gone. They were
	// never called, and the fixed probe above is deliberate; see its comment.
}
