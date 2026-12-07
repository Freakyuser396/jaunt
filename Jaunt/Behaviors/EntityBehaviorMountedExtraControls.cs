using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;
using System;
using Vintagestory.API.Client;
using Vintagestory.API.Server;

using Vintagestory.API.Datastructures;
using Vintagestory.GameContent;

using System.Collections.Generic;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;
using System.IO;
using System.Linq;
using Vintagestory.API.Config;
using Vintagestory.API.Util;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics.X86;
using System.Security.Permissions;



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
        private Dictionary<MountAction, MountActionConfig> actionConfigs = new();
        private readonly Dictionary<MountAction, float> cooldownTimers = new();

        string actionNotConfigured;
        string wrongGaitForAction;
        string actionOnCooldown;

        private string pendingSound;
        private float soundTimer;

        private AnimationMetaData pendingAnimation;
        private float animTimer;


        private EntityBehaviorGait gaitBehavior;
        private float volume = 1f;


        private readonly List<PendingServerAttack> pendingServerAttacks = new();
        private class PendingServerAttack
        {
            public IServerPlayer Player;
            public MountAction Action;
            public float Timer;
        }

        public class MountActionConfig
        {
            public string Code { get; set; }

            public float? Damage { get; set; }
            public float? DamageRange { get; set; }
            public float? DamageDelay { get; set; }
            public int? DamageTier { get; set; }
            public string DamageType { get; set; }
            public float? KnockbackStrength { get; set; }
            public double? ForwardOffset { get; set; }

            public bool Dot { get; set; }
            public int? DotTicks { get; set; }
            public double? DotDuration { get; set; }

            public string Animation { get; set; }
            public float? AnimationDelay { get; set; }

            public string Sound { get; set; }
            public float? SoundDelay { get; set; }
            public float? Volume { get; set; }

            public float? Cooldown { get; set; }

            public string[] UsableIn { get; set; }
        }

        private static readonly MountAction[] AllActions = (MountAction[])Enum.GetValues(typeof(MountAction));

        public EntityBehaviorJauntMountedExtraControls(Entity entity) : base(entity)
        {
            
        }

#region initialization

        public override void Initialize(EntityProperties properties, JsonObject attributes)
        {
            base.Initialize(properties, attributes);

            actionNotConfigured = Lang.Get("jaunt:ingameerror-action-notconfigured");
            wrongGaitForAction = Lang.Get("jaunt:ingameerror-action-wronggait");
            actionOnCooldown = Lang.Get("jaunt:ingameerror-action-cooldown");

            var configs = attributes["actions"].AsObject<MountActionConfig[]>();
            if (configs == null) LoadDefaultConfig();
            else InitActions(configs);
        }

        public void InitActions(MountActionConfig[] configs)
        {
            foreach (var config in configs)
            {
                if (string.IsNullOrEmpty(config.Code) || !Enum.TryParse(config.Code, true, out MountAction action))
                {
                    entity.Api.Logger.Warning("[Jaunt] Invalid mount action code: " + config.Code);
                    continue;
                }

                if (actionConfigs.ContainsKey(action))
                {
                    entity.Api.Logger.Warning("[Jaunt] Duplicate mount action: " + action);
                    continue;
                }                

                actionConfigs.Add(action, config);
            }
        }
        public override void AfterInitialized(bool onFirstSpawn)
        {
            base.AfterInitialized(onFirstSpawn);

            gaitBehavior = entity.GetBehavior<EntityBehaviorGait>();
        }

#endregion initialization
#region OnActionHotkey

        public void ExecuteAction(MountAction action, long riderid)
        {
            if (entity.Api.Side != EnumAppSide.Client)
                return;

            if (!actionConfigs.TryGetValue(action, out var config))
            {
                ShowActionError(actionNotConfigured, action);
                return;
            }

            if (!CanUseAction(config))
            {
                ShowActionError(wrongGaitForAction, action);
                return;
            }

            if (!TryStartCooldown(action, config))
            {
                ShowActionError(actionOnCooldown, action);
                return;
            }

            if (!string.IsNullOrEmpty(config.Animation))
            {
                var animation = ResolveActionAnimation(config.Animation);

                if (animation != null)
                {
                    QueueAnim(animation, config.AnimationDelay ?? 0f);
                }
            }

            if (!string.IsNullOrEmpty(config.Sound))
            {
                QueueSound(config.Sound, config.Volume ?? 1f, config.SoundDelay ?? 0f);
            }

            if (config.Damage.GetValueOrDefault() > 0)
            {
                ExecuteEffect(action);
            }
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

#endregion OnActionHotkey
#region Cooldown

        private bool TryStartCooldown(MountAction action, MountActionConfig config)
        {
            if (cooldownTimers.TryGetValue(action, out var remaining) && remaining > 0)
                return false;

            if (config.Cooldown > 0)
                cooldownTimers[action] = config.Cooldown.Value;

            return true;
        }

        private void ShowActionError(string errorCode, MountAction action, IServerPlayer player = null)
        {
            string message = action.ToString() + " " + errorCode;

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

            foreach (var action in AllActions)
            {
                if (!cooldownTimers.TryGetValue(action, out var remaining)) continue;

                remaining -= deltaTime;

                if (remaining <= 0) cooldownTimers.Remove(action);
                else cooldownTimers[action] = remaining;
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
                        ExecuteServerEffect(pending.Player,pending.Action);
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
        public void ExecuteEffect(MountAction action)
        {
            ((IClientNetworkAPI)entity.Api.Network).SendEntityPacket(
                entity.EntityId,
                100,
                new byte[] { (byte)action }
            );
        }

        public override void OnReceivedClientPacket(IServerPlayer player,int packetId,byte[] packetData,ref EnumHandling handled)
        {
            if (packetId != 100) return;

            handled = EnumHandling.Handled;

            if (packetData == null || packetData.Length < 1)
                return;

            MountAction action = (MountAction)packetData[0];

            if (!Enum.IsDefined(typeof(MountAction), action))
                return;

            if (!actionConfigs.TryGetValue(action, out var config))
                return;

            if (!CanUseAction(config))
                return;

            if (!TryStartCooldown(action, config)) return;

            if (!config.Damage.HasValue || config.Damage.Value <= 0)
                return;

            pendingServerAttacks.Add(new PendingServerAttack
            {
                Player = player,
                Action = action,
                Timer = config.DamageDelay ?? 0f
            });
        }

        private void ExecuteServerEffect(IServerPlayer player, MountAction action)
        {
            if (entity.Api.Side != EnumAppSide.Server)
                return;

            if (!actionConfigs.TryGetValue(action, out var config))
                return;

            if (!config.Damage.HasValue || config.Damage.Value <= 0)
                return;

            float damage = config.Damage.Value;
            float range = config.DamageRange ?? 3.5f;
            int damagetier = config.DamageTier ?? 1;


            EnumDamageType damagetype = EnumDamageType.BluntAttack;

            if (!string.IsNullOrEmpty(config.DamageType))
            {
                if (Enum.TryParse(config.DamageType, true, out EnumDamageType parsedType))
                {
                    damagetype = parsedType;
                }
                else
                {
                    entity.Api.Logger.Warning("[Jaunt] Invalid damage type: " + config.DamageType);
                }
            }
            
            Vec3d entityPos = entity.Pos.XYZ.Clone();
            Vec3d effectCenter = GetAOECenter(entityPos,config.ForwardOffset ?? 2);

            DamageSource source = new DamageSource()
            {
                Source = EnumDamageSource.Entity,
                Type = damagetype,
                DamageTier = damagetier,
            };

            if (damagetype == EnumDamageType.Heal)
            {
                source.Source = EnumDamageSource.Internal;
                source.DamageTier = 0;
            }
            else
            {
                source.SourcePos = entityPos;
                source.SourceEntity = entity;
                source.KnockbackStrength = config.KnockbackStrength ?? 0;
                
            }

            if (config.Dot)
            {
                if (damagetype == EnumDamageType.Heal)
                {
                source.DamageOverTimeTypeEnum = EnumDamageOverTimeEffectType.Unknown;
                }
                else if  (damagetype == EnumDamageType.Poison)
                {
                source.DamageOverTimeTypeEnum = EnumDamageOverTimeEffectType.Poison;  
                }                
                else
                {
                source.DamageOverTimeTypeEnum = EnumDamageOverTimeEffectType.Bleeding;  
                }

                source.TicksPerDuration = config.DotTicks ?? 10;
                source.Duration = TimeSpan.FromSeconds(config.DotDuration ?? 2f);
            }

            int color = GetDamageColor(damagetype);

            if (config.DamageRange != 0)
            {
            VisualizeAOE(effectCenter, (float)config.DamageRange, color);
            }

            var nearbyEntities = entity.World.GetEntitiesAround(effectCenter,range,range);

            foreach (Entity candidate in nearbyEntities)
            {
                if (candidate == entity || candidate.EntityId == player.Entity.EntityId) continue;
                if (candidate is not EntityAgent agent || !agent.Alive) continue;

                var Hitpos = candidate.Pos.Copy();

                double dx = Hitpos.X - effectCenter.X;
                double dz = Hitpos.Z - effectCenter.Z;

                double distance = Math.Sqrt(dx * dx + dz * dz);

                if (distance < range)
                {
                candidate.ReceiveDamage(source, damage);
                SpawnHitParticles(candidate, color); 
                entity.Api.Logger.Notification("[Jaunt] Mounted attack hit  " + agent.Code + " " + agent.EntityId + " | distance: " + distance + " | damagetype: " + damagetype);
                }
                else entity.Api.Logger.Notification("[Jaunt] Mounted attack Out of range for  " + agent.Code + " " + agent.EntityId + " | distance: " + distance);
          }
        }

        private Vec3d GetAOECenter(Vec3d entityPos, double distance)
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


        private void SpawnHitParticles(Entity target, int color)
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

        private void VisualizeAOE(Vec3d effectCenter, double radius, int color)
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

        public override string PropertyName()
        {
            return "jaunt:mountedextracontrols";
        }

#region default config

        private void LoadDefaultConfig()
        {
            actionConfigs.Clear();

            actionConfigs[MountAction.Attack] = new MountActionConfig
            {
                Code = "Attack",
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
                UsableIn = ["walkback", "walk"]
            };

            actionConfigs[MountAction.Roar] = new MountActionConfig
            {
                Code = "Roar",
                Damage = 20f,
                DamageRange = 3.5f,
                DamageDelay = 0.3f,
                Animation = "threaten",
                AnimationDelay = 0.2f,
                Sound = "game:sounds/creature/hooved/generic/sniff",
                SoundDelay = 0.4f,
                Volume = 1f,
                Cooldown = 2.5f,
                DamageType = "Heal",
                DamageTier = 2,
                Dot = true,
                DotDuration = 5,
                DotTicks = 20,
                UsableIn = ["idle", "hover"]
            };

            actionConfigs[MountAction.Special1] = new MountActionConfig
            {
                Code = "Special1",
                Damage = 8f,
                DamageRange = 3.5f,
                DamageDelay = 0.3f,
                Animation = "attack",
                AnimationDelay = 0.2f,
                Sound = "game:sounds/creature/hooved/generic/sniff",
                SoundDelay = 0.4f,
                Volume = 1f,
                Cooldown = 2.5f,
                DamageType = "Poison",
                Dot = true,
                DotDuration = 5,
                DotTicks = 20,
                DamageTier = 3,
            };

            actionConfigs[MountAction.Special2] = new MountActionConfig
            {
                Code = "Special2",
                  Damage = 8f,
                DamageRange = 3.5f,
                DamageDelay = 0.3f,
                Animation = "attack",
                AnimationDelay = 0.2f,
                Sound = "game:sounds/creature/hooved/generic/sniff",
                SoundDelay = 0.4f,
                Volume = 1f,
                Cooldown = 2.5f,
                DamageType = "Crushing",
                Dot = true,
                DotDuration = 5,
                DotTicks = 20,
                DamageTier = 4,
            };
        }
#endregion default config
    }
}