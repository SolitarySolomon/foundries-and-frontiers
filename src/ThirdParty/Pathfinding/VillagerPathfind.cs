// Adapted from VS Village (https://github.com/G3rste/vsvillage), MIT licensed.
// See src/ThirdParty/LICENSE-vsvillage.txt. Changes: namespace, the coupling to
// VS Village's own village types replaced with IPathCrowdPolicy, instrumentation,
// and the door cells on a path handed to the walker.

using System.Collections.Generic;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;

namespace FoundriesFrontiers;

public class VillagerPathfind
{
	private VillagerAStarNew villagerAStar;

	// CHANGED FROM UPSTREAM: the WaypointAStar instance is gone. It was constructed and
	// never used.

	public VillagerPathfind(ICoreServerAPI sapi)
	{
		// relight:false because pathfinding only reads blocks; the lighting machinery was dead overhead per villager.
		ICachingBlockAccessor cachingBlockAccessor = sapi.World.GetCachingBlockAccessor(synchronize: true, relight: false);
		villagerAStar = new VillagerAStarNew(cachingBlockAccessor, sapi.World);
	}

	public BlockPos GetStartPos(Vec3d startPos)
	{
		return villagerAStar.GetStartPos(startPos);
	}

	/// <param name="owner">Who will walk it. Passed per call because this instance is
	/// shared by every villager on the server; see VillagerAStarNew.</param>
	public List<VillagerPathNode> FindPath(BlockPos start, BlockPos end, Entity owner = null)
	{
		// Defers to VillagerAStarNew.FindPath default (12000). The previous 5000 cap silently failed long routes.
		return villagerAStar.FindPath(start, end, owner);
	}

	public List<Vec3d> FindPathAsWaypoints(BlockPos start, BlockPos end, Entity owner = null)
	{
		List<VillagerPathNode> list = FindPath(start, end, owner);
		if (list != null)
		{
			return ToWaypoints(list);
		}
		return null;
	}

	/// <summary>
	/// As FindPathAsWaypoints, and also says which waypoints stand in a door or gate:
	/// doorCells[i] is that waypoint's cell, or null. The walker reads the door there
	/// itself when it arrives, because what the search saw may have changed by then.
	/// </summary>
	public List<Vec3d> FindPathAsWaypoints(BlockPos start, BlockPos end, Entity owner, out List<BlockPos> doorCells)
	{
		doorCells = null;
		List<VillagerPathNode> list = FindPath(start, end, owner);
		List<Vec3d> waypoints = ToWaypoints(list);
		if (waypoints == null) return null;
		doorCells = new List<BlockPos>(waypoints.Count);
		for (int i = 1; i < list.Count; i++)
		{
			doorCells.Add(list[i].IsDoor ? list[i].BlockPos.Copy() : null);
		}
		return waypoints;
	}

	public List<Vec3d> ToWaypoints(List<VillagerPathNode> path)
	{
		// path.Count == 1 means start equals end: nothing to walk to. Return null so callers branch on "already there".
		if (path == null || path.Count <= 1) return null;
		List<Vec3d> list = new List<Vec3d>(path.Count);
		for (int i = 1; i < path.Count; i++)
		{
			list.Add(path[i].ToWaypoint());
		}
		return list;
	}
}
