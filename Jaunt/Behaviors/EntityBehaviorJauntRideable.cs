using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using Vintagestory;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Config;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Util;
using Vintagestory.Client.NoObf;
using Vintagestory.GameContent;

namespace Jaunt.Behaviors
{
    public class EntityBehaviorJauntRideable : EntityBehaviorRideable
    {
        #region Properties
        public bool CanFlyRidden => RideableGaitOrder.ContainsKey(EnumHabitat.Air);

        protected long onGroundSinceMs;
        long JauntlastJumpMs;

        protected static JauntModSystem ModSystem => JauntModSystem.Instance;
        protected static string AttributeKey => $"{ModSystem.ModId}:rideable";
        bool smoothTurning;
        bool smoothTurningOnGround;
        bool smoothTurningInFlight;
        double yawMultiplierEffectiveness;
        double baseAcceleration;
        private double smoothedYawDelta;
        
        int landingheight;
        string landAnimation;
        bool customJump = true;
        bool variableJump = true;
        double jumpStrength;
        private bool pendingCustomJump;
        double jumpCharge;
        double lastJumpCharge;
        double maxCharge;
        float baseJumpAnimSpeed;
        float currentJumpSpeed;
        float maxJumpAnimSlowdown;
        float baseJumpCooldown;
        float JumpCooldownModifier;

        #endregion Properties

        #region Initialization

        public EntityBehaviorJauntRideable(Entity entity) : base(entity)
        {
            onGroundSinceMs = entity.World.ElapsedMilliseconds;
        }

        protected override IMountableSeat CreateSeat(string seatId, SeatConfig config)
        {
            var seat = new EntityRideableSeat(this, seatId, config);
            seat.controls.OnAction = (EnumEntityAction action, bool on, ref EnumHandling handled) => OnJauntControls(seat, action, on, ref handled);
            return seat;
        }

        public void OnJauntControls(EntityRideableSeat seat, EnumEntityAction action, bool on, ref EnumHandling handled)
        {
            // This is only called server side, don't try and map sneak/jump controls here

            if (action == EnumEntityAction.Sneak && on && (entity.OnGround || entity.Swimming || eagent.MountedOn != null))
            {
                if (entity.World.ElapsedMilliseconds - onGroundSinceMs > 500)
                {
                    (seat.Passenger as EntityAgent)?.TryUnmount();
                    seat.controls.StopAllMovement();
                }
            }

            return;
        }


        public override void Initialize(EntityProperties properties, JsonObject attributes)
        {
            smoothTurning = attributes["SmoothTurning"].AsBool(true);
            smoothTurningOnGround = attributes["smoothTurningConfig"]["onGround"].AsBool(false);
            smoothTurningInFlight = attributes["smoothTurningConfig"]["inFlight"].AsBool(true);
            baseAcceleration = attributes["smoothTurningConfig"]["baseAcceleration"].AsDouble(0.1f);
            yawMultiplierEffectiveness = attributes["smoothTurningConfig"]["yawMultiplierEffectiveness"].AsDouble(5f);

            customJump = attributes["JumpConfig"]["customJump"].AsBool(false);
            jumpStrength = attributes["JumpConfig"]["jumpStrength"].AsDouble(0.12f);
            variableJump = attributes["JumpConfig"]["variableJump"].AsBool(true);
            maxCharge = attributes["JumpConfig"]["maxCharge"].AsDouble(300);
            baseJumpAnimSpeed = attributes["JumpConfig"]["baseJumpAnimSpeed"].AsFloat(1.4f);
            maxJumpAnimSlowdown = attributes["JumpConfig"]["maxJumpAnimSlowdown"].AsFloat(50f) / 100;
            baseJumpCooldown = attributes["JumpConfig"]["baseJumpCooldown"].AsFloat(1000f);
            JumpCooldownModifier = attributes["JumpConfig"]["JumpCooldownModifier"].AsFloat(1f);

            landingheight = attributes["landingheight"].AsInt(2);
            landAnimation = attributes["landinganimation"].AsString("none");

            base.Initialize(properties, attributes);
        }

        #endregion Initialization

        #region Motion Systems

        // Returns true if on a hold control scheme, you need to be holding down the sprint key to stay at this gait
        protected override bool IsSprinting()
        {
            return false;
        }

        public void AirToGround()
        {
            entity.Pos.Roll = 0;
            eagent.Controls.IsFlying = false;
            eagent.Controls.Down = eagent.Controls.Up = false;
            onGroundSinceMs = entity.World.ElapsedMilliseconds;


            entity.Api.Logger.Notification($"[Jaunt] " + entity.EntityId + " Air To Ground Called");
        }

        public override double SeatsToMotion(float dt)
        {
            JauntGaitMeta currentJauntGait = ebg.CurrentGait as JauntGaitMeta;
            double angularMotion = base.SeatsToMotion(dt);

            foreach (var seat in Seats)
            {
                if (Controller != seat.Passenger) continue;

                #region Check if passenger controls mount
                var controls = seat.Controls;

                if (RemainingSaddleBreaks > 0)
                {
                    return angularMotion; // Handled by superclass
                }

                // Use reflection because we can't invoke a superclass's event from a subclass otehrwise
                var canRideField = typeof(EntityBehaviorRideable).GetField("CanRide", BindingFlags.NonPublic | BindingFlags.Instance);
                CanRideDelegate canRideEvent = (CanRideDelegate)canRideField.GetValue(this);
                if (canRideEvent != null && (controls.Jump || controls.TriesToMove))
                {
                    foreach (var dele in canRideEvent.GetInvocationList().Cast<CanRideDelegate>())
                    {
                        if (!dele(seat, out string? errMsg))
                        {
                            return angularMotion; // Handled by superclass
                        }
                    }
                }

                #endregion

                #region Jump Control

                jumpNow = false;
                if (controls.Jump)
                {
                    if ((entity.OnGround || coyoteTimer > 0) 
                    && ((entity.World.ElapsedMilliseconds - JauntlastJumpMs > baseJumpCooldown + (lastJumpCharge * JumpCooldownModifier)) 
                    || smoothTurningOnGround))
                    {   
                        /*
                        if (entity.AnimManager.GetAnimationState("jump").CurrentFrame > 10 && entity.OnGround && entity.World.Side == EnumAppSide.Client)
                        {
                            entity.AnimManager.ResetAnimation("jump"); 
                            entity.AnimManager.AnimationsDirty = true;
                            entity.Api.Logger.Debug("Jump Anim Reset");
                        }           
*/
                        jumpCharge = 0;
                        long now = entity.World.ElapsedMilliseconds;
                        JauntlastJumpMs = now;
                        lastJumpMs = now;
                        currentJumpSpeed = baseJumpAnimSpeed;
                        jumpNow = true; 
                        
                    }
                    else if (CanFlyRidden && coyoteTimer < -0.15) // Re-use coyoteTimer as a free jump timer
                    {
                        eagent.Controls.IsFlying = true;
                    }
                    else if (!entity.OnGround && variableJump)
                    {    
                        long timesincejump = entity.World.ElapsedMilliseconds - JauntlastJumpMs;   
                        jumpCharge = timesincejump;
                        if (jumpCharge > maxCharge){jumpCharge = maxCharge;}
                    }
                }
                else jumpCharge = 0;

                #endregion Jump Control

                #region Flight Ascension/Descension Control

                if (eagent.Controls.IsFlying && ebg is EntityBehaviorJauntGait ebjg)
                {
                    eagent.Controls.Down = controls.Sneak && !controls.Jump && entity.Pos.Y > 0;
                    eagent.Controls.Up = controls.Jump && !controls.Sneak && entity.Pos.Y < entity.World.BlockAccessor.MapSizeY - 1;

                //    JauntGaitMeta currentJauntGait = ebg.CurrentGait as JauntGaitMeta;
                    float verticalMoveSpeed = Math.Min(0.2f, dt) * controls.MovespeedMultiplier / 2;
                    ebjg.VerticalSpeed = verticalMoveSpeed * (eagent.Controls.Up ? currentJauntGait?.AscendSpeed ?? 1 : eagent.Controls.Down ? -(currentJauntGait?.DescendSpeed ?? 5) : 0);
                    var tryAnim = eagent.AnimManager.TryStartAnimation;
                    var bA = entity.World.BlockAccessor;
                    if (eagent.Controls.Down)
                    {
                        if (currentJauntGait.Code == "hover" && landAnimation != "none")
                        {
                        bool airBelowHigh = bA.GetBlock(entity.Pos.AsBlockPos.DownCopy(landingheight)).Code == "air";
                        if (!airBelowHigh)
                        {
                        AirToGround();
                        tryAnim(landingAnimation(landAnimation,1,false));
                        }   
                        else
                            {                        
                            bool airBelowLow = bA.GetBlock(entity.Pos.AsBlockPos.DownCopy(landingheight/2)).Code == "air";
                            if (!airBelowLow) 
                            {
                            AirToGround();
                            tryAnim(landingAnimation(landAnimation,2,false));
                            }   
                            else
                            {                        
                            bool airBelow = bA.GetBlockBelow(entity.Pos.AsBlockPos).Code == "air";
                            if (!airBelow)
                                {   
                                AirToGround();
                                tryAnim(landingAnimation(landAnimation,3,false));
                                }
                            }
                            }
                        } 
                        else
                            {                        
                            bool airBelow = bA.GetBlockBelow(entity.Pos.AsBlockPos).Code == "air";
                            if (!airBelow) AirToGround();
                            }
                            
                    }
                }

                #endregion Flight Control
            }

            return angularMotion;
        }

    AnimationMetaData landingAnimation(string Name, float animSpeed, bool suppDefault)
        {
            var anim = entity.Properties.Client.Animations.FirstOrDefault(a => a.Code == Name);
            if (anim == null)
            {
                return null;
            }

            var result = anim.Clone();
            result.AnimationSpeed = animSpeed;
            result.SupressDefaultAnimation = suppDefault;
            return result;
        }

        public void OnGaitChangedForEnvironment()
        {
            BehaviorGait_OnGaitChangedForEnvironment();
        }

        protected override void UpdateRidingState()
        {
            bool wasJumping = jumpNow;
            base.UpdateRidingState();
            if (wasJumping && customJump)
            {
                pendingCustomJump = true;
            }
        }

          override protected void UpdateAngleAndMotion(float dt)
        {
            // Ignore lag spikes
            dt = Math.Min(0.5f, dt);
        bool IsFlying = eagent.Controls.IsFlying;

        if (smoothTurning && ((IsFlying && smoothTurningInFlight) || (!IsFlying && smoothTurningOnGround)))
            {
            double target = SeatsToMotion(GlobalConstants.PhysicsFrameTime);
            float yawMultiplier = eagent.GetBehavior<EntityBehaviorGait>().CurrentGait.YawMultiplier;

            double response = baseAcceleration + ( yawMultiplier * yawMultiplierEffectiveness);

            smoothedYawDelta += (target - smoothedYawDelta) * response * dt;
            float yawStep = (float)(smoothedYawDelta * dt * 30f);

            entity.Pos.Yaw += yawStep;
            entity.Pos.Yaw %= GameMath.TWOPI;
            ebg.AngularVelocity = yawStep;
            }
            else
            {
                base.UpdateAngleAndMotion(dt);
            }

            if (pendingCustomJump)
            {
                entity.Pos.Motion.Y = jumpStrength;
                pendingCustomJump = false;
            }
            else if (jumpCharge != 0 && variableJump)
            {
           // entity.Api.Logger.Debug("PosMotionY: " + entity.Pos.Motion.Y.ToString("0.000") + " | jumpCharge: " + jumpCharge.ToString("0.000"));

                if (jumpCharge < maxCharge && entity.World.Side == EnumAppSide.Client)
                {
                    lastJumpCharge = jumpCharge;
                    entity.Pos.Motion.Y = (1 - jumpCharge / (maxCharge * 4)) * jumpStrength;      

                    if (entity.AnimManager.ActiveAnimationsByAnimCode.TryGetValue("jump", out AnimationMetaData animMeta))
                    {
                        float progress = (float)jumpCharge / (float)maxCharge;
                        currentJumpSpeed = baseJumpAnimSpeed * (1f - (progress * maxJumpAnimSlowdown));
                        animMeta.AnimationSpeed = currentJumpSpeed;
                        entity.Api.Logger.Debug("current Jump Anim Speed: " + currentJumpSpeed);
                    }
                }
            }
        }

        #endregion Motion Systems

        #region Utility Methods

        public override void GetInfoText(StringBuilder infotext)
        {
            if (RemainingSaddleBreaks > 0)
            {
                infotext.AppendLine(Lang.Get("jaunt:infotext-saddlebreaks-remaining", RemainingSaddleBreaks));
                if (entity.World.Calendar.TotalDays - LastSaddleBreakTotalDays > saddleBreakDayInterval)
                { 
                    infotext.AppendLine(Lang.Get("jaunt:infotext-saddlebreak-ready")); 
                }
                else
                {
                    if ((saddleBreakDayInterval - (entity.World.Calendar.TotalDays - LastSaddleBreakTotalDays)) >= 1)
                    {
                        infotext.AppendLine(Lang.Get("jaunt:infotext-saddlebreak-cooldown-days", Math.Round(saddleBreakDayInterval - (entity.World.Calendar.TotalDays - LastSaddleBreakTotalDays), 1)));
                    }
                    else
                    {
                        infotext.AppendLine(Lang.Get("jaunt:infotext-saddlebreak-cooldown-hours", Math.Round(24 * (saddleBreakDayInterval - (entity.World.Calendar.TotalDays - LastSaddleBreakTotalDays)), 1)));
                    }
                }
            }
        }

        #endregion Utility Methods

    }
}
