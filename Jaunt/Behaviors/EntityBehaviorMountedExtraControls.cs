using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;
using Vintagestory.API.Client;
using Vintagestory.API.Server;
using Vintagestory.API.Datastructures;
using Vintagestory.GameContent;
using Vintagestory.API.Config;
using Vintagestory.API.Util;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Formats.Tar;

namespace Jaunt.Behaviors
{
    public enum MountAction
    {
        Attack,
        Roar,
        Special1,
        Special2
    }

    public class EntityBehaviorJauntMountedExtraControls : EntityBehavior
    {
        private Dictionary<string, MountActionConfig> actionConfigs = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, float> cooldownTimers = new(StringComparer.OrdinalIgnoreCase);

        string actionNotConfigured;
        string actionOnCooldown;
        string actionLevelLocked;
        string wrongGaitForAction;
        string notEnoughStaminaForAction;
        private string pendingSound;
        private float soundTimer;

        private AnimationMetaData pendingAnimation;
        private float animTimer;

        private EntityBehaviorGait gaitBehavior;
        private EntityBehaviorJauntStamina staminaBehavior;
        private float volume = 1f;

        private readonly List<PendingServerAttack> pendingServerAttacks = new();

        private string activeToggleAction;
        private float executionTimer;
        private float durationTimer;

        private class PendingServerAttack
        {
            public IServerPlayer Player;
            public string ActionCode;
            public float Timer;    
            public float ExecutionTimer;
            public float DurationTimer;
            public bool Toggle;
        }

        public class MountActionConfig
        {
            public string Code { get; set; }
            public string Type { get; set; }
            public float Damage { get; set; } = 1;
            public float DamageRange { get; set; } = 1;
            public float DamageDelay { get; set; } = 0;
            public int DamageTier { get; set; } = 1;
            public string DamageType { get; set; }
            public float KnockbackStrength { get; set; } = 0;
            public double ForwardOffset { get; set; } = 2;
            public float StaminaCost { get; set; } = 20;
            public bool ToggleAction { get; set; } = false;
            public float ExecutionInterval { get; set; } = 1;
            public float MaxDuration { get; set; } = 2;

            public bool Dot { get; set; }
            public int? DotTicks { get; set; }
            public double? DotDuration { get; set; }

            public string Animation { get; set; }
            public float AnimationDelay { get; set; } = 0;

            public string Sound { get; set; }
            public float SoundDelay { get; set; } = 0;
            public float Volume { get; set; } = 1;

            public float Cooldown { get; set; } = 1;

            public string[] UsableIn { get; set; }
            public int RequiredLevel { get; set; } = 0;
        }


        public EntityBehaviorJauntMountedExtraControls(Entity entity) : base(entity)
        {
            
        }

#region initialization

        public override void Initialize(EntityProperties properties, JsonObject attributes)
        {
            base.Initialize(properties, attributes);

            actionNotConfigured = Lang.Get("jaunt:ingameerror-action-notconfigured");
            actionOnCooldown = Lang.Get("jaunt:ingameerror-action-cooldown");
            actionLevelLocked = Lang.Get("jaunt:ingameerror-action-level");
            wrongGaitForAction = Lang.Get("jaunt:ingameerror-action-wronggait");
            notEnoughStaminaForAction = Lang.Get("jaunt:ingameerror-action-nostamina");

            var configs = attributes["actions"].AsObject<MountActionConfig[]>();
            if (configs == null) 
            LoadDefaultConfig();
            else InitActions(configs);
        }

        public void InitActions(MountActionConfig[] configs)
        {
            actionConfigs.Clear();

            foreach (var config in configs)
            {
                if (string.IsNullOrEmpty(config.Code))
                {
                    entity.Api.Logger.Warning("[Jaunt] Mount action has no code!");
                    continue;
                }

                if (string.IsNullOrEmpty(config.Type) ||
                    !Enum.TryParse(config.Type, true, out MountAction _))
                {
                    entity.Api.Logger.Warning("[Jaunt] Invalid mount action type: " + config.Type);
                    continue;
                }

                if (actionConfigs.ContainsKey(config.Code))
                {
                    entity.Api.Logger.Warning("[Jaunt] Duplicate mount action code: " + config.Code);
                    continue;
                }

                actionConfigs.Add(config.Code, config);
            }
        }

        public override void AfterInitialized(bool onFirstSpawn)
        {
            base.AfterInitialized(onFirstSpawn);

            gaitBehavior = entity.GetBehavior<EntityBehaviorGait>();
            staminaBehavior = entity.GetBehavior<EntityBehaviorJauntStamina>();
        }

#endregion initialization
#region OnActionHotkey

        public void ExecuteAction(MountAction action, EntityPlayer rider)
        {
            if (entity.Api.Side != EnumAppSide.Client) return;

            var config = ResolveAction(action);
            if (config == null) return;
            
            string actionCode = config.Code;

            if (activeToggleAction == actionCode)
            {
                StopToggleAction();
                return;
            }

            if (activeToggleAction != null)
            {
                StopToggleAction();
            }

            if (!HasRequiredLevel(config))
            {
                ShowActionError(actionLevelLocked, actionCode);
                return;
            }

            if (config.StaminaCost > 0 && staminaBehavior.Stamina < config.StaminaCost * staminaBehavior.BaseFatigueRate)
            {
                ShowActionError(notEnoughStaminaForAction, actionCode);
                return;
            }

            if (!TryStartCooldown(actionCode, config))
            {
                ShowActionError(actionOnCooldown, actionCode);
                return;
            }

            if (!string.IsNullOrEmpty(config.Animation))
            {
                var animation = ResolveActionAnimation(config.Animation);

                if (animation != null)
                {
                    QueueAnim(animation, config.AnimationDelay);
                }
            }

            if (!string.IsNullOrEmpty(config.Sound))
            {
                QueueSound(config.Sound, config.Volume, config.SoundDelay);
            }

            if (config.Damage > 0)
            {
                ExecuteEffect(actionCode);
            }
        }

        private bool HasRequiredLevel(MountActionConfig config)
        {
            if (config.RequiredLevel <= 1) return true;

            var experience = entity.GetBehavior<EntityBehaviorJauntRidingExperience>();

            if (experience == null) return true;

            return experience.Level >= config.RequiredLevel;
        }


        private MountActionConfig ResolveAction(MountAction action)
        {
            string currentGait = gaitBehavior?.CurrentGait?.Code;
            string actionType = action.ToString();

            MountActionConfig fallback = null;
            bool foundAction = false;

            foreach (var config in actionConfigs.Values)
            {
                if (!string.Equals(config.Type, actionType, StringComparison.OrdinalIgnoreCase))
                    continue;

                foundAction = true;

                if (config.UsableIn == null || config.UsableIn.Length == 0)
                {
                    fallback ??= config;
                    continue;
                }

                if (!string.IsNullOrEmpty(currentGait) &&
                    config.UsableIn.Any(gait =>
                        string.Equals(gait, currentGait, StringComparison.OrdinalIgnoreCase)))
                {
                    return config;
                }
            }

            if (fallback != null) return fallback;

            ShowActionError(foundAction ? wrongGaitForAction : actionNotConfigured,action.ToString());

            return null;
        }

        private bool CanUseAction(MountActionConfig config)
        {
            if (config.UsableIn == null || config.UsableIn.Length == 0)
                return true;

            string currentGait = gaitBehavior?.CurrentGait?.Code;

            if (string.IsNullOrEmpty(currentGait))
                return false;

            return config.UsableIn.Any(gait =>string.Equals(gait,currentGait,StringComparison.OrdinalIgnoreCase)
            );
        }

        private void StartToggleAction(string actionCode, MountActionConfig config)
        {
            StopToggleAction();

            activeToggleAction = actionCode;
            executionTimer = config.ExecutionInterval;
            durationTimer = config.MaxDuration;
        }

        private void StopToggleAction()
        {
            activeToggleAction = null;
            executionTimer = 0;
            durationTimer = 0;
        }

        public void ExecuteEffect(string actionCode)
        {
            ((IClientNetworkAPI)entity.Api.Network).SendEntityPacket(entity.EntityId,100,SerializerUtil.Serialize(actionCode));
        }

#endregion OnActionHotkey
#region Cooldown

        private bool TryStartCooldown(string actionCode, MountActionConfig config)
        {
            if (actionConfigs.Values
                .Where(action => action.Type == config.Type)
                .Any(action => cooldownTimers.TryGetValue(action.Code, out var remaining) && remaining > 0))
                return false;

            if (config.Cooldown > 0)
                cooldownTimers[actionCode] = config.Cooldown;

            return true;
        }


        private void ShowActionError(string errorCode, string actionCode, IServerPlayer player = null)
        {
            string message = actionCode + " " + errorCode;

            if (entity.Api.Side == EnumAppSide.Client)
            {
                ((ICoreClientAPI)entity.Api).TriggerIngameError(
                    this, errorCode, message
                );
            }
            else if (player != null)
            {
                player.SendIngameError(errorCode, message);
            }
        }


#endregion Cooldown
#region OnGameTick
        public override void OnGameTick(float deltaTime)
        {
            base.OnGameTick(deltaTime);

            foreach (var actionCode in cooldownTimers.Keys.ToList())
            {
                if (!cooldownTimers.TryGetValue(actionCode, out var remaining)) continue;

                remaining -= deltaTime;

                if (remaining <= 0)
                    cooldownTimers.Remove(actionCode);
                else
                    cooldownTimers[actionCode] = remaining;
            }

            if (entity.Api.Side == EnumAppSide.Client)
            {
                if (pendingSound != null)
                {
                    soundTimer -= deltaTime;

                    if (soundTimer <= 0)
                    {
                        entity.World.PlaySoundAt(new AssetLocation(pendingSound),entity, null, true, 16, volume);
                        pendingSound = null;
                    }
                }

                if (pendingAnimation != null)
                {
                    animTimer -= deltaTime;

                    if (animTimer <= 0)
                    {
                        entity.AnimManager.TryStartAnimation(pendingAnimation);
                        entity.AnimManager.AnimationsDirty = true;
                        pendingAnimation = null;
                    }
                }
            }

            if (entity.Api.Side == EnumAppSide.Server)
            {
                for (int i = pendingServerAttacks.Count - 1; i >= 0; i--)
                {
                    var pending = pendingServerAttacks[i];
                    pending.Timer -= deltaTime;

                    if (pending.Timer <= 0)
                    {
                        pendingServerAttacks.RemoveAt(i);
                        ExecuteServerEffect(pending.Player,pending.ActionCode);
                    }
                    
                    if (pending.Toggle)
                    {
                        
                    }
                }
            }
        }

#endregion OnGameTick
#region Sound/Anim

        public void QueueSound(string sound, float soundVolume, float delay = 0f)
        {
            pendingSound = sound;
            soundTimer = delay;
            volume = soundVolume;
        }

        public void QueueAnim(AnimationMetaData animation, float delay = 0f)
        {
            pendingAnimation = animation.Clone();
            animTimer = delay;
        }
        private AnimationMetaData PrepareAnimation(AnimationMetaData metadata)
        {
            var clone = metadata.Clone();
            clone.ClientSide = true;

            return clone;
        }

        private AnimationMetaData ResolveActionAnimation(string animationCode)
        {
            if (string.IsNullOrEmpty(animationCode))
                return null;

            var animations = entity.Properties.Client?.AnimationsByMetaCode;

            if (animations == null)
                return null;

            GaitMeta gait = gaitBehavior?.CurrentGait;

            if (gait != null)
            {
                string gaitCode = $"{animationCode}-{gait.Code}";
                if (animations.TryGetValue(gaitCode, out var metadata))
                {
                    entity.Api.Logger.Notification($"[Jaunt] Using animation: {gaitCode}");
                    return PrepareAnimation(metadata);
                }
                entity.Api.Logger.Notification($"[Jaunt] Animation '{gaitCode}' not found, checking environment.");

                string environmentCode = $"{animationCode}-{gait.Environment.ToString().ToLowerInvariant()}";
                if (animations.TryGetValue(environmentCode, out metadata))
                {
                    entity.Api.Logger.Notification($"[Jaunt] Using animation: {environmentCode}");
                    return PrepareAnimation(metadata);
                }
                entity.Api.Logger.Notification($"[Jaunt] Animation '{environmentCode}' not found, using base '{animationCode}'.");
            }

            entity.Api.Logger.Notification("[Jaunt] No current gait anim found, using base animation.");
            if (animations.TryGetValue(animationCode, out var baseMetadata))
            {
                entity.Api.Logger.Notification($"[Jaunt] Using base animation: {animationCode}");
                return PrepareAnimation(baseMetadata);
            }
            entity.Api.Logger.Warning($"[Jaunt] Base animation '{animationCode}' not found!");

            return null;
        }

#endregion Sound/Anim
#region Server Effect 

        public override void OnReceivedClientPacket(IServerPlayer player,int packetId,byte[] packetData,ref EnumHandling handled)
        {
            if (packetId != 100) return;

            handled = EnumHandling.Handled;

            if (packetData == null || packetData.Length < 1) return;

            string actionCode = SerializerUtil.Deserialize<string>(packetData);

            if (string.IsNullOrEmpty(actionCode)) return;

            if (!actionConfigs.TryGetValue(actionCode, out var config)) return;
            if (!HasRequiredLevel(config)) return;
            if (!CanUseAction(config)) return;
            if (!TryStartCooldown(actionCode, config)) return;
            if (config.Damage == 0) return;

            pendingServerAttacks.Add(new PendingServerAttack
            {
                Player = player,
                ActionCode = actionCode,
                Timer = config.DamageDelay,
                Toggle = config.ToggleAction,
                ExecutionTimer = config.ExecutionInterval,
                DurationTimer = config.MaxDuration
            });
        }

        private void ExecuteServerEffect(IServerPlayer player, string actionCode)
        {

            if ((entity.Api.Side != EnumAppSide.Server)
                ||(!actionConfigs.TryGetValue(actionCode, out var config))
                ||(config.Damage == 0))
                return;

            float damage = config.Damage;
            float range = config.DamageRange;
            int damagetier = config.DamageTier;


            EnumDamageType damagetype = EnumDamageType.BluntAttack;

            if (!string.IsNullOrEmpty(config.DamageType))
            {
                if (Enum.TryParse(config.DamageType, true, out EnumDamageType parsedType)) damagetype = parsedType;
                else entity.Api.Logger.Warning("[Jaunt] Invalid damage type: " + config.DamageType);
            }
            
            bool healing = damagetype == EnumDamageType.Heal;

            if (config.StaminaCost > 0 && staminaBehavior?.ReduceStamina(config.StaminaCost) == false)
            {
                entity.Api.Logger.Warning("[Jaunt] Not enough Stamina");
                return;
            }

            Vec3d entityPos = entity.Pos.XYZ.Clone();
            Vec3d effectCenter = GetEffectCenter(entityPos,config.ForwardOffset);

            DamageSource source = new DamageSource()
            {
                Source = EnumDamageSource.Entity,
                Type = damagetype,
                DamageTier = damagetier,
            };
            bool excludeSelfAndRider = true;

            if (healing)
            {
                source.Source = EnumDamageSource.Internal;
                source.DamageTier = 0;
                excludeSelfAndRider = false;
            }
            else
            {
                source.SourcePos = entityPos;
                source.SourceEntity = entity;
                source.KnockbackStrength = config.KnockbackStrength;
                
            }

            if (config.Dot)
            {
                if (healing)          source.DamageOverTimeTypeEnum = EnumDamageOverTimeEffectType.Unknown;
                else if  (damagetype == EnumDamageType.Poison)  source.DamageOverTimeTypeEnum = EnumDamageOverTimeEffectType.Poison;                   
                else                                            source.DamageOverTimeTypeEnum = EnumDamageOverTimeEffectType.Bleeding;  

                source.TicksPerDuration = config.DotTicks ?? 10;
                source.Duration = TimeSpan.FromSeconds(config.DotDuration ?? 2f);
            }

            int color = GetDamageColor(damagetype);

            if (config.DamageRange != 0)
            {
            VisualizeEffectArea(effectCenter, (float)config.DamageRange, color);
            }

            var nearbyEntities = entity.World.GetEntitiesAround(effectCenter,range,range);

            foreach (Entity candidate in nearbyEntities)
            {
                if (excludeSelfAndRider && (candidate == entity || candidate.EntityId == player.Entity.EntityId)) continue;
                if (candidate is not EntityAgent agent) continue;

                if (!agent.Alive && healing)
                { 
                    var ebr = agent.GetBehavior<EntityBehaviorJauntRevivable>();
                    if (ebr is not null)
                    {
                        ebr.StartRevive(damage);
                    }

                    continue;
                }

                var Hitpos = candidate.Pos.Copy();

                double dx = Hitpos.X - effectCenter.X;
                double dz = Hitpos.Z - effectCenter.Z;

                double distance = Math.Sqrt(dx * dx + dz * dz);

                if (distance < range)
                {
                candidate.ReceiveDamage(source, damage);
                VisualizeEntityHit(candidate, color); 
                entity.Api.Logger.Notification("[Jaunt] Mounted attack hit  " + agent.Code + " " + agent.EntityId + " | distance: " + distance + " | damagetype: " + damagetype);
                }
                else entity.Api.Logger.Notification("[Jaunt] Mounted attack Out of range for  " + agent.Code + " " + agent.EntityId + " | distance: " + distance);
          }
        }

        private Vec3d GetEffectCenter(Vec3d entityPos, double distance)
        {
            float yaw = entity.Pos.Yaw;

            return new Vec3d(
                entityPos.X + Math.Sin(yaw) * distance,
                entityPos.Y,
                entityPos.Z + Math.Cos(yaw) * distance
            );
        }

#endregion Server Effect
#region Particles

        private int GetDamageColor(EnumDamageType damageType)
        {
            return damageType switch
            {
                EnumDamageType.Heal => ColorUtil.ColorFromRgba(0, 255, 0, 255), // Green
                EnumDamageType.Poison => ColorUtil.ColorFromRgba(180, 0, 255, 255), // Purple
                _ => ColorUtil.ColorFromRgba(0, 0, 255, 255) // Default red
            };
        }

        private void VisualizeEntityHit(Entity target, int color)
        {
            Vec3d pos = target.Pos.XYZ.Add(0,target.LocalEyePos.Y / 2,0);

            entity.World.SpawnParticles(
                10,
                color,
                pos,
                pos,
                new Vec3f(-0.5f, 0.2f, -0.5f),
                new Vec3f(0.5f, 1f, 0.5f),
                0.8f,
                0f,
                0.2f,
                EnumParticleModel.Quad
            );
        }

        private void VisualizeEffectArea(Vec3d effectCenter, double radius, int color)
        {
            int segments = Math.Max(12, (int)Math.Ceiling(radius / 0.5) * 6);

            for (int i = 0; i < segments; i++)
            {
                double angle = (Math.PI * 2 * i) / segments;

                double x = effectCenter.X + Math.Cos(angle) * radius;
                double z = effectCenter.Z + Math.Sin(angle) * radius;

                Vec3d pos = new Vec3d(x, effectCenter.Y + 0.2, z);

                entity.World.SpawnParticles(
                    1,
                    color,
                    pos,
                    pos,
                    new Vec3f(0, 0, 0),
                    new Vec3f(0, 0, 0),
                    2f,
                    0f,
                    0.5f,
                    EnumParticleModel.Quad
                );
            }
        }

#endregion Particles
#region default config

        private void LoadDefaultConfig()
        {
            actionConfigs.Clear();

            actionConfigs["movingattack"] = new MountActionConfig
            {
                Code = "movingattack",
                Type = "Attack",
                Damage = 8f,
                DamageRange = 3.5f,
                DamageDelay = 0.3f,
                Animation = "attack",
                AnimationDelay = 0.2f,
                Sound = "game:sounds/creature/hooved/generic/sniff",
                SoundDelay = 0.4f,
                Volume = 1f,
                Cooldown = 2.5f,
                DamageType = "SlashingAttack",
                DamageTier = 1,
                UsableIn = ["walkback", "walk"],
            };
        }

#endregion default config

        public override string PropertyName()
        {
            return "jaunt:mountedextracontrols";
        }
    }
}