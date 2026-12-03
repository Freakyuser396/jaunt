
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
    #region RaycastResult
    public class RaycastResult
    {
        public Vec3d Start { get; } = new Vec3d();
        public Vec3d End { get; } = new Vec3d();
        public Vec3d HitPosition { get; } = new Vec3d();

        public BlockSelection BlockHit { get; set; }
        public EntitySelection EntityHit { get; set; }

        public bool HasHit => BlockHit != null || EntityHit != null;

    }

    #endregion RaycastResult
    #region MountRayRenderer
    public class MountRayRenderer : IRenderer
    {
        private readonly EntityBehaviorRayCasting behavior;
        private readonly ICoreClientAPI capi;

        public double RenderOrder => 0.55;
        public int RenderRange => 100;

        public MountRayRenderer(ICoreClientAPI capi, EntityBehaviorRayCasting behavior)
        {
            this.capi = capi;
            this.behavior = behavior;
        }

        public void OnRenderFrame(float deltaTime, EnumRenderStage stage)
        {
            if (stage != EnumRenderStage.Opaque) return;
            if (!ClientJauntSettings.RayRendering) return;
            if (!behavior.IsRayCastingActive) return;
            if (!behavior.SyncedRayCastToggle && behavior.AiTaskActivatedRayCast) return;
            if (behavior.HasWaypointRay)
            {
                RenderRay(behavior.WaypointRay, false);
            }

            RenderRay(behavior.MainRay);

            foreach (RaycastResult ray in behavior.LeftRays)RenderRay(ray);
            foreach (RaycastResult ray in behavior.RightRays)RenderRay(ray);
            foreach (RaycastResult ray in behavior.ExtraRays)RenderRay(ray);

        }

        private void RenderRay(RaycastResult ray, bool colorchange = true)
        {
            if (ray == null) return;
            int color;
            if (!colorchange)
            {
                color = unchecked((int)0xFFFF00FF); //Magenta
            }
            else if (ray.BlockHit != null)
            {
                color = unchecked((int)0xFF0000FF); //red
            }
            else if (ray.EntityHit != null)
            {
                color = unchecked((int)0xFFFF0000); // blue
            }
            else
            {
                color = unchecked((int)0xFF00FF00); // green
            }

            BlockPos origin = ray.Start.AsBlockPos;

            capi.Render.RenderLine(
                origin,
                (float)(ray.Start.X - origin.X),
                (float)(ray.Start.Y - origin.Y),
                (float)(ray.Start.Z - origin.Z),
                (float)(ray.HitPosition.X - origin.X),
                (float)(ray.HitPosition.Y - origin.Y),
                (float)(ray.HitPosition.Z - origin.Z),
                color
            );
        }

        public void Dispose()
        {
        }
    }
    
    
    #endregion MountRayRenderer
    public enum RayType
    {
        None,
        NearCliffCheck,
        FarCliffCheck,
        LeftCliffCheck,
        RightCliffCheck,
        BackwardsWallCheck,

        LeftForwardCheck,
        RightForwardCheck,
        ForwardBelowCheck,
        ForwardCheck,


        Count
    }
    public class ExtraRayConfig
    {
        public RayType Type { get; set; }
        public float Yaw { get; set; }
        public float Pitch { get; set; }
        public float ForwardOffset { get; set; }
        public float RayLength { get; set; } = 5f;
    }
    #region EBRayCasting
    public static class ClientJauntSettings
    {
        public static bool RayRendering { get; set; } = false;
        public static bool SteeringAssist { get; set; } = true;
    }
    public class EntityBehaviorRayCasting : EntityBehavior
    {

        private EntityBehaviorRideable rideable;
        private EntityBehaviorGait gait;
        private float RayLength = 5f;
        private int SpreadRayCount = 2;
        private float MaxSpreadAngle = 30f;
        private double RayHeight = 1.8;
        private float MainRayPitch = 35f;

        private double raycastTimer;

        public bool IsRayCastingActive { get; private set; }
        public RaycastResult MainRay { get; private set; }
        public List<RaycastResult> LeftRays { get; private set; }
        public List<RaycastResult> RightRays { get; private set; }
        public List<RaycastResult> ExtraRays { get; private set; }
        public List<ExtraRayConfig> ExtraRayConfigs { get; private set; }

        private MountRayRenderer renderer;
        public bool onlyRayCastMounted;
        public bool steerOnBlock;
        public bool AiTaskActivatedRayCast;
        public bool SyncedRayCastToggle
        {
            get => entity?.WatchedAttributes?.GetBool("raycastToggle", false) ?? false;

            set
            {
                var watchedAttributes = entity?.WatchedAttributes;
                if (watchedAttributes == null) return;

                watchedAttributes.SetBool("raycastToggle", value);
                watchedAttributes.MarkPathDirty("raycastToggle");
            }
        }
        
        private double MinRaycastInterval = 0.05;
        private double MaxRaycastInterval = 0.2;

        private double MaxMountSpeed = 0.26;
        private double CurrentRaycastInterval = 0.2;

        public bool ObstacleAhead { get; private set; }
        public bool ObstacleLeft { get; private set; }
        public bool ObstacleRight { get; private set; }
        public bool ObstacleAbove { get; private set; }
        public bool ObstacleBelow { get; private set; }
        private bool mountStateInitialized;

        private RaycastResult[] raysByType = new RaycastResult[(int)RayType.Count];
        public RaycastResult WaypointRay { get; private set; } = new RaycastResult();
        public bool HasWaypointRay { get; private set; }

        public string RayCastIconTexture { get; } = "jaunt:textures/hud/raycast.svg";
        public string PathFollowIconTexture { get; } = "jaunt:textures/hud/pathfollow.svg";

        public EntityBehaviorRayCasting(Entity entity) : base(entity)
        {
            MainRay = new RaycastResult();
            LeftRays = new List<RaycastResult>();
            RightRays = new List<RaycastResult>();
            ExtraRays = new List<RaycastResult>();
            ExtraRayConfigs = new List<ExtraRayConfig>();
        }
        public bool RayCastPlayerToggle { get; private set; } = true;
        public bool PathFollowPlayerToggle { get; private set; } = false;

        public void ToggleRaycasting()
        {
            RayCastPlayerToggle = !RayCastPlayerToggle;

            if (!RayCastPlayerToggle)
            {
                IsRayCastingActive = false;
                ResetMovement();
            }
        }          

        private EnumBlockMaterial pathFollowMaterial;
        private bool hasPathFollowMaterial;

        public void TogglePathFollow()
        {
            PathFollowPlayerToggle = !PathFollowPlayerToggle;

            if (PathFollowPlayerToggle)
            {
                RaycastResult nearRay = GetRay(RayType.NearCliffCheck);
                if (nearRay?.BlockHit != null)
                {
                    pathFollowMaterial = NormalizeMaterial(nearRay.BlockHit.Block.BlockMaterial);
                    hasPathFollowMaterial = true;
                }
                else
                {
                    hasPathFollowMaterial = false;
                }
            }
            else if (!PathFollowPlayerToggle)
            {
                isSteeringLeft = false;
                isSteeringRight = false;
                turnDueToGround = false;
            }
        }
        #region Initialize
        public override void Initialize(EntityProperties properties, JsonObject attributes)
        {
            onlyRayCastMounted = attributes["onlyRayCastMounted"].AsBool(true);
            steerOnBlock = attributes["steerOnBlock"].AsBool(true);
            AiTaskActivatedRayCast = attributes["AiTaskActivatedRayCast"].AsBool(false);
            RayLength = attributes["RayLength"].AsFloat(5f);
            SpreadRayCount = attributes["SpreadRayCount"].AsInt(2);
            MaxSpreadAngle = attributes["MaxSpreadAngle"].AsFloat(30f);
            MainRayPitch = attributes["MainRayPitch"].AsFloat(35f);
            RayHeight = attributes["RayHeight"].AsDouble(1);
            collisionSound = AssetLocation.Create(attributes["collisionSound"].AsString("game:sounds/creature/hooved/generic/sniff"));

            base.Initialize(properties, attributes);

            rideable = entity.GetBehavior<EntityBehaviorRideable>();
            gait = entity.GetBehavior<EntityBehaviorGait>();

            ExtraRayConfigs.Clear();
            ExtraRays.Clear();

            JsonObject[] extraRayConfigs = attributes["ExtraRays"]?.AsArray();

            Array.Clear(raysByType, 0, raysByType.Length);

            if (extraRayConfigs != null)
            {
                foreach (JsonObject config in extraRayConfigs)
                {
                    RayType type = Enum.TryParse(config["Type"].AsString("None"),true,out RayType parsedType) ? parsedType : RayType.None;

                    ExtraRayConfigs.Add(new ExtraRayConfig
                    {
                        Type = type,
                        Yaw = config["Yaw"].AsFloat(0),
                        Pitch = config["Pitch"].AsFloat(0),
                        ForwardOffset = config["ForwardOffset"].AsFloat(0),
                        RayLength = config["RayLength"].AsFloat(5)
                    });

                    RaycastResult ray = new RaycastResult();
                    ExtraRays.Add(ray);

                    if (type != RayType.None && type != RayType.Count)
                    {
                        raysByType[(int)type] = ray;
                    }
                }
            }

            LeftRays.Clear();
            RightRays.Clear();

            for (int i = 0; i < SpreadRayCount; i++)
            {
                LeftRays.Add(new RaycastResult());
                RightRays.Add(new RaycastResult());
            }

            if (entity.Api is not ICoreClientAPI capi) return;

            renderer = new MountRayRenderer(capi, this);
            capi.Event.RegisterRenderer(renderer, EnumRenderStage.Opaque);
        }

        #endregion Initialize

        private bool RayIsClear(RayType type)
        {
            RaycastResult ray = GetRay(type);
            return ray != null && ray.BlockHit == null;
        }
        private RaycastResult GetRay(RayType type)
        {
            return raysByType[(int)type];
        }

        public bool ShouldRayCast
        {
            get
            {   if (!RayCastPlayerToggle) return false;

                if (onlyRayCastMounted)
                {
                    if (!ClientJauntSettings.SteeringAssist) return false;

                    bool mounted = rideable?.AnyMounted() == true;
                    if (entity.World.Side == EnumAppSide.Server && SyncedRayCastToggle != mounted)
                    {
                        SyncedRayCastToggle = mounted;
                    }
                    if (!mounted) return false;
                    
                }          
                
                if (AiTaskActivatedRayCast)
                {
                    if (entity is not EntityFlyingAgent flyingAgent) return false;
                    if (!SyncedRayCastToggle) return false;
                }

                return true;
            }
        }

#region OnGameTick
        public override void OnGameTick(float deltaTime)
        {
            collisionSoundTimer = Math.Max(0, collisionSoundTimer - deltaTime);

            if (!mountStateInitialized && onlyRayCastMounted && entity.World.Side == EnumAppSide.Server)
            {
                if (rideable != null)
                {
                    mountStateInitialized = true;
                    SyncedRayCastToggle = rideable.AnyMounted();
                }
            }

            if (!entity.Alive)
            {
                IsRayCastingActive = false;
                return;
            }
                UpdateRaycastInterval();

                raycastTimer += deltaTime;

                if (raycastTimer >= CurrentRaycastInterval)
                {
                    raycastTimer = 0;

                if (!ShouldRayCast)
                {
                    IsRayCastingActive = false;
                    return;
                }

                IsRayCastingActive = true;

                if (entity.World.Side == EnumAppSide.Client)
                {
                    var attrs = entity.WatchedAttributes;

                    double x = attrs.GetDouble(WaypointAttribute + "X");
                    double y = attrs.GetDouble(WaypointAttribute + "Y");
                    double z = attrs.GetDouble(WaypointAttribute + "Z");

                    if (attrs.HasAttribute(WaypointAttribute + "X"))
                    {
                        SetWaypointRay(new Vec3d(x, y, z));
                    }
                }


                float yaw = entity.Pos.Yaw;

                CalculateRay(MainRay, yaw, MainRayPitch * GameMath.DEG2RAD);

                for (int i = 0; i < ExtraRays.Count; i++)
                {
                    ExtraRayConfig config = ExtraRayConfigs[i];

                    CalculateRay(
                        ExtraRays[i],
                        yaw + config.Yaw * GameMath.DEG2RAD,
                        config.Pitch * GameMath.DEG2RAD,
                        config.ForwardOffset,
                        config.RayLength,
                        true
                    );
                }

                if (steerOnBlock)
                {
                    for (int i = 0; i < SpreadRayCount; i++)
                    {
                        float angleOffset = MaxSpreadAngle * (i + 1) / SpreadRayCount;

                        CalculateRay(LeftRays[i], yaw + angleOffset * GameMath.DEG2RAD, 10 * GameMath.DEG2RAD);
                        CalculateRay(RightRays[i], yaw - angleOffset * GameMath.DEG2RAD, 10 * GameMath.DEG2RAD);
                    }
                }
            }

            if (IsRayCastingActive && steerOnBlock) EvaluateRiddenMovement();
            if (IsRayCastingActive && AiTaskActivatedRayCast) EvaluateFlightMovement();

        }

        private void UpdateRaycastInterval()
        {
            double movespeed = entity.Pos.Motion.HorLength();
            if (movespeed > 0.001)
            {
                double speedFactor = GameMath.Clamp(movespeed / MaxMountSpeed,0.0,1.0); 
                CurrentRaycastInterval =MaxRaycastInterval - (MaxRaycastInterval - MinRaycastInterval) * speedFactor;  
            }
            else CurrentRaycastInterval = 1;
        }
#endregion OnGameTick
#region CalculateRay

        private readonly Vec3d traceStart = new Vec3d();
        private readonly Vec3d traceEnd = new Vec3d();
        private void CalculateRay(RaycastResult ray, float angle, float pitch = 0, float forwardOffset = 0, float rayLength = -1, bool entityDetection = true)
        {
            if (rayLength < 0) rayLength = RayLength;

            double dirX = Math.Sin(angle) * Math.Cos(pitch);
            double dirZ = Math.Cos(angle) * Math.Cos(pitch);
            double dirY = Math.Sin(pitch);     

            ray.Start.Set(
                entity.Pos.X + Math.Sin(angle) * forwardOffset,
                entity.Pos.Y + RayHeight,
                entity.Pos.Z + Math.Cos(angle) * forwardOffset
            );
            ray.End.Set(
                ray.Start.X + dirX * rayLength, 
                ray.Start.Y + dirY * rayLength, 
                ray.Start.Z + dirZ * rayLength
            );

            BlockSelection blockSelection = null;
            EntitySelection entitySelection = null;
 
            traceStart.Set(ray.Start);
            traceEnd.Set(ray.End);

            entity.Api.World.RayTraceForSelection(traceStart,traceEnd,ref blockSelection,ref entitySelection,null, target => target.EntityId != entity.EntityId && target is not EntityPlayer);

            ray.BlockHit = blockSelection;
            ray.EntityHit = entitySelection;

            if (blockSelection != null)
            {
                ray.HitPosition.Set(blockSelection.FullPosition);
            }
            else if(entitySelection != null)
            {
                ray.HitPosition.Set(entitySelection.Position + entitySelection.HitPosition);
            }
            else
            {
                ray.HitPosition.Set(ray.End);
            }
        }
        private const string WaypointAttribute = "jauntWaypoint";

        public void UpdateWaypointRay(Vec3d target)
        {
            if (target == null) return;

            if (entity.World.Side == EnumAppSide.Server)
            {
                entity.WatchedAttributes.SetDouble(WaypointAttribute + "X", target.X);
                entity.WatchedAttributes.SetDouble(WaypointAttribute + "Y", target.Y);
                entity.WatchedAttributes.SetDouble(WaypointAttribute + "Z", target.Z);

                entity.WatchedAttributes.MarkPathDirty(WaypointAttribute);
            }

            SetWaypointRay(target);
        }

        private void SetWaypointRay(Vec3d target)
        {
            WaypointRay.Start.Set(entity.Pos);
            WaypointRay.End.Set(target);

            WaypointRay.HitPosition.Set(WaypointRay.End);

            WaypointRay.BlockHit = null;
            WaypointRay.EntityHit = null;

            HasWaypointRay = true;
        }
        public void ClearWaypointRay()
        {
            HasWaypointRay = false;

            WaypointRay.BlockHit = null;
            WaypointRay.EntityHit = null;

            WaypointRay.Start.Set(0, 0, 0);
            WaypointRay.End.Set(0, 0, 0);
            WaypointRay.HitPosition.Set(0, 0, 0);
        }

#endregion CalculateRay
#region  Steering/Stopping
        private bool isSteeringLeft;
        private bool isSteeringRight;        
        private bool isSlowingDown;
        private void EvaluateRiddenMovement()
        {
            if (rideable == null) return;
            if (gait == null) return;

            EntityPlayer player = rideable.Controller as EntityPlayer;
            IClientPlayer clientPlayer = player?.Player as IClientPlayer;

            bool centerBlocked = MainRay.BlockHit != null;
            bool innerLeftBlocked = LeftRays[0].HasHit;
            bool outerLeftBlocked = LeftRays[1].HasHit;
            bool innerRightBlocked = RightRays[0].HasHit;
            bool outerRightBlocked = RightRays[1].HasHit;

            bool leftBlocked = innerLeftBlocked && outerLeftBlocked;
            bool rightBlocked = innerRightBlocked && outerRightBlocked;

            bool CliffNear = RayIsClear(RayType.NearCliffCheck);
            bool CliffFar = RayIsClear(RayType.FarCliffCheck);
            bool CliffLeft = RayIsClear(RayType.LeftCliffCheck);
            bool CliffRight = RayIsClear(RayType.RightCliffCheck);
            bool ForwardClear = RayIsClear(RayType.ForwardCheck);

            bool CliffAhead = CliffNear && CliffFar;
            bool GroundAround = !CliffNear && !CliffFar && !CliffRight && !CliffLeft;

            RaycastResult rearRay = GetRay(RayType.BackwardsWallCheck);
            bool rearBlocked = rearRay?.HasHit == true;

            bool frontFree = !centerBlocked && !leftBlocked && !rightBlocked;


            bool rearBlockedE = false;
            if (rearBlocked)
            {
                if (rearRay.EntityHit != null) rearBlockedE = true;
            }

            if (!isSlowingDown && ForwardClear)
            {
                if (frontFree && CliffAhead && !gait.IsIdle)
                {
                    isSlowingDown = true;
                }
                else if (rearBlocked)
                {                                 
                    if (rearBlockedE && gait.IsIdle)
                    {
                        var Domain = rearRay.EntityHit.Entity.Code.Domain;
                        if (Domain == "equusdestrier")
                        {
                            PlayCollisionSound(16,0.75f,"smallkick");
                        }
                        else
                        {
                            PlayCollisionSound(16,0.75f,"largekick"); 
                        }
                    }
                    else if (!rearBlockedE && gait.CurrentGait.Backwards)
                    {
                        isSlowingDown = true;
                    }
                }
            }        

            if (!isSteeringLeft && !isSteeringRight)
            {
                double leftDistance = entity.Pos.XYZ.SquareDistanceTo(LeftRays[0].HitPosition) + entity.Pos.XYZ.SquareDistanceTo(LeftRays[1].HitPosition);
                double rightDistance = entity.Pos.XYZ.SquareDistanceTo(RightRays[0].HitPosition) + entity.Pos.XYZ.SquareDistanceTo(RightRays[1].HitPosition);

                if (leftBlocked ^ rightBlocked)
                {
                    if (leftDistance < rightDistance) isSteeringRight = true;
                    else isSteeringLeft = true;
                    
                }
                else if (LeftRays[0].EntityHit != null || RightRays[0].EntityHit != null || LeftRays[1].EntityHit != null || RightRays[1].EntityHit != null)
                {                     
                    PlayCollisionSound(8,0.5f);
                }
            }   

            if (PathFollowPlayerToggle && GroundAround && (!isSteeringLeft && !isSteeringRight || turnDueToGround))
            {
                EvaluateGroundMaterial();
            }

            if (!isSteeringLeft && !isSteeringRight)
            {
                if (CliffLeft && !CliffRight && (CliffNear || CliffFar)) isSteeringRight = true;
                else if (!CliffLeft && CliffRight && (CliffNear || CliffFar)) isSteeringLeft = true;
            } 

            if (!isSteeringLeft && !isSteeringRight && centerBlocked && !ForwardClear)
            {
                double leftDistance = entity.Pos.XYZ.SquareDistanceTo(LeftRays[0].HitPosition) + entity.Pos.XYZ.SquareDistanceTo(LeftRays[1].HitPosition);
                double rightDistance = entity.Pos.XYZ.SquareDistanceTo(RightRays[0].HitPosition) + entity.Pos.XYZ.SquareDistanceTo(RightRays[1].HitPosition);

                if (innerLeftBlocked || outerLeftBlocked || innerRightBlocked || outerRightBlocked)
                {
                    if (leftDistance < rightDistance) isSteeringRight = true;
                    else isSteeringLeft = true;
                }
                else
                {
                    if (clientPlayer != null && clientPlayer?.CameraMode == EnumCameraMode.FirstPerson)
                    {
                        var left = PlayerLookingLeft();
                        if (left) isSteeringLeft = true;
                        else isSteeringRight = true;
                    }
                    else if (entity.World.Rand.NextDouble() > 0.5) isSteeringLeft = true;
                    else isSteeringRight = true;
                    
                }
            }

            if (player != null)
            {
                bool PressingForward = rideable.ControllingControls.Forward;
                bool PressingBackward = rideable.ControllingControls.Backward;
                bool PressingLeft = rideable.ControllingControls.Left;
                bool PressingRight = rideable.ControllingControls.Right;

                if (PressingLeft || PressingRight)
                {
                    isSteeringLeft = false;
                    isSteeringRight = false;
                }     

                if (PressingForward || PressingBackward || !entity.OnGround)
                {
                    isSlowingDown = false;
                }
            }

            if (isSlowingDown)
            {
                if (!CliffAhead && !rearBlocked)
                {
                    isSlowingDown = false;
                }
                else if (!gait.IsIdle && !gait.CurrentGait.Backwards)
                {       
                    if (gait.FallbackGait != null)
                    {
                        gait.CurrentGait = gait.FallbackGait;                        
                        PlayCollisionSound(16,0.75f);
                    }
                    else
                    {
                        gait.SetIdle();
                        isSlowingDown = false;
                        PlayCollisionSound(32,1f);
                    }
                }                
                else if (gait.CurrentGait.Backwards && rearBlocked)
                {       
                    gait.SetIdle();
                    isSlowingDown = false;
                    PlayCollisionSound(32,1f);
                }
            }

            if (gait.IsIdle) return;

            if (isSteeringRight)
            {
                if (!innerLeftBlocked && !centerBlocked && !innerRightBlocked && !CliffLeft && !turnDueToGround)
                {
                    isSteeringRight = false;
                }
                else
                {
                double leftDistance = entity.Pos.XYZ.SquareDistanceTo(LeftRays[1].HitPosition);
                double rightDistance = entity.Pos.XYZ.SquareDistanceTo(RightRays[1].HitPosition);
                entity.Pos.Yaw -= 0.01f * gait.GetYawMultiplier() * 2;                    
                if (leftDistance > rightDistance && !leftBlocked && rightBlocked && !turnDueToGround)
                {
                    isSteeringRight = false;
                    isSteeringLeft = true;
                }
                }
            }

            if (isSteeringLeft) 
            {

                if (!innerLeftBlocked && !centerBlocked && !innerRightBlocked && !CliffRight && !turnDueToGround)
                {
                    isSteeringLeft = false;
                }
                else
                {
                    double leftDistance = entity.Pos.XYZ.SquareDistanceTo(LeftRays[1].HitPosition);
                    double rightDistance = entity.Pos.XYZ.SquareDistanceTo(RightRays[1].HitPosition);
                    entity.Pos.Yaw += 0.01f * gait.GetYawMultiplier() * 2;
                    if (leftDistance < rightDistance && leftBlocked && !rightBlocked && !turnDueToGround)
                    {
                        isSteeringRight = true;
                        isSteeringLeft = false;
                    }
                }
            }

        }

        bool turnDueToGround;
        int pathlosttimer;

        void EvaluateGroundMaterial()
        {
            if (!hasPathFollowMaterial) return;

            EnumBlockMaterial referenceMaterial = pathFollowMaterial;
            EnumBlockMaterial forward = NormalizeMaterial(GetRay(RayType.FarCliffCheck).BlockHit.Block.BlockMaterial);
            EnumBlockMaterial forwardNear = NormalizeMaterial(GetRay(RayType.NearCliffCheck).BlockHit.Block.BlockMaterial);

            bool PathForwardFar = forward == referenceMaterial;
            bool PathForwardNear = forwardNear == referenceMaterial;
            bool clearPath =  PathForwardFar && PathForwardNear;

            if (!PathForwardFar)
            {
            EnumBlockMaterial left = NormalizeMaterial(GetRay(RayType.LeftCliffCheck).BlockHit.Block.BlockMaterial);
            EnumBlockMaterial right = NormalizeMaterial(GetRay(RayType.RightCliffCheck).BlockHit.Block.BlockMaterial);
            bool PathLeft = left == referenceMaterial;
            bool PathRight = right == referenceMaterial;

            bool PathLost = !PathForwardFar && !PathForwardNear && !PathLeft && !PathRight;

            if (PathLeft && !PathRight) 
            {
                pathlosttimer = 0;
                isSteeringLeft = true;
                isSteeringRight = false;
                turnDueToGround = true;
            }
            else if (PathRight && !PathLeft) 
            {
                pathlosttimer = 0;
                isSteeringRight = true;
                isSteeringLeft = false;
                turnDueToGround = true;
            }
            else if (PathLost)
            {
                pathlosttimer++;

                if (PathLost && pathlosttimer > 20)
                {   
                    pathlosttimer = 0;
                    PathFollowPlayerToggle = false;
                    ResetMovement();
                    hasPathFollowMaterial = false;

                    gait?.SetIdle();           
                    PlayCollisionSound(16,1f); 
                }
                return;
            }

            }            
            else if (clearPath && (isSteeringLeft || isSteeringRight) && turnDueToGround) // STOPPED STEERING DUE TO GROUND
            {
            ResetSteering();
            }
            
        }

        private void ResetMovement()
        {
            isSlowingDown = false;
            ResetSteering();
        }
        private void ResetSteering()
        {
            isSteeringLeft = false;
            isSteeringRight = false;
            turnDueToGround = false;
        }

    private EnumBlockMaterial NormalizeMaterial(EnumBlockMaterial material)
        {
            if (material == EnumBlockMaterial.Plant || material == EnumBlockMaterial.Soil)
            return EnumBlockMaterial.Soil;
            else return material;
        }
        private bool PlayerLookingLeft()
        {
            EntityPlayer player = rideable?.Controller as EntityPlayer;
            if (player == null) return false;

            Vec3f view = player.Pos.GetViewVector();

            IClientPlayer ICplayer = rideable?.Controller as IClientPlayer;

            float yaw = ICplayer.CameraYaw;

            float playerYaw = (float)Math.Atan2(view.X, view.Z);
            float diff = GameMath.Mod(playerYaw - entity.Pos.Yaw + GameMath.PI, GameMath.TWOPI) - GameMath.PI;

            return diff > 0;
        }

        private void EvaluateFlightMovement()
        {
            if (!entity.OnGround && (entity.Pos.Motion.X != 0 || entity.Pos.Motion.Z != 0))
            {
                ObstacleAbove = MainRay.BlockHit != null;
                ObstacleBelow = !RayIsClear(RayType.ForwardBelowCheck);
                ObstacleAhead = !RayIsClear(RayType.ForwardCheck);
                ObstacleLeft = !RayIsClear(RayType.LeftForwardCheck);
                ObstacleRight = !RayIsClear(RayType.RightForwardCheck);
            }
        }



#endregion  Steering/Stopping
#region  Sounds/Animations
        private AssetLocation collisionSound;
        private double collisionSoundTimer;
        private const double CollisionSoundCooldown = 1;
        private void PlayCollisionSound(float range = 16,float volume = 1, string anim = "none")
        {
            if (collisionSoundTimer > 0) return;
            if (anim != "none"){entity.AnimManager.StartAnimation(anim); }
            if (entity.World.Side == EnumAppSide.Server) return;
            entity.World.PlaySoundAt(collisionSound,entity.Pos.X,entity.Pos.Y,entity.Pos.Z,null,false,range,volume);
            collisionSoundTimer = CollisionSoundCooldown;
        }

#endregion  Sounds/Animations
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

        public override string PropertyName() => "jaunt:raycasting";
    }

    #endregion EntityBehaviorRayCasting
}
