    using System;
using System.Collections.Generic;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Client;
using Vintagestory.API.MathTools;
using Vintagestory.API.Datastructures;
using Jaunt.Entities;
using Vintagestory.GameContent;
using System.Linq;
using System.Threading;
using Vintagestory.API.Server;

#nullable disable
    

namespace Jaunt.Behaviors
{


    public class EntityBehaviorJauntParticles : EntityBehavior
    {
        private JauntParticleRenderer renderer;
        
        public EntityBehaviorJauntParticles(Entity entity) : base(entity)
        {
            
        }


        public float minUpdateInterval = 0.01f;
        public float maxUpdateInterval = 0.2f;
        public float maxSpeed = 0.5f;
        public EntityFlyingAgent flyer;
        public bool canFly;
        public bool configReady;
        public bool useParticlesRidden;
        public bool useParticlesAlone;
        public string[] APs;

        public int seaLevel;
        public override void Initialize(EntityProperties properties, JsonObject attributes)
        {
            base.Initialize(properties, attributes);

            minUpdateInterval = attributes["minUpdateInterval"].AsFloat(0.01f);
            maxUpdateInterval = attributes["maxUpdateInterval"].AsFloat(0.2f);

            useParticlesRidden = attributes["useParticlesRidden"].AsBool();
            useParticlesAlone = attributes["useParticlesAlone"].AsBool();
            maxSpeed = attributes["maxSpeed"].AsFloat(0.5f);
            APs = attributes["APs"].AsArray<string>() ?? Array.Empty<string>();

            if (entity.Api is not ICoreClientAPI capi) return;

            renderer = new JauntParticleRenderer(capi, this);
            capi.Event.RegisterRenderer(renderer, EnumRenderStage.Opaque);
        }
        public override void AfterInitialized(bool onFirstSpawn)
        {
            base.AfterInitialized(onFirstSpawn);
            flyer = entity as EntityFlyingAgent;

            if (entity.Code.Path.Contains("adult")) canFly = true;
            seaLevel = entity.Api.World.SeaLevel;

            configReady = true;

        }

        public override void OnEntityDespawn(EntityDespawnData despawn)
        {
            if (renderer != null)
            {
                if (entity.Api is ICoreClientAPI capi)
                {
                    capi.Event.UnregisterRenderer(renderer, EnumRenderStage.Opaque);
                }

                renderer.Dispose();
                renderer = null;
            }

            base.OnEntityDespawn(despawn);
        }
        public override string PropertyName() => "jaunt:particles";
    }


    public class JauntParticleRenderer : IRenderer
    {
        private readonly EntityBehaviorJauntParticles behavior;
        private readonly ICoreClientAPI capi;

        public double RenderOrder => 0.55;
        public int RenderRange => 100;


        public string[] APs;

        private readonly Vec3d worldPos = new Vec3d();
        private readonly Matrixf attachmentMatrix = new Matrixf();
        private readonly Matrixf worldMatrix = new Matrixf();
        private readonly Matrixf attachmentWorldMatrix = new Matrixf();

        private readonly Vec3f minVelocity = new Vec3f(-0.03f, -0.02f, -0.03f);
        private readonly Vec3f maxVelocity = new Vec3f( 0.03f,  0.02f,  0.03f);
        private readonly Vec3d minpos = new Vec3d();
        private readonly Vec3d maxpos = new Vec3d();        
        
        private readonly Vec3f leftVel = new Vec3f();
        private readonly Vec3f rightVel = new Vec3f();
        private readonly Vec3d leftSpawnPos = new Vec3d();
        private readonly Vec3d rightSpawnPos = new Vec3d();
        private readonly Vec3f variance = new Vec3f(0.05f, 0.05f, 0.05f);

        private float minUpdateInterval = 0.01f;
        private float maxUpdateInterval = 0.2f;
        private float maxSpeed = 0.5f;
        private float elapsed;
        private double speed;
        private float updateInterval = 0.2f;
        private EntityFlyingAgent flyer;

        bool canFly;
        bool useParticlesRidden;
        bool useParticlesAlone;
        int seaLevel;

        int waterLogCounter;
        int lastX;
        int lastZ;
        int lastWaterBlockY;


        public JauntParticleRenderer(ICoreClientAPI capi, EntityBehaviorJauntParticles behavior)
        {
            this.capi = capi;
            this.behavior = behavior;
        }

        bool configInitialized;
        public void OnRenderFrame(float deltaTime, EnumRenderStage stage)
        {
            if (stage != EnumRenderStage.Opaque) return;

            if (!configInitialized && behavior.configReady)
                {
                    if (behavior.APs.Length != 0)
                    {
                        APs = behavior.APs;
                    }
                    else return;

                    maxSpeed = behavior.maxSpeed;
                    minUpdateInterval = behavior.minUpdateInterval;
                    maxUpdateInterval = behavior.maxUpdateInterval;
                    flyer = behavior.flyer;
                    canFly = behavior.canFly;
                    useParticlesAlone = behavior.useParticlesAlone;
                    useParticlesRidden = behavior.useParticlesRidden;
                    seaLevel = behavior.seaLevel;

                    configInitialized = true;
                }

            if (!canFly) return;
            if(useParticlesRidden && !flyer.Controls.IsFlying)return;
            if(useParticlesAlone && flyer.OnGround)return;

            elapsed += deltaTime;
            if (elapsed < updateInterval) return;
            elapsed = 0;

            var entity = behavior.entity;
            var motion = entity.Pos.Motion;
            speed = Math.Abs(motion.X) + Math.Abs(motion.Z);

            if (speed < 0.05f)
            {
                updateInterval = maxUpdateInterval;
                return;
            }

            float speedFactor = Math.Clamp((float)speed / maxSpeed, 0f, 1f);
  
            updateInterval = maxUpdateInterval + (minUpdateInterval - maxUpdateInterval) * speedFactor;

            CalculateEntityPos();
            if(useParticlesRidden)SpawnWaterSplash();
        //    LogCounter();
        }

        private void CalculateEntityPos()
        {

            var entityAgent = behavior.entity as EntityAgent;
            var EntityPos = entityAgent.Pos;

            worldMatrix.Identity()
                .Translate((float)EntityPos.X, (float)EntityPos.Y, (float)EntityPos.Z)
                .RotateZ(EntityPos.Pitch)
                .RotateY(EntityPos.Yaw + (float)Math.PI / 2)
                .RotateX(entityAgent.sidewaysSwivelAngle);

            var animator = behavior.entity.AnimManager.Animator;
            if (animator == null) return;

            int alpha = Random.Shared.Next(100, 180);
            int color = ColorUtil.ColorFromRgba(220, 240, 255, alpha);


            foreach (var ap in APs)
            {
                CalculateApPos(animator.GetAttachmentPointPose(ap), color);
            }
        }

        private void CalculateApPos(AttachmentPointAndPose ap, int color)
        {
            if (ap == null) return;

            attachmentMatrix.Identity();
            ap.Mul(attachmentMatrix);

            var values = attachmentMatrix.Values;            
            values[14] -= 0.5f; // offset from actual 0 to entity Middle
            attachmentWorldMatrix.Set(worldMatrix.Values).Mul(attachmentMatrix);

            var worldValues = attachmentWorldMatrix.Values;
            worldPos.Set(worldValues[12],worldValues[13],worldValues[14]);

            VisualizeParticles(worldPos,color);	
        }

        private void VisualizeParticles(Vec3d pos, int color)
        {
			double variance = 0.05f;
			minpos.Set(pos.X - variance,pos.Y - variance,pos.Z - variance);
			maxpos.Set(pos.X + variance,pos.Y + variance,pos.Z + variance);
            behavior.entity.World.SpawnParticles(
				2,
				color,
				minpos,
				maxpos,
				minVelocity,
				maxVelocity,
				0.2f,
				0.1f,
				0.25f,
				EnumParticleModel.Quad
			);
        }


public float waterHeightThreshold = 5.0f;

        private int GetWaterLevel()
            {
            var pos = behavior.entity.Pos;

            int x = (int)Math.Floor(pos.X);
            int z = (int)Math.Floor(pos.Z);

            if (x == lastX && z == lastZ)
            {
                return lastWaterBlockY;
            }

        if (lastWaterBlockY == -1 || lastWaterBlockY + 1 == seaLevel)
            {
                if (Math.Abs(x-lastX) < 10 && Math.Abs(z-lastZ) < 10)
                {
                    return lastWaterBlockY;
                }
            }

            int startY = (int)Math.Floor(pos.Y);
            int minY = Math.Max(0, startY - (int)waterHeightThreshold);

            BlockPos bp = new BlockPos(x, startY, z);

            int waterBlockY = -1;

            for (int y = startY; y >= minY; y--)
            {
                bp.Set(x, y, z);

                Block fluid = behavior.entity.World.BlockAccessor.GetBlock(bp, BlockLayersAccess.Fluid);
                if (fluid?.BlockMaterial != EnumBlockMaterial.Water) continue;
                Block above = behavior.entity.World.BlockAccessor.GetBlock(bp.UpCopy(), BlockLayersAccess.Fluid);
                if (above?.BlockMaterial == EnumBlockMaterial.Water) continue;

                waterBlockY = y;
                break;
            }

      //      waterLogCounter++;
            lastWaterBlockY = waterBlockY;
            lastX = x;
            lastZ = z;

            return waterBlockY;
            }


long lastLog;
private void LogWaterCheck()
        {
            
            long now = behavior.entity.World.ElapsedMilliseconds;

            if (now - lastLog > 2000)
            {
                lastLog = now;
                behavior.entity.Api.Logger.Notification("[Jaunt] checked water {0} times in the last 2 seconds. LastWaterY{1} seaLevel{2}",waterLogCounter,lastWaterBlockY,seaLevel);
                waterLogCounter = 0;
            }

        }

        private void SpawnWaterSplash()
        {
            var pos = behavior.entity.Pos;

            int waterBlockY = GetWaterLevel();
        //    LogWaterCheck();

            if (waterBlockY == -1) return;

            float yaw = pos.Yaw;

            int waterDistance = (int)Math.Ceiling(pos.Y - waterBlockY);
            float outwardOffset = GameMath.Clamp(1.0f - waterDistance * 0.25f, 0.1f, 1.0f);
            int particleCount = Math.Clamp(4 - waterDistance, 1, 3);

            double waterY = waterBlockY  + 1.01;
            float outwardPush = 2f;
            float upwardSpeed = 0.08f;

            float leftYaw = yaw - GameMath.PIHALF;
            float rightYaw = yaw + GameMath.PIHALF;

            leftVel.Set( -MathF.Sin(leftYaw) * outwardPush, upwardSpeed, -MathF.Cos(leftYaw) * outwardPush );
            rightVel.Set( -MathF.Sin(rightYaw) * outwardPush, upwardSpeed, -MathF.Cos(rightYaw) * outwardPush );

            leftSpawnPos.Set( pos.X - MathF.Sin(leftYaw) * outwardOffset, waterY, pos.Z - MathF.Cos(leftYaw) * outwardOffset );
            rightSpawnPos.Set( pos.X - MathF.Sin(rightYaw) * outwardOffset, waterY, pos.Z - MathF.Cos(rightYaw) * outwardOffset );

            int color = ColorUtil.ColorFromRgba(255, 230, 200, 180);

            behavior.entity.World.SpawnParticles(
                particleCount, color,
                leftSpawnPos, leftSpawnPos,
                leftVel - variance, leftVel + variance,
                0.1f + outwardOffset, 0.1f, 0.5f,
                EnumParticleModel.Quad
            );

            behavior.entity.World.SpawnParticles(
                particleCount, color,
                rightSpawnPos, rightSpawnPos,
                rightVel - variance, rightVel + variance,
                0.1f + outwardOffset, 0.1f, 0.5f,
                EnumParticleModel.Quad
            );
        }

int logtcount = 0;
int logtimer = 60;

        private void LogCounter()
        {            
            logtcount++;
            if (logtcount > logtimer )
            {
                logtcount = 0;
                behavior.entity.Api.Logger.Notification("[Jaunt] current speed {0}",speed);
            }
        }

         public void Dispose()
        {
        }
    }
}
    
    