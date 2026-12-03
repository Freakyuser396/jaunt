using Jaunt.Entities;
using System;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

using System.Collections.Generic;
using Vintagestory.API.Client;
using System.Linq;
using System.Threading;
using Vintagestory.API.Util;

#nullable disable

namespace Jaunt.AiTasks
{
	//General airborne roaming
	//Handles waypoints, gliding and the home leash
	public class AiTaskJauntFlyBase : AiTaskBase, IJauntFlightTask
	{

		protected float moveSpeed;
		protected float currentMoveSpeed;

		public Vec3d locationPos;

		protected EntityFlyingAgent Flyer => entity as EntityFlyingAgent;

		protected double desiredYPos;

		protected bool isGliding;

		//Collision climb state
		//This keeps us flying instead of landing on a hill
		float collisionCooldown;
		float collisionClearTimer;
		double collisionClimbBoost;

		//Stuck escape state
		//Repeated collisions with no movement mean the waypoint is behind a wall
		Vec3d lastCollisionPos = new Vec3d();
		bool hasLastCollisionPos;
		int stuckCollisionCount;
        

		float height;
		protected string flyAnimation;
		protected string glideAnimation;
		protected string flyupAnimation;
		protected string flydownAnimation;

		bool rayCastActive;
        bool usesRayCast;        

        bool wasleft;
        bool wasright;

        int lefttimer;
        int righttimer;
        int getoutofwaterboost;


		public AiTaskJauntFlyBase(EntityAgent entity, JsonObject taskConfig, JsonObject aiConfig) : base(entity, taskConfig, aiConfig)
		{
			usesRayCast = taskConfig["usesRayCast"].AsBool(true);
			moveSpeed = taskConfig["movespeed"].AsFloat(taskConfig["currentMoveSpeed"].AsFloat(0.04f));
			height = taskConfig["height"].AsFloat(0f);
			flyAnimation = taskConfig["flyAnimation"].AsString("fly");
			glideAnimation = taskConfig["glideAnimation"].AsString("glide");
			flyupAnimation = taskConfig["flyupAnimation"].AsString("fly-up");
			flydownAnimation = taskConfig["flydownAnimation"].AsString("fly-down");
		}

		//Wander only runs after takeoff has finished
		public override bool ShouldExecute()
		{
			if (entity.World.Side != EnumAppSide.Server) return false;
			if (!PreconditionsSatisfied()) return false;
			if (Flyer == null) return false;
			if (Flyer.FlightPhase != JauntFlightPhase.Airborne) return false;
			if (Flyer.LandingRequested) return false;
			if (entity.World.ElapsedMilliseconds < cooldownUntilMs) return false;

			return true;
		}

		public override void StartExecute()
		{
			base.StartExecute();
			//Fresh wander cycle
			currentMoveSpeed = moveSpeed;
			isGliding = false;
			collisionCooldown = 0f;
			collisionClearTimer = 0f;
			collisionClimbBoost = 0;
			lastCollisionPos.Set(entity.Pos.XYZ);
			hasLastCollisionPos = false;
			stuckCollisionCount = 0;
			entity.Pos.Roll = 0;
            wasleft = false;
            wasright = false;
            lefttimer = 0;
            righttimer = 0;
            getoutofwaterboost = 0;

            if (usesRayCast)JauntFlightUtil.EnableRayCasting(entity);

			Flyer.SetAiFlightAnimation(flyAnimation);

			if (Flyer.DesiredFlyHeight <= 0)
			{
				Flyer.DesiredFlyHeight = 20.0;
			}

			ReadjustFlyHeight();
		}
		public override bool ContinueExecute(float dt)
		{

			if (entity.OnGround || entity.World.Rand.NextDouble() < 0.03)
			{
				ReadjustFlyHeight();
			}

            ObstacleAvoidance();
            CollisionHandling(dt);

			double dy = desiredYPos + collisionClimbBoost - entity.Pos.Y;
			double yMot = GameMath.Clamp(dy, -1, 1);

			//Turn toward the waypoint and move forward
			double dx = locationPos.X - entity.Pos.X;
			double dz = locationPos.Z - entity.Pos.Z;

			float locationYaw = (float)Math.Atan2(dx, dz);

			entity.Pos.Yaw += GameMath.AngleRadDistance(entity.Pos.Yaw, locationYaw) * dt / 7;

			double cosYaw = Math.Cos(entity.Pos.Yaw);
			double sinYaw = Math.Sin(entity.Pos.Yaw);

			entity.Controls.WalkVector.Set(sinYaw, yMot, cosYaw);
			entity.Controls.WalkVector.Mul(currentMoveSpeed);

			if (yMot < 0) entity.Controls.WalkVector.Mul(0.5);

			if (entity.Swimming)
			{
				entity.Controls.WalkVector.Y = 2 * currentMoveSpeed;
				entity.Controls.FlyVector.Y = 2 * currentMoveSpeed;
			}
            int maxboost = 10;
            bool feetwet = entity.FeetInLiquid;
            if (feetwet)
            {          
                if (getoutofwaterboost < maxboost)
                    {
                        getoutofwaterboost++;  
                    }
                entity.Pos.Motion.Y += getoutofwaterboost/1000;
                entity.Api.Logger.Notification( $"[Jaunt Water FlyBase] " + entity.EntityId + $"Y={entity.Pos.Y:0.00}, " + $"Target={desiredYPos:0.00}, ");
       
            }
            else getoutofwaterboost = 1;

			return true;
		}

        public void ObstacleAvoidance()
        {			
            var obstacles = JauntFlightUtil.GetObstacles(entity);
                if (obstacles.Ahead || obstacles.Above || obstacles.Below || obstacles.Left || obstacles.Right)
                    {
                        bool ahead = obstacles.Ahead;
                        bool above = obstacles.Above;
                        bool below = obstacles.Below;
                        bool left = obstacles.Left;
                        bool right = obstacles.Right;
                        bool sides = right && left;
        
                            if (left && !right)
                            {
                             //   entity.Api.Logger.Notification($"[Jaunt] " + entity.EntityId + " Left blocked, turn right");
                                wasleft = true;
                            }
                            else if (right && !left)
                            {
                             //   entity.Api.Logger.Notification($"[Jaunt] " + entity.EntityId + " Right blocked, turn left");
                                wasright = true;
                            }
                            else if (ahead)
                            {
                            if (!wasleft && !wasright)
                                {
                                if (entity.World.Rand.NextDouble() > 0.5)
                                    {
                                        wasleft = true;
                                   //     entity.Api.Logger.Notification($"[Jaunt] " + entity.EntityId + " ahead blocked, turn left");
                                        }
                                else
                                    {
                                        wasright = true;
                                   //     entity.Api.Logger.Notification($"[Jaunt] " + entity.EntityId + " ahead blocked, turn right");
                                        }
                                }
                            }
                            else
                            {
                                wasleft = false;
                                wasright = false;
                                lefttimer = 0;
                                righttimer = 0;
                            }

                            if (wasleft)
                                {
                                    lefttimer++;
                                    if (lefttimer < 9)
                                        {
                                            entity.Pos.Yaw -= lefttimer/300;
                                        }
                                    else entity.Pos.Yaw -= 0.03f;
                                }
                            else if (wasright)
                                {
                                    righttimer++;
                                    if (righttimer < 9)
                                        {
                                            entity.Pos.Yaw += righttimer/300;
                                        }
                                    else entity.Pos.Yaw += 0.03f;
                                }

                            if (Math.Abs(entity.Pos.Y - (desiredYPos + collisionClimbBoost)) < 3.0)
                            {
                                if (above && !below)
                                {
                                 //       entity.Api.Logger.Notification($"[Jaunt] " + entity.EntityId + " above blocked, get lower");
                                        collisionClearTimer = 3f;
                                    collisionClimbBoost = Math.Max(0f, collisionClimbBoost - 2f);
                                }
                                else if (below && !above)
                                {
                                //        entity.Api.Logger.Notification($"[Jaunt] " + entity.EntityId + " below blocked, climb");
                                        collisionClearTimer = 3f;
                                        collisionClimbBoost = Math.Min(24f, collisionClimbBoost + 2f);
                                }
                            }						


                    }
                    else
                    {
                        wasleft = false;
                        wasright = false;
                        lefttimer = 0;
                        righttimer = 0;
                    }
        }
        public void CollisionHandling(float dt)
        {			
            collisionCooldown = Math.Max(0f, collisionCooldown - dt);

			//The extra climb is temporary it clears after a few seconds without a collision
			if (collisionClearTimer > 0f)
			{
				collisionClearTimer -= dt;
				if (collisionClearTimer <= 0f)
				{
					collisionClimbBoost = 0;
				}
			}

			//Collision handling climbs a little more each hit and pick a new spot
			if (collisionCooldown <= 0f && entity.CollidedHorizontally)
			{
				collisionCooldown = 2f;
				collisionClearTimer = 3f;
				collisionClimbBoost = Math.Min(24.0, collisionClimbBoost + 6.0);

				isGliding = false;
				currentMoveSpeed = moveSpeed;
				Flyer.SetAiFlightAnimation(flyAnimation);

				//Repeated collisions with almost no movement mean we are stuck
				double movedX = entity.Pos.X - lastCollisionPos.X;
				double movedZ = entity.Pos.Z - lastCollisionPos.Z;
				double movedSq = movedX * movedX + movedZ * movedZ;

				if (hasLastCollisionPos && movedSq < 1.0)
				{
					stuckCollisionCount++;
				}
				else
				{
					stuckCollisionCount = 0;
				}

				lastCollisionPos.Set(entity.Pos.XYZ);
				hasLastCollisionPos = true;

				if (stuckCollisionCount >= 2)
				{
					//Flip around and make a waypoint behind us
					//The normal random reroute can keep choosing the same wall
					collisionCooldown = 3f;
					stuckCollisionCount = 0;
                    OnStuck();	
                }
				else
				{
                    OnCollision();		
                }
			}
        }
        protected virtual void OnCollision()
        {
        }

        protected virtual void OnStuck()
        {
        }
		public override void FinishExecute(bool cancelled)
		{
			if (usesRayCast)JauntFlightUtil.DisableRayCasting(entity);
			//Cancelled tasks should not leave a flight clip running
			if (cancelled)
			{
				Flyer.StopAiFlightAnimation();
			}

			base.FinishExecute(cancelled);
		}

		private bool DebugMode => JauntModSystem.Instance?.DebugMode == true;

		private void DebugLog(string message)
		{
			if (!DebugMode) return;
			entity.Api.Logger.Debug(message);
		}

		protected void ReadjustFlyHeight()
		{
			double flyHeight = height > 0f ? height : Flyer.DesiredFlyHeight;
			if (flyHeight <= 0) return;
			desiredYPos = JauntFlightUtil.GetDesiredFlyHeight(entity, flyHeight);
		}


		//Puts a waypoint in front of the new heading
		//Flips yaw first when it wants to back away from a wall
        protected virtual float EscapeDistance => 30f;
		protected virtual void ChooseEscapeWaypoint()
		{
			double escapeX = Math.Sin(entity.Pos.Yaw) * EscapeDistance;
			double escapeZ = Math.Cos(entity.Pos.Yaw) * EscapeDistance;

			locationPos.Set(entity.Pos.X + escapeX, entity.Pos.Y, entity.Pos.Z + escapeZ);
		}


	}
}
