using System.Collections.Generic;
using Jaunt.Behaviors;
using Jaunt.Entities;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.GameContent;
using System.Linq;

namespace Jaunt
{
	public static class JauntFlightUtil
	{
		//Health gates are a ratio of max health from 0 to 1, could probably find a better place for this but its handy...
		public static bool IsHealthWithinGate(EntityAgent entity, float minHealth, float maxHealth)
		{
			if (minHealth <= 0f && maxHealth >= 1f) return true;

			EntityBehaviorHealth health = entity.GetBehavior<EntityBehaviorHealth>();
			if (health == null || health.MaxHealth <= 0f) return true;

			float healthRatio = health.Health / health.MaxHealth;
			return healthRatio >= minHealth && healthRatio <= maxHealth;
		}

		//Keep the target height above any liquid surface
		public static double GetDesiredFlyHeight(EntityAgent entity, double heightAboveGround)
		{
			int terrainYPos = entity.World.BlockAccessor.GetTerrainMapheightAt(entity.Pos.AsBlockPos);
			int tries = 10;
			while (tries-- > 0)
			{
				Block block = entity.World.BlockAccessor.GetBlockRaw((int)entity.Pos.X, terrainYPos, (int)entity.Pos.Z, BlockLayersAccess.Fluid);
				if (block.IsLiquid())
				{
					terrainYPos++;
				}
				else break;
			}
			return terrainYPos + heightAboveGround;
		}
		
		public static bool GetObstacle(EntityAgent entity, string direction = "Ahead")
			{
				var rayCasting = entity.GetBehavior<EntityBehaviorJauntRayCasting>();
				switch (direction)
				{
					case "Ahead": return rayCasting.ObstacleAhead;
					case "Above": return rayCasting.ObstacleAbove;
					case "Below": return rayCasting.ObstacleBelow;
					case "Left": return rayCasting.ObstacleLeft;
					case "Right": return rayCasting.ObstacleRight;
				}
				return false;
			}

		public static (bool Ahead, bool Above, bool Below, bool Left, bool Right) GetObstacles(EntityAgent entity)
		{
			var rayCasting = entity.GetBehavior<EntityBehaviorJauntRayCasting>();

			if (rayCasting == null) return (false, false, false, false, false);

			return (
				rayCasting.ObstacleAhead,
				rayCasting.ObstacleAbove,
				rayCasting.ObstacleBelow,
				rayCasting.ObstacleLeft,
				rayCasting.ObstacleRight
			);
		}
		public static void EnableRayCasting(EntityAgent entity)
		{
			var rayCasting = entity.GetBehavior<EntityBehaviorJauntRayCasting>();
			if (rayCasting != null) rayCasting.SyncedRayCastToggle = true;
		}		
		public static void DisableRayCasting(EntityAgent entity)
		{
			var rayCasting = entity.GetBehavior<EntityBehaviorJauntRayCasting>();
			if (rayCasting != null) rayCasting.SyncedRayCastToggle = false;
		}
	}
}
