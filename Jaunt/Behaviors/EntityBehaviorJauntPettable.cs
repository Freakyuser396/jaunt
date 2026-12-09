using Vintagestory.API;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

#nullable disable

namespace Jaunt.Behaviors
{
    public class EntityBehaviorJauntPettable : EntityBehavior, IPettable
    {
        long lastPetTotalMs;
        float petDurationS;
        string petAnim;
        float petStartTime;
        bool animstarted;
        double petRange;

        public EntityBehaviorJauntPettable(Entity entity) : base(entity)
        {
        }

        public override void Initialize(EntityProperties properties, JsonObject attributes)
        {
            base.Initialize(properties, attributes);

            petAnim = attributes["petAnim"].AsString();
            petStartTime = attributes["petStartTime"].AsFloat(0.6f);
            petRange = attributes["petRange"].AsDouble(5f);

            if (entity.World.Side == EnumAppSide.Server)
            {
                int generation = entity.WatchedAttributes.GetInt("generation", 0);
                if (generation >= attributes["minGeneration"].AsInt(1))
                {
                    EntityBehaviorTaskAI taskAi = entity.GetBehavior<EntityBehaviorTaskAI>();
                    taskAi.TaskManager.OnShouldExecuteTask += TaskManager_OnShouldExecuteTask;
                }
            }
        }


        private bool TaskManager_OnShouldExecuteTask(IAiTask task)
        {
            if (petDurationS >= petStartTime) return false;
            else return true;
        }

        public override void OnInteract(EntityAgent byEntity, ItemSlot itemslot, Vec3d hitPosition, EnumInteractMode mode, ref EnumHandling handled)
        {
            base.OnInteract(byEntity, itemslot, hitPosition, mode, ref handled);

            if (byEntity is EntityPlayer && byEntity.Controls.RightMouseDown && byEntity.RightHandItemSlot.Empty && byEntity.Pos.DistanceTo(entity.Pos) < petRange)
            {
                if (entity.World.ElapsedMilliseconds - lastPetTotalMs < 500)
                {
                    petDurationS += (entity.World.ElapsedMilliseconds - lastPetTotalMs) / 1000f;
                }
                else petDurationS = 0;

                lastPetTotalMs = entity.World.ElapsedMilliseconds;

                if (petDurationS >= petStartTime && entity.World.Side == EnumAppSide.Server)
                {
                    AiTaskManager tmgr = entity.GetBehavior<EntityBehaviorTaskAI>().TaskManager;
                    tmgr.StopTask(typeof(AiTaskWander));
                    tmgr.StopTask(typeof(AiTaskSeekEntity));
                    tmgr.StopTask(typeof(AiTaskGotoEntity));
                }
                if (petDurationS >= petStartTime && !animstarted)
                {
                    entity.World.Logger.Notification("[Jaunt] Entity {0} started getting pet",entity.Code);
                    if (petAnim != null)
                    {
                        entity.AnimManager.StartAnimation(petAnim);
                        animstarted = true;
                    }
                entity.WatchedAttributes.SetLong("TaskTargetEntity",byEntity?.EntityId ?? 0);
                }
            }
            else petDurationS = 0;
        }

        public override void OnGameTick(float deltaTime)
        {
            if (entity.World.ElapsedMilliseconds - lastPetTotalMs > 400)
            {
                LogPetDuration();
                petDurationS = 0;
            }

            base.OnGameTick(deltaTime);
        }
        private void LogPetDuration()
        {
            if (petDurationS > 0)
            {
                entity.World.Logger.Notification("[Jaunt] Entity {0} was petted for {1:F2} seconds",entity.Code,petDurationS);
                entity.WatchedAttributes.SetLong("TaskTargetEntity", 0);
                petDurationS = 0;

                if (petAnim != null)
                {
                    entity.AnimManager.StopAnimation(petAnim);
                    animstarted = false;
                }
            }
        }
        public override string PropertyName()
        {
            return "jaunt:pettable";
        }

        public bool CanPet(Entity byEntity)
        {
            return true;
        }
    }
}