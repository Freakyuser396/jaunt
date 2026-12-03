using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Jaunt.Entities;
using Vintagestory.API.Datastructures;
using Vintagestory.GameContent;
using Vintagestory.API.MathTools;
using System;

namespace Jaunt.Behaviors
{
    public enum MountAction
    {
        Attack,
        Roar
    }

    public class EntityBehaviorMountedExtraControls : EntityBehavior
    {
        public EntityBehaviorMountedExtraControls(Entity entity) : base(entity)
        {
        }
        public override void OnGameTick(float deltaTime)
        {
            base.OnGameTick(deltaTime);

            if (entity.Api.Side != EnumAppSide.Client) return;

            if (pendingSound != null)
            {
                soundTimer -= deltaTime;

                if (soundTimer <= 0)
                {
                    entity.World.PlaySoundAt(
                        new AssetLocation(pendingSound),
                        entity,null,true,16,volume
                    );

                    pendingSound = null;
                }
            }

            if (pendingAnimation != null)
            {
                animTimer -= deltaTime;

                if (animTimer <= 0)
                {
                    entity.StartAnimation(pendingAnimation);
                    pendingAnimation = null;
                }
            }

            if (pendingAttack)
            {
                attackTimer -= deltaTime;

                if (attackTimer <= 0)
                {
                    pendingAttack = false;
                    ExecuteAttack();
                }
            }

            if (cooldownTimer > 0)
            {
                cooldownTimer = Math.Max(0, cooldownTimer - deltaTime);
            }
        }

        public void ExecuteAction(MountAction action, long riderEntityId)
        {
            if (cooldownTimer > 0) return;

            switch (action)
            {
                case MountAction.Attack:
                    QueueAnim("attack", 0f);
                    QueueSound("game:sounds/creature/hooved/generic/sniff",1f, 0.3f);
                    QueueAttack(riderEntityId, 0.2f);
                    break;

                case MountAction.Roar:
                    QueueAnim("threaten", 0f);
                    QueueSound("bestia:sounds/griffincall", 0.1f, 1f);
                    break;
            }

            cooldownTimer = ActionCooldown;
        }

        private long currentRiderID;

        private const float AttackDamage = 8f;
        private const float AttackRadius = 3.5f;
        private const float ActionCooldown = 1.5f;
        private float cooldownTimer;

        private float soundTimer;
        private float attackTimer;
        private float animTimer;

        private string pendingSound;
        private string pendingAnimation;

        private bool pendingAttack;

        float volume = 1;

        public void QueueSound(string sound, float soundVolume, float delay = 0f)
        {
            pendingSound = sound;
            soundTimer = delay;
            volume = soundVolume;
        }

        public void QueueAnim(string animation, float delay = 0f)
        {
            pendingAnimation = animation;
            animTimer = delay;
        }

        public void QueueAttack(long riderEntityId,float delay = 0f)
        {
            pendingAttack = true;
            currentRiderID = riderEntityId;
            attackTimer = delay;
        }


        public void ExecuteAttack()
        {
        //    if (entity.Api.Side != EnumAppSide.Server) return;
            Vec3d center = entity.Pos.XYZ;


            DamageSource source = new DamageSource()
            {
                Source = EnumDamageSource.Entity,
                Type = EnumDamageType.BluntAttack,
                SourceEntity = entity
            };

            var nearbyEntities = entity.World.GetEntitiesAround(center,AttackRadius,AttackRadius);
            foreach (Entity candidate in nearbyEntities)
            {
                if (candidate == entity || candidate.EntityId == currentRiderID) continue;
                if (candidate is not EntityAgent agent || !agent.Alive) continue;
                candidate.ReceiveDamage(source, AttackDamage);
                entity.Api.Logger.Notification("[Jaunt] Mounted Attack hit " + agent.Code + " " + agent.EntityId);
                    
            }
/*
            entity.Api.World.GetEntitiesAround(
                center,
                AttackRadius,
                AttackRadius,
                target =>
                {
                    if (target == entity) return true;
                    if (target == currentRider) return true;

                    if (!(target is EntityAgent agent)) return true;
                    if (!agent.Alive) return true;

                    DamageSource source = new DamageSource()
                    {
                        Source = EnumDamageSource.Entity,
                        Type = EnumDamageType.BluntAttack,
                        SourceEntity = entity
                    };

                    agent.ReceiveDamage(source, AttackDamage);

                    return true;
                }
            );
            */
        }
        public override string PropertyName()
        {
            return "jaunt:mountedextracontrols";
        }
    }
}