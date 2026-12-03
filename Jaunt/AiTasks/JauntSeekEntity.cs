
using Jaunt.Behaviors;
using Jaunt.Entities;
using System;
using System.Runtime.CompilerServices;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;


namespace Jaunt.AiTasks
{
    public class AiTaskJauntSeekEntity : AiTaskSeekEntity, IJauntTargetSource
    {
        public AiTaskJauntSeekEntity(EntityAgent entity,JsonObject taskConfig,JsonObject aiConfig) : base(entity, taskConfig, aiConfig)
        {
        }

        public Entity CurrentTarget => targetEntity;
        public override void StartExecute()
        {
            base.StartExecute();
            entity.WatchedAttributes.SetLong("TaskTargetEntity",targetEntity?.EntityId ?? 0);
        }

        public override void FinishExecute(bool cancelled)
        {
            base.FinishExecute(cancelled);
            entity.WatchedAttributes.SetLong("TaskTargetEntity", 0);
        }
    }
}