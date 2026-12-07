
using System;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Datastructures;
using Vintagestory.GameContent;
using System.Text;

using Jaunt.Config;
using Jaunt.Systems;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Client;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;
using Jaunt.Behaviors;
using Jaunt.Hud;
using Jaunt.Entities;
using Jaunt.Items;
using Vintagestory.API.Server;
using Vintagestory.Client.NoObf;
using HarmonyLib;


#nullable disable

namespace Jaunt.Behaviors
{
    public class EntityBehaviorJauntRidingExperience : EntityBehavior
    {
        private const string RidingXpKey = "jaunt:ridingXp";

        private const long SaveIntervalMs = 5000;
        private const long SpeedSampleIntervalMs = 500;

        private const double BaseXpPerLvl = 10;
        private const double GrowthRate = 1.12;

        private bool isBeingRidden;
        private long lastSaveMs;
        private long lastSpeedSampleMs;

        public double TotalXp => entity.WatchedAttributes.GetDouble(RidingXpKey, 0);

        public int Level => GetLevel(TotalXp);

        public double XpForNextLevel => GetXpForNextLevel(Level);

        public double CurrentLevelXp => TotalXp - GetTotalXpForLevel(Level);

        public float LevelProgress
        {
            get
            {
                double required = XpForNextLevel;

                if (required <= 0) return 1;

                return (float)(CurrentLevelXp / required);
            }
        }

        private double pendingXp;
        private double currentSpeed;
        private double xpMultiplier;

        float maxSpeed;
        double minXpMult;
        double maxXpMult;
        private int currentlvl;
        public EntityBehaviorJauntRidingExperience(Entity entity) : base(entity)
        {
        }

        public override string PropertyName() => "jaunt:ridingexp";

#region Initialize
        public override void Initialize(EntityProperties properties, JsonObject attributes)
        {
            base.Initialize(properties, attributes);
            maxSpeed = attributes["maxSpeed"].AsFloat(0.4f);
            minXpMult = attributes["minXpMultiplier"].AsDouble(0.1f);
            xpMultiplier = minXpMult;
            maxXpMult = attributes["maxXpMultiplier"].AsDouble(0.5f);
            entity.Api.Event.EntityMounted += OnMounted;
            entity.Api.Event.EntityUnmounted += OnUnmounted;
        }

        public override void AfterInitialized(bool onFirstSpawn)
        {
            base.AfterInitialized(onFirstSpawn);

            if (entity.Api.Side != EnumAppSide.Server) return;


            if (TotalXp <= 0)
            {
                double oldRidingTime = entity.WatchedAttributes.GetDouble("RidingTimeKey", 0);

                if (oldRidingTime > 0)
                {
                    double migratedXp = oldRidingTime / 10;
                    UpdateXp(migratedXp);

                    entity.Api.Logger.Notification(
                        "[Jaunt] Migrated riding time to XP for {0} | XP: {1:F2}",
                        entity.Code,
                        migratedXp
                    );
                }
            }

            if (IsOccupied())
            {
                StartRidingSession();
            }

            currentlvl = Level;
            
            entity.Api.Logger.Notification("[Jaunt] Riding XP Initialized for {0}",entity.Code);
        }

#endregion Initialize
#region OnGameTick
        public override void OnGameTick(float dt)
        {
            base.OnGameTick(dt);

            if (entity.Api.Side != EnumAppSide.Server) return;
            if (!isBeingRidden) return;

            long now = entity.World.ElapsedMilliseconds;
            bool shouldlog = false;
            if (now - lastSpeedSampleMs >= SpeedSampleIntervalMs)
            {
                var motion = entity.Pos.Motion;
                currentSpeed = Math.Sqrt(motion.X * motion.X + motion.Z * motion.Z);
                double normalizedSpeed = Math.Clamp(currentSpeed / maxSpeed, 0, 1);
                xpMultiplier = GetXpMultiplier(normalizedSpeed);

                lastSpeedSampleMs = now;
            }

            pendingXp += dt * xpMultiplier;


            if (now - lastSaveMs >= SaveIntervalMs)
            {
                SetRidingXp();
                ShouldUpdateLevel();

                lastSaveMs = now;
                shouldlog = true;
            }

            if (shouldlog)
            {
                double currentXp = CurrentLevelXp + pendingXp;
                double xptonextlvl = XpForNextLevel - currentXp;
                double timeToNextLvl = xptonextlvl / xpMultiplier;

                entity.Api.Logger.Notification(
                    "[Jaunt] RidingSession: Lvl: {0:F0} | XP/sec: {1:F2} | XP: {2:F2} / {3:F2} | Next lvl in: {4:F0}s",
                    currentlvl,
                    xpMultiplier,
                    currentXp,
                    XpForNextLevel,
                    timeToNextLvl
                );
            }
        }

#endregion OnGameTick

        public static double GetXpForNextLevel(int level)
        {
            return BaseXpPerLvl * Math.Pow(GrowthRate, level - 1);
        }

        public static double GetTotalXpForLevel(int level)
        {
            if (level <= 1) return 0;

            return BaseXpPerLvl * (Math.Pow(GrowthRate, level - 1) - 1)/ (GrowthRate - 1);
        }

        public static int GetLevel(double xp)
        {
            if (xp <= 0) return 1;

            double levelValue =
                Math.Log(1 + xp * (GrowthRate - 1) / BaseXpPerLvl)
                / Math.Log(GrowthRate);

            return Math.Max(1, (int)Math.Floor(levelValue) + 1);
        }

#region XPControl

        public void UpdateXp(double amount)
        {
            entity.WatchedAttributes.SetDouble(RidingXpKey, amount);
            entity.WatchedAttributes.MarkPathDirty(RidingXpKey);
        }


        public void SetXp(double amount)
        {
            if (entity.Api.Side != EnumAppSide.Server) return;

            amount = Math.Max(0, amount);
            UpdateXp(amount);
            ShouldUpdateLevel();
        }

        public void GiveXp(double amount)
        {
            if (entity.Api.Side != EnumAppSide.Server) return;
            if (amount <= 0) return;

            SetXp(TotalXp + amount);
        }

#endregion XPControl
#region Riding Control

        private void StartRidingSession()
        {
            if (isBeingRidden) return;

            isBeingRidden = true;

            long now = entity.World.ElapsedMilliseconds;

            lastSaveMs = now;
            lastSpeedSampleMs = now;    
            currentSpeed = 0;
            pendingXp = 0;
        }

        private void StopRidingSession()
        {
            if (!isBeingRidden) return;

            SetRidingXp();

            isBeingRidden = false;
            currentSpeed = 0;

            ShouldUpdateLevel();
        }

        private bool IsOccupied()
        {
            var rideable = entity.GetBehavior<EntityBehaviorJauntRideable>();

            if (rideable == null) return false;

            foreach (var seat in rideable.Seats)
            {
                if (seat.Passenger != null) return true;
            }

            return false;
        }       

#endregion Riding Control

        private void SetRidingXp()
        {
            if (pendingXp <= 0) return;
            UpdateXp(TotalXp + pendingXp);
            pendingXp = 0;
        }

        private double GetXpMultiplier(double normalizedSpeed)
        {
            return minXpMult + (maxXpMult - minXpMult) * normalizedSpeed;
        }

        private void ShouldUpdateLevel()
        {
            int level = GetLevel(TotalXp);
            if (currentlvl < level)
            {
                currentlvl = level;
                entity.Api.Logger.Notification("[Jaunt] {0} Leveled up | XP: {1:F2} | Level: {2}",entity.Code,TotalXp, level);
            }
        }


#region Listeners and Info

        private void OnMounted(EntityAgent passenger, IMountableSeat seat)
        {
            if (seat.Entity != entity) return;           
            
            if (entity.Api.Side != EnumAppSide.Server) return;

            entity.Api.Logger.Notification("[Jaunt] StartRidingSession");
            StartRidingSession();

        }

        private void OnUnmounted(EntityAgent passenger, IMountableSeat seat)
        {
            if (seat.Entity != entity) return;

            if (entity.Api.Side != EnumAppSide.Server) return;

            if (IsOccupied()) return;

            entity.Api.Logger.Notification("[Jaunt] StopRidingSession");
            entity.Api.Logger.Notification("[Jaunt] Riding XP for {0} | XP: {1:F2} | Level: {2}",entity.Code,TotalXp,Level);
            StopRidingSession();
        }

        public override void GetInfoText(StringBuilder infotext)
        {
            if (entity.Api is not ICoreClientAPI) return;

            int level = Level;

            double currentXp = CurrentLevelXp;
            double requiredXp = XpForNextLevel;

            infotext.AppendLine(
                $"Riding Lvl: {level} | XP: {currentXp:F1}/{requiredXp:F1}"
            );
        }

#endregion Listeners and Info
    }
}
