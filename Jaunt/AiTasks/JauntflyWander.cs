
using Jaunt.Behaviors;
using Jaunt.Entities;
using System;
using System.Runtime.CompilerServices;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

#nullable disable

namespace Jaunt.AiTasks
{
    public class AiTaskJauntFlyWander : AiTaskJauntFlyBase
    {
        #region Wander Settings

        bool stayNearHome;
        float radius;
        float homeRange;
        float homeMaxRange;
        float minDistance;

        bool returningHome;
        float homeDetourTimer;

        float locationTimer;
        int locationCount;
        float locationCountAvg;
        float locationCountVar;
        NatFloat maxLocationCount;
        int locationsVisited;

        float minlocationInterval;
        float maxlocationInterval;
        float locationInterval;
        string flightanim;

        #endregion

        #region Constructor

        public AiTaskJauntFlyWander(EntityAgent entity,JsonObject taskConfig,JsonObject aiConfig) : base(entity, taskConfig, aiConfig)
        {
            stayNearHome = taskConfig["stayNearHome"].AsBool(taskConfig["stayNearSpawn"].AsBool(false));

            radius = taskConfig["radius"].AsFloat(50f);
            homeRange = taskConfig["homeRange"].AsFloat(radius);
            homeMaxRange = taskConfig["homeMaxRange"].AsFloat(homeRange * 2f);
            minDistance = taskConfig["minDistance"].AsFloat(50f);

            minlocationInterval = taskConfig["minlocationInterval"].AsFloat(8f);
            maxlocationInterval = taskConfig["maxlocationInterval"].AsFloat(15f);

            locationCountAvg = taskConfig["locationCountAvg"].AsFloat(4.5f);
            locationCountVar = taskConfig["locationCountVar"].AsFloat(1.5f);

            if (homeRange <= 0f) homeRange = radius;
            if (homeMaxRange > 0f && homeMaxRange < homeRange) homeMaxRange = homeRange;
        }

        #endregion

        #region Execution

        public override bool ShouldExecute()
        {
            return base.ShouldExecute();
        }

        public override void StartExecute()
        {
            base.StartExecute();
            flightanim = flyAnimation;
			homeDetourTimer = 0f;
            maxLocationCount = NatFloat.create(EnumDistribution.UNIFORM,locationCountAvg,locationCountVar);

            locationCount = (int)maxLocationCount.nextFloat();
            locationsVisited = 0;

            locationInterval = RandomLocationInterval();
            locationTimer = locationInterval;

            returningHome = stayNearHome && Flyer.IsBeyondSpawn(homeMaxRange);

            locationPos = returningHome? Flyer.GetSpawnPosCopy(): ChooseLocation();
			entity.GetBehavior<EntityBehaviorJauntRayCasting>()?.UpdateWaypointRay(locationPos);
        }

        public override bool ContinueExecute(float dt)
        {
            homeDetourTimer = Math.Max(0f, homeDetourTimer - dt);

            UpdateHomeReturn();

            base.ContinueExecute(dt);

            locationTimer -= dt;

            if (!returningHome && locationTimer <= 0)
            {
                if (locationsVisited < locationCount)
                {
                    locationPos = ChooseLocation();
					entity.GetBehavior<EntityBehaviorJauntRayCasting>()?.UpdateWaypointRay(locationPos);
                    locationsVisited++;

                    locationInterval = RandomLocationInterval();
                    locationTimer = locationInterval;

                if (isGliding)
					{
						flightanim = flyAnimation;
					}
                }
                else
                {
                    Flyer.RegisterAirborneActivityCompleted();
                    return false;
                }
            }

			if ( locationTimer <= locationInterval * 0.2f && !isGliding )
			{
				flightanim = glideAnimation;
			}

            double currentY = entity.Pos.Motion.Y;
            string targetAnim;

            if (currentY > 0.02) targetAnim = flyupAnimation;
            else if (currentY < -0.02) targetAnim = flydownAnimation;
            else
            {
                targetAnim = flightanim;

                if (flightanim == glideAnimation && !isGliding)
                {
                    isGliding = true;
                    currentMoveSpeed = moveSpeed / 1.5f;
                }
                else if (flightanim == flyAnimation && isGliding)
                {
                    isGliding = false;
                    currentMoveSpeed = moveSpeed;
                }
            }
            if (Flyer.CurrentAiFlightAnimation != targetAnim)
            {
                Flyer.SetAiFlightAnimation(targetAnim);
            }



            return true;
        }

        public override void FinishExecute(bool cancelled)
        {
    		entity.GetBehavior<EntityBehaviorJauntRayCasting>()?.ClearWaypointRay();
            base.FinishExecute(cancelled);
        }

        #endregion

        #region Waypoints

        private Vec3d ChooseLocation()
        {
            Vec3d origin;
            float searchRadius;

            if (stayNearHome)
            {
                origin = Flyer.GetSpawnPosCopy();
                searchRadius = Math.Min(radius, homeRange);
            }
            else
            {
                origin = entity.Pos.XYZ;
                searchRadius = radius;
            }

            double rndx = 0;
            double rndz = 0;

            for (int i = 0; i < 10; i++)
            {
                float yaw = (float)world.Rand.NextDouble()
                    * GameMath.TWOPI;

                rndx = searchRadius * Math.Sin(yaw);
                rndz = searchRadius * Math.Cos(yaw);

                if (origin.AddCopy(rndx, 0, rndz)
                    .HorizontalSquareDistanceTo(entity.Pos.XYZ)
                    > minDistance * minDistance)
                {
                    break;
                }
            }

            return origin.AddCopy(rndx, 0, rndz);
        }


        protected override void OnCollision()
        {
            if (returningHome) return;
            
            locationPos = ChooseLocation();
            locationInterval = RandomLocationInterval();
            locationTimer = locationInterval;
            
        }

        protected override void OnStuck()
        {
            entity.Pos.Yaw += GameMath.PI;
            ChooseEscapeWaypoint();
            homeDetourTimer = 4f;
        }
        protected override float EscapeDistance => Math.Max(20f, Math.Min(radius, 40f));
        protected override void ChooseEscapeWaypoint()
        {
            base.ChooseEscapeWaypoint();

            locationInterval = RandomLocationInterval();
            locationTimer = locationInterval;
        }

        private float RandomLocationInterval()
        {
            return minlocationInterval
                + (float)world.Rand.NextDouble()
                * (maxlocationInterval - minlocationInterval);
        }

        #endregion

        #region Home Return

        private void UpdateHomeReturn()
        {
            if (!stayNearHome)
            {
                returningHome = false;
                return;
            }

            double distSq = Flyer.HorizontalSquareDistanceToSpawn(entity.Pos.XYZ);

            if (homeMaxRange > 0f &&distSq > homeMaxRange * homeMaxRange)
            {
                returningHome = true;
            }
            else if (returningHome &&distSq <= homeRange * homeRange)
            {
                returningHome = false;
                locationTimer = 0f;
            }

            if (returningHome && homeDetourTimer <= 0f)
            {
                locationPos = Flyer.GetSpawnPosCopy();
            }
        }

        #endregion
    }
}
