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

    public class EntityBehaviorMountedExtraControls : EntityBehavior
    {


        private readonly Dictionary<MountAction, float> cooldownTimers = new();

        private float soundTimer;
        private float animTimer;

        private string pendingSound;
        private AnimationMetaData pendingAnimation;

        private float volume = 1f;

        private readonly List<PendingServerAttack> pendingServerAttacks = new();

        private class PendingServerAttack
        {
            public IServerPlayer Player;
            public MountAction Action;
            public float Timer;
        }




        public EntityBehaviorMountedExtraControls(Entity entity) : base(entity)
        {
        }

        public override void Initialize(EntityProperties properties, JsonObject attributes)
        {
            base.Initialize(properties, attributes);

            var configs = attributes["actions"].AsObject<MountActionConfig[]>();
            if (configs == null) LoadDefaultConfig();
            else InitActions(configs);
        }


        public void InitActions(MountActionConfig[] configs)
        {
            var animations = entity.Properties.Client?.AnimationsByMetaCode;
            foreach (var config in configs)
            {
                if (string.IsNullOrEmpty(config.Code) || !Enum.TryParse(config.Code, true, out MountAction action))
                {
                    entity.Api.Logger.Warning("[Jaunt] Invalid mount action code: " + config.Code);
                    continue;
                }

                if (!string.IsNullOrEmpty(config.Animation))
                {
                    if (animations != null && animations.TryGetValue(config.Animation, out var metadata))
                    {
                        config.AnimationMetaData = metadata.Clone();

                        config.AnimationMetaData.ClientSide = true;
                        config.AnimationMetaData.SupressDefaultAnimation = true;
                    }
                    else
                    {
                        entity.Api.Logger.Warning("[Jaunt] Animation metadata not found: " + config.Animation);
                    }
                }

                if (actionConfigs.ContainsKey(action))
                {
                    entity.Api.Logger.Warning("[Jaunt] Duplicate mount action: " + action);
                    continue;
                }

                actionConfigs.Add(action, config);
            }
        }


        private Dictionary<MountAction, MountActionConfig> actionConfigs = new();

        public class MountActionConfig
        {
            public string Code { get; set; }

            public float? Damage { get; set; }
            public float? DamageRange { get; set; }
            public float? DamageDelay { get; set; }
            public int? DamageTier { get; set; }
            public string DamageType { get; set; }

            public string Animation { get; set; }
            public float? AnimationDelay { get; set; }

            public string Sound { get; set; }
            public float? SoundDelay { get; set; }
            public float? Volume { get; set; }

            public float? Cooldown { get; set; }

            public AnimationMetaData AnimationMetaData { get; set; }
        }

        private static readonly MountAction[] AllActions = (MountAction[])Enum.GetValues(typeof(MountAction));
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
                        ExecuteServerAttack(pending.Player,pending.Action);
                    }
                }
            }
        }

        private bool TryStartCooldown(MountAction action, MountActionConfig config)
        {
            if (cooldownTimers.TryGetValue(action, out var remaining) && remaining > 0)
                return false;

            if (config.Cooldown > 0)
                cooldownTimers[action] = config.Cooldown.Value;

            return true;
        }


        public void ExecuteAction(MountAction action, long riderid)
        {
            if (entity.Api.Side != EnumAppSide.Client)
                return;

            if (!actionConfigs.TryGetValue(action, out var config))
                return;

            if (!TryStartCooldown(action, config)) return;

            if (config.AnimationMetaData != null)
            {
                QueueAnim(config.AnimationMetaData, config.AnimationDelay ?? 0f);
            }

            if (!string.IsNullOrEmpty(config.Sound))
            {
                QueueSound(config.Sound, config.Volume ?? 1f, config.SoundDelay ?? 0f);
            }

            if (config.Damage.GetValueOrDefault() > 0)
            {
                ExecuteAttack(action);
            }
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

        public void ExecuteAttack(MountAction action)
        {
            ((IClientNetworkAPI)entity.Api.Network).SendEntityPacket(
                entity.EntityId,
                100,
                new byte[] { (byte)action }
            );
        }

        private void ExecuteServerAttack(IServerPlayer player, MountAction action)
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

            Vec3d center = entity.Pos.XYZ;

            DamageSource source = new DamageSource()
            {
                Source = EnumDamageSource.Entity,
                Type = damagetype,
                DamageTier = damagetier,
                SourceEntity = entity
            };

            var nearbyEntities = entity.World.GetEntitiesAround(center,range,range);

            foreach (Entity candidate in nearbyEntities)
            {
                if (candidate == entity || candidate.EntityId == player.Entity.EntityId) continue;
                if (candidate is not EntityAgent agent || !agent.Alive) continue;
                candidate.ReceiveDamage(source, damage);
                entity.Api.Logger.Notification("[Jaunt] Mounted attack hit " + agent.Code + " " + agent.EntityId + " | Damagetype: " + config.DamageType + " Tier: " + config.DamageTier);
            }
        }


        public override string PropertyName()
        {
            return "jaunt:mountedextracontrols";
        }


        // Placeholder default config for testing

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
            };

            actionConfigs[MountAction.Roar] = new MountActionConfig
            {
                Code = "Roar",
                Damage = 8f,
                DamageRange = 3.5f,
                DamageDelay = 0.3f,
                Animation = "attack",
                AnimationDelay = 0.2f,
                Sound = "game:sounds/creature/hooved/generic/sniff",
                SoundDelay = 0.4f,
                Volume = 1f,
                Cooldown = 2.5f,
                DamageType = "BluntAttack",
                DamageTier = 2,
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
                DamageType = "PiercingAttack",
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
                DamageTier = 4,
            };

            ResolveAnimationMetadata();
        }

        private void ResolveAnimationMetadata()
        {
            var animations = entity.Properties.Client?.AnimationsByMetaCode;

            foreach (var config in actionConfigs.Values)
            {
                if (string.IsNullOrEmpty(config.Animation))
                    continue;

                if (animations != null &&
                    animations.TryGetValue(config.Animation, out var metadata))
                {
                    config.AnimationMetaData = metadata.Clone();
                    config.AnimationMetaData.ClientSide = true;
                    config.AnimationMetaData.SupressDefaultAnimation = true;
                }
                else
                {
                    entity.Api.Logger.Warning(
                        "[Jaunt] Animation metadata not found: " + config.Animation
                    );
                }
            }
        }
    }
}