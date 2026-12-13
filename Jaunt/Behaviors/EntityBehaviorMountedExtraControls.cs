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
using System.Drawing;

namespace Jaunt.Behaviors
{
    public enum MountAction
    {
        Action1,
        Action2,
        Action3,
        Action4
    }

    public class EntityBehaviorJauntMountedExtraControls : EntityBehavior
    {
        private Dictionary<string, MountActionConfig> actionConfigs = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, float> cooldownTimers = new(StringComparer.OrdinalIgnoreCase);
        private Dictionary<string, PreparedServerEffect> preparedActions = new();

        string domain;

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

        private class PendingServerAttack
        {
            public IServerPlayer Player;
            public string ActionCode;
            public float Timer;    
            public float ExecutionTimer;
            public float DurationTimer;
            public bool Toggle;
        }

        public class PreparedServerEffect
        {
            public float Damage { get; init; }
            public float Range { get; init; }
            public int DamageTier { get; init; }
            public EnumDamageType DamageType { get; init; }
            public bool Healing { get; init; }
            public float KnockbackStrength { get; init; }
            public bool Dot { get; init; }
            public int TicksPerDuration { get; init; }
            public TimeSpan Duration { get; init; }
            public int Color { get; init; }
            public bool ExcludeSelfAndRider { get; init; }
            public DamageSource DamageSource { get; init; }
            public double ForwardOffset { get; init; }
            public float StaminaCost { get; init; }
        }

        public class MountActionConfig
        {
            public string Code { get; set; }
            public string Slot { get; set; }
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

            public int[] ColorCodeBGRA { get; set; }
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

                if (string.IsNullOrEmpty(config.Slot) ||
                    !Enum.TryParse(config.Slot, true, out MountAction _))
                {
                    entity.Api.Logger.Warning("[Jaunt] Invalid mount action type: " + config.Slot);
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
            domain = entity.Code.Domain;

            InitializePreparedActions();
        }
        private void InitializePreparedActions()
        {
            preparedActions.Clear();

            foreach (var entry in actionConfigs)
            {
                var prepared = PrepareServerEffect(entry.Value);

                if (prepared != null)
                    preparedActions[entry.Key] = prepared;
            }
        }


#endregion initialization
#region OnActionHotkey

private bool lastActionWasToggle;
private MountAction lastActionType;

        public void ExecuteAction(MountAction action, EntityPlayer rider)
        {
            if (entity.Api.Side != EnumAppSide.Client) return;
            actionAnimationActive = null;
            var currentGait = gaitBehavior?.CurrentGait;
            var config = ResolveAction(action,currentGait.Code);
            if (config == null) return;

            string actionCode = config.Code;

            bool stoppingToggle = lastActionWasToggle && config.ToggleAction && lastActionType == action;

            if (!stoppingToggle)
            {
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
            }
            if (config.Damage > 0)
            {
                ExecuteEffect(actionCode);
            }

            lastActionWasToggle = config.ToggleAction;
            lastActionType = action;
        }

        private bool HasRequiredLevel(MountActionConfig config)
        {
            if (config.RequiredLevel <= 1) return true;

            var experience = entity.GetBehavior<EntityBehaviorJauntRidingExperience>();

            if (experience == null) return true;

            return experience.Level >= config.RequiredLevel;
        }


        private MountActionConfig ResolveAction(MountAction action, string currentGait)
        {
            string actionType = action.ToString();

            MountActionConfig fallback = null;
            bool foundAction = false;

            foreach (var config in actionConfigs.Values)
            {
                if (!string.Equals(config.Slot, actionType, StringComparison.OrdinalIgnoreCase))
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

            ShowActionError(foundAction ? wrongGaitForAction : actionNotConfigured,actionType);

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

        public void ExecuteEffect(string actionCode)
        {
            ((IClientNetworkAPI)entity.Api.Network).SendEntityPacket(entity.EntityId,100,SerializerUtil.Serialize(actionCode));
        }

#endregion OnActionHotkey
#region Cooldown

        private bool TryStartCooldown(string actionCode, MountActionConfig config)
        {
            if (actionConfigs.Values
                .Where(action => action.Slot == config.Slot)
                .Any(action => cooldownTimers.TryGetValue(action.Code, out var remaining) && remaining > 0))
                return false;

            if (config.Cooldown > 0)
                cooldownTimers[actionCode] = config.Cooldown;

            return true;
        }


        private void ShowActionError(string errorCode, string actionCode, IServerPlayer player = null)
        {
            string actionName = Lang.Get(domain + ":action-" + actionCode, actionCode);
            string message = Lang.Get(errorCode, actionName);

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

private string actionAnimationActive;
private bool wasIdle;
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
                        actionAnimationActive = pendingAnimation.Code;
                        wasIdle = gaitBehavior.CurrentGait.MoveSpeed == 0;
                        pendingAnimation = null;
                    }
                }

                if (actionAnimationActive != null)
                {
                    bool isIdle = gaitBehavior.CurrentGait.MoveSpeed == 0;
                    if ((isIdle && !wasIdle)||(!isIdle && wasIdle))
                    {
                        entity.AnimManager.StopAnimation(actionAnimationActive);
                        actionAnimationActive = null;
                    }
                    
                }
            }

            if (entity.Api.Side == EnumAppSide.Server)
            {
                for (int i = pendingServerAttacks.Count - 1; i >= 0; i--)
                {
                    var pending = pendingServerAttacks[i];

                    pending.Timer -= deltaTime;

                    if (pending.Toggle)
                    {
                        pending.DurationTimer -= deltaTime;

                        if (pending.DurationTimer <= 0)
                        {
                            pendingServerAttacks.RemoveAt(i);
                            continue;
                        }
                    }

                    if (pending.Timer <= 0)
                    {
                        if (preparedActions.TryGetValue(pending.ActionCode, out var effect))
                        {

                            if (effect.StaminaCost > 0 && staminaBehavior?.ReduceStamina(effect.StaminaCost) == false)
                            {
                                entity.Api.Logger.Warning("[Jaunt] Not enough Stamina");
                            }
                            else ExecutePreparedServerEffect(pending.Player, effect);
                        }

                        if (pending.Toggle) pending.Timer = Math.Max(0.01f, pending.ExecutionTimer);
                        else pendingServerAttacks.RemoveAt(i);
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
                //    entity.Api.Logger.Notification($"[Jaunt] Using animation: {gaitCode}");
                    return PrepareAnimation(metadata);
                }
               // entity.Api.Logger.Notification($"[Jaunt] Animation '{gaitCode}' not found, checking environment.");

                string environmentCode = $"{animationCode}-{gait.Environment.ToString().ToLowerInvariant()}";
                if (animations.TryGetValue(environmentCode, out metadata))
                {
                //    entity.Api.Logger.Notification($"[Jaunt] Using animation: {environmentCode}");
                    return PrepareAnimation(metadata);
                }
             //   entity.Api.Logger.Notification($"[Jaunt] Animation '{environmentCode}' not found, using base '{animationCode}'.");
            }

          //  entity.Api.Logger.Notification("[Jaunt] No current gait anim found, using base animation.");
            if (animations.TryGetValue(animationCode, out var baseMetadata))
            {
              //  entity.Api.Logger.Notification($"[Jaunt] Using base animation: {animationCode}");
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

            var activeToggle = pendingServerAttacks.FirstOrDefault(p => p.Toggle);

            if (activeToggle != null)
            {
                if (config.ToggleAction && activeToggle.ActionCode == actionCode)
                {
                    pendingServerAttacks.Remove(activeToggle);
                    return;
                }

                pendingServerAttacks.Remove(activeToggle);
            }
            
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


        private PreparedServerEffect PrepareServerEffect(MountActionConfig config)
        {
            if ((entity.Api.Side != EnumAppSide.Server) ||(config.Damage == 0)) return null;

            int damagetier = config.DamageTier;

            EnumDamageType damagetype = EnumDamageType.BluntAttack;

            if (!string.IsNullOrEmpty(config.DamageType))
            {
                if (Enum.TryParse(config.DamageType, true, out EnumDamageType parsedType)) damagetype = parsedType;
                else entity.Api.Logger.Warning("[Jaunt] Invalid damage type: " + config.DamageType);
            }
            
            bool healing = damagetype == EnumDamageType.Heal;
            bool excludeSelfAndRider = !healing;

            DamageSource source = new DamageSource()
            {
                Source = EnumDamageSource.Entity,
                Type = damagetype,
                DamageTier = damagetier,
            };
            if (healing)
            {
                source.Source = EnumDamageSource.Internal;
                source.DamageTier = 0;
                excludeSelfAndRider = false;
            }
            else
            {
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

            return new PreparedServerEffect()
                {
                    Damage = config.Damage,
                    Range = config.DamageRange,
                    DamageTier = config.DamageTier,

                    DamageType = damagetype,
                    Healing = healing,

                    KnockbackStrength = config.KnockbackStrength,
                    Dot = config.Dot,

                    TicksPerDuration = config.DotTicks ?? 10,
                    Duration = TimeSpan.FromSeconds(config.DotDuration ?? 2f),

                    Color = GetDamageColor(damagetype,config),

                    ExcludeSelfAndRider = excludeSelfAndRider,
                    ForwardOffset = config.ForwardOffset,
                    DamageSource = source,
                    StaminaCost = config.StaminaCost
                };
        }


        private void ExecutePreparedServerEffect(IServerPlayer player, PreparedServerEffect effect)
        {
            if (effect == null) return;

            float damage = effect.Damage;
            float range = effect.Range;
            EnumDamageType damagetype = effect.DamageType;

            Vec3d entityPos = entity.Pos.XYZ.Clone();
            Vec3d effectCenter = GetEffectCenter(entityPos, effect.ForwardOffset);

            if (!effect.Healing)
            {
                effect.DamageSource.SourcePos = entityPos;
            }

            bool excludeSelfAndRider = effect.ExcludeSelfAndRider;

            int color = effect.Color;

            if (effect.Range != 0)
            {
                VisualizeEffectArea(effectCenter, range, color);
            }

            var nearbyEntities = entity.World.GetEntitiesAround(effectCenter, range, range);

            foreach (Entity candidate in nearbyEntities)
            {
                if (excludeSelfAndRider &&
                    (candidate == entity || candidate.EntityId == player.Entity.EntityId))
                    continue;

                if (candidate is not EntityAgent agent)
                    continue;

                if (!agent.Alive && !effect.Healing)
                    continue;
                
                var hitPos = candidate.Pos.Copy();

                double dx = hitPos.X - effectCenter.X;
                double dz = hitPos.Z - effectCenter.Z;

                double distance = Math.Sqrt(dx * dx + dz * dz);

                if (distance < range)
                {

                    if (!agent.Alive)
                    {
                        var ebr = agent.GetBehavior<EntityBehaviorJauntRevivable>();
                        if (ebr is not null) ebr.StartRevive(damage);
                        continue;
                    }

                candidate.ReceiveDamage(effect.DamageSource, damage);

                VisualizeEntityHit(candidate, color,damage); 
            //    entity.Api.Logger.Notification("[Jaunt] Mounted attack hit  " + agent.Code + " " + agent.EntityId + " | distance: " + distance + " | damagetype: " + damagetype);
                }
            //    else entity.Api.Logger.Notification("[Jaunt] Mounted attack Out of range for  " + agent.Code + " " + agent.EntityId + " | distance: " + distance);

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

        private int GetDamageColor(EnumDamageType damageType, MountActionConfig config)
        {

        if (config.ColorCodeBGRA != null && config.ColorCodeBGRA.Length == 4)
            {
                return ColorUtil.ColorFromRgba(config.ColorCodeBGRA[0],config.ColorCodeBGRA[1],config.ColorCodeBGRA[2],config.ColorCodeBGRA[3]);
            }
            else return damageType switch
            {
                EnumDamageType.Heal => ColorUtil.ColorFromRgba(220, 220, 50, 220), // temporal cyan/blue
                EnumDamageType.Poison => ColorUtil.ColorFromRgba(180, 0, 255, 150), // Purple
                _ => ColorUtil.ColorFromRgba(0, 0, 255, 150) // Default red
            };
        }

        private void VisualizeEntityHit(Entity target, int color, float damage)
        {
            int particleCount = (int)Math.Round(damage * 2);
            Vec3d pos = target.Pos.XYZ.Add(0,target.LocalEyePos.Y / 2,0);

            entity.World.SpawnParticles(
                particleCount,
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

            double particleStartPos = radius - radius/5;

            for (int i = 0; i < segments; i++)
            {
                double angle = Math.PI * 2 * i / segments;

                double x = effectCenter.X + Math.Cos(angle) * particleStartPos;
                double z = effectCenter.Z + Math.Sin(angle) * particleStartPos;
                Vec3f dir = new Vec3f( (float)Math.Cos(angle),0.2f,(float)Math.Sin(angle));
                Vec3d pos = new Vec3d(x, effectCenter.Y + 0.1, z);

                entity.World.SpawnParticles(
                    1,
                    color,
                    pos,
                    pos,
                    new Vec3f(dir/2),
                    new Vec3f(dir),
                    0.7f,
                    0.1f,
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
                Slot = "Action1",
                Damage = 8f,
                DamageRange = 3.5f,
                DamageDelay = 0.3f,
                Animation = "mountattack",
                AnimationDelay = 0.2f,
                Sound = "game:sounds/creature/hooved/generic/sniff",
                SoundDelay = 0.4f,
                Volume = 1f,
                Cooldown = 2.5f,
                DamageType = "SlashingAttack",
                DamageTier = 1,
                UsableIn = ["walkback", "walk", "trot", "gallop"],
                ColorCodeBGRA = [200,200,200,150],
                ToggleAction = true,
                StaminaCost = 10,
                ExecutionInterval = 0.5f,
                MaxDuration = 10,
            };            
            actionConfigs["baseattack"] = new MountActionConfig
            {
                Code = "baseattack",
                Slot = "Action1",
                Damage = 8f,
                DamageRange = 3.5f,
                DamageDelay = 0.3f,
                Animation = "mountattack",
                AnimationDelay = 0.2f,
                Sound = "game:sounds/creature/hooved/generic/sniff",
                SoundDelay = 0.4f,
                Volume = 1f,
                Cooldown = 2.5f,
                DamageType = "SlashingAttack",
                DamageTier = 1,
            };            
            actionConfigs["baseroar"] = new MountActionConfig
            {
                Code = "baseroar",
                Slot = "Action2",
                Damage = 8f,
                DamageRange = 3.5f,
                DamageDelay = 0.3f,
                Animation = "threaten",
                AnimationDelay = 0.2f,
                Sound = "game:sounds/creature/hooved/generic/sniff",
                SoundDelay = 0.4f,
                Volume = 1f,
                Cooldown = 2.5f,
                DamageType = "Heal",
                DamageTier = 1,
            };
            actionConfigs["specialpoison"] = new MountActionConfig
            {
                Code = "specialpoison",
                Slot = "Action3",
                Damage = 8f,
                DamageRange = 3.5f,
                DamageDelay = 0.3f,
                Animation = "threaten",
                AnimationDelay = 0.2f,
                Sound = "game:sounds/creature/hooved/generic/sniff",
                SoundDelay = 0.4f,
                Volume = 1f,
                Cooldown = 2.5f,
                DamageType = "Poison",
                DamageTier = 1,
                Dot = true,
                DotDuration = 2,
                DotTicks = 4,
            };
        }

#endregion default config

        public override string PropertyName()
        {
            return "jaunt:mountedextracontrols";
        }
    }
}