using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Jaunt;
using Jaunt.Behaviors;
using Jaunt.Entities;
using Jaunt.AiTasks;
using Vintagestory.Client.NoObf;
using Cairo;
using Vintagestory.API.Server;
using Vintagestory.API.Util;
using ProtoBuf;
using System.Collections;
using HarmonyLib;


#nullable disable

namespace Jaunt.Behaviors
{

    [ProtoContract]
    public class Packet_TargetUpdate
    {
        [ProtoMember(1)]
        public long TargetEntityId;

        [ProtoMember(2)]
        public int TargetType;

        [ProtoMember(3)]
        public float FollowTime;
    }


#region TargetType
    public class TargetTypeConfig
    {
        public TargetType Type { get; set; }
        public AssetLocation Sound { get; set; }
        public AnimationMetaData Animation { get; set; }
        public float FollowTimeMult { get; set; }
        public float Priority { get; set; }
    }       
    public enum TargetType
    {
        None,
        AnyCreature,
        Preferred,
        Priority,
        AnyPlayer,
        OwnedPlayer,
        Item,
        Food,
        TaskTarget
    }
#endregion TargetType
    public class EntityBehaviorJauntLookAt : EntityBehavior
    {
        public EntityBehaviorJauntLookAt(Entity entity) : base(entity)
        {
            TargetTypeConfigs = new List<TargetTypeConfig>();
        }
        public override string PropertyName() => "jaunt:lookat";

#region References
        private EntityBehaviorRideable rideable;
        private EntityBehaviorOwnable ownable;

        private AnimationMetaData yawAnimation;
        private AnimationMetaData pitchAnimation;

        public List<TargetTypeConfig> TargetTypeConfigs { get; private set; }
        private Dictionary<string, int> lookedAtTargets = new();
        private const string LookedAtTargetsKey = "JauntLookedAtTargets";

#endregion References
#region Configuration

        private float targetSearchInterval;
        private float targetSearchRange;
        private string[] preferredTargets = Array.Empty<string>();
        private string[] priorityTargets = Array.Empty<string>();

        private float targetValidationInterval;
        private string[] stopTrackingAnimations = Array.Empty<string>();

        private float minFollowTime;
        private float maxFollowTime;
        private float followTargetCooldown = 15f;

        private string yawAnimCode;
        private string pitchAnimCode;
        private float maxLookYaw;
        private float maxLookPitch;
        private float lookAnimationSpeed = 1f;
        private float maxTurnAngleRad = GameMath.TWOPI;

#endregion Configuration
#region Runtime State

        public TargetType currentTargetType = TargetType.None;
        private Entity targetEntity;
        private long lastTaskTargetId;

        private float targetSearchTimer;
        private float targetValidationTimer;
        private int nearbyCreatures;

        private float currentFollowTime;
        private float followTimerServer;

        private float followTimerClient;
        private Dictionary<long, float> targetCooldowns = new();

        private float centerFrame;
        private float frameRange;
        private float spawnAngleRad;

        private const int PacketTargetUpdate = 1001;
        private long syncedTargetEntityId;

        float attentionSpan;
        float nervousness;
        float personalityMultiplier = 0.5f;
        float persfollowtime;
        float perstargetrange;

#endregion Runtime State
#region Initialize

         public override void Initialize(EntityProperties properties, JsonObject attributes)
        {
            base.Initialize(properties, attributes);
            LoadTargetTypeConfigs(attributes);

            if (attributes.KeyExists("preferredTargets"))
            {
                preferredTargets = attributes["preferredTargets"].AsArray<string>() ?? Array.Empty<string>();
            }
            if (attributes.KeyExists("priorityTargets"))
            {
                priorityTargets = attributes["priorityTargets"].AsArray<string>() ?? Array.Empty<string>();
            }            

            preferredTargets = PreparePatterns(preferredTargets);
            priorityTargets = PreparePatterns(priorityTargets);

            if (attributes.KeyExists("stopTrackingAnimations"))
            {
                stopTrackingAnimations = attributes["stopTrackingAnimations"].AsArray<string>() ?? Array.Empty<string>();
            }

            targetSearchInterval = attributes["targetSearchInterval"].AsFloat(1f);
            targetValidationInterval = attributes["targetValidationInterval"].AsFloat(0.5f);
            targetSearchRange = attributes["targetSearchRange"].AsFloat(12f);

            maxLookYaw = attributes["maxLookYaw"].AsFloat(45f) * GameMath.DEG2RAD;
            maxLookPitch = attributes["maxLookPitch"].AsFloat(45f) * GameMath.DEG2RAD;
            yawAnimCode = attributes["yawAnimCode"].AsString("left-right");
            pitchAnimCode = attributes["pitchAnimCode"].AsString("up-down");
            lookAnimationSpeed = attributes["lookAnimationSpeed"].AsFloat(1f);

            minFollowTime = attributes["minFollowTime"].AsFloat(5f);
            maxFollowTime = attributes["maxFollowTime"].AsFloat(10f);
            followTargetCooldown = attributes["followTargetCooldown"].AsFloat(15f);

            float lookAnimLength = attributes["lookAnimLength"].AsFloat(60f);
            centerFrame = lookAnimLength / 2;
            frameRange = centerFrame - 1;

            targetSearchTimer = (entity.EntityId % 100) / 100f * targetSearchInterval;
            
            spawnAngleRad = entity.Pos.Yaw;
            rideable = entity.GetBehavior<EntityBehaviorRideable>();
            ownable = entity.GetBehavior<EntityBehaviorOwnable>();

            yawAnimation = new AnimationMetaData()
                {
                    Code = yawAnimCode,
                    Animation = yawAnimCode,
                    StartFrameOnce = centerFrame,
                    EaseInSpeed = 1f,
                    EaseOutSpeed = 1f,
                    ClientSide = true,
                }.Init();

            pitchAnimation = new AnimationMetaData()
                {
                    Code = pitchAnimCode,
                    Animation = pitchAnimCode,
                    StartFrameOnce = centerFrame,
                    EaseInSpeed = 1f,
                    EaseOutSpeed = 1f,
                    ClientSide = true
                }.Init();
        }

        private static string[] PreparePatterns(string[] patterns)
        {
            if (patterns == null || patterns.Length == 0)
                return Array.Empty<string>();

            return patterns
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .ToArray();
        }
        private void LoadTargetTypeConfigs(JsonObject attributes)
        {
            TargetTypeConfigs.Clear();

            foreach (TargetType type in Enum.GetValues(typeof(TargetType)))
            {
                var defaultprio = (float)type;

                switch (type)
                {
                    case TargetType.None: defaultprio = -1; break;
                    case TargetType.TaskTarget: defaultprio = 999; break;
                }

                TargetTypeConfigs.Add(new TargetTypeConfig
                {
                    Type = type,
                    Priority = defaultprio,
                    FollowTimeMult = 1f
                });
            }

            JsonObject[] configs = attributes["targetTypeConfigs"]?.AsArray();

            if (configs == null) return;

            foreach (JsonObject config in configs)
            {
                if (!Enum.TryParse(
                    config["type"].AsString("None"),
                    true,
                    out TargetType type))
                {
                    continue;
                }

                TargetTypeConfig targetConfig = GetTargetTypeConfig(type);

                targetConfig.Priority = config["priority"].AsFloat(targetConfig.Priority);
                targetConfig.FollowTimeMult = config["followTimeMultiplier"].AsFloat(targetConfig.FollowTimeMult);
                string sound = config["sound"].AsString(null);

                if (!string.IsNullOrWhiteSpace(sound))
                {
                    targetConfig.Sound = AssetLocation.Create(sound);
                }

                string animation = config["animation"].AsString(null);

                if (!string.IsNullOrWhiteSpace(animation) && animation != "none")
                {
                    targetConfig.Animation = new AnimationMetaData
                    {
                        Code = animation,
                        Animation = animation,
                        ClientSide = true,
                        SupressDefaultAnimation = true
                    }.Init();
                }
            }
        }

        private TargetTypeConfig GetTargetTypeConfig(TargetType type)
        {
            return TargetTypeConfigs.Find(config => config.Type == type);
        }

        private float GetPriority(TargetType type)
        {
            return GetTargetTypeConfig(type)?.Priority ?? float.NegativeInfinity;

        }

        private void LoadLookedAtTargets()
        {
            lookedAtTargets.Clear();

            ITreeAttribute tree = entity.WatchedAttributes.GetTreeAttribute(LookedAtTargetsKey);

            if (tree == null) return;

            foreach (var val in tree)
            {
                lookedAtTargets[val.Key] = tree.GetInt(val.Key);
            }
        }

        public override void AfterInitialized(bool onFirstSpawn)
        {
            base.AfterInitialized(onFirstSpawn);

            if (onFirstSpawn)
            {
                attentionSpan = (float)new Random().NextDouble();
                nervousness = (float)new Random().NextDouble();

                entity.WatchedAttributes.SetFloat("JauntAttentionSpan", attentionSpan);
                entity.WatchedAttributes.SetFloat("JauntNervousness", nervousness);
            }
            else
            {
                attentionSpan = entity.WatchedAttributes.GetFloat("JauntAttentionSpan");
                nervousness = entity.WatchedAttributes.GetFloat("JauntNervousness");
            }

            persfollowtime = GetPersonalityMultiplier(attentionSpan);
            perstargetrange = GetPersonalityMultiplier(nervousness);

            LoadLookedAtTargets();
        }

        private float GetPersonalityMultiplier(float value)
        {
            return Math.Max(0.1f, 1f + (value - 0.5f) * 2f * personalityMultiplier);
        }


#endregion Initialize
#region OnGameTick

        private float targetCheckTimer;
        public void CheckTarget(float deltaTime)
        {
            targetCheckTimer += deltaTime;

            if (targetCheckTimer >= 1f)
            {
                targetCheckTimer = 0f;

                if (entity is EntityFlyingAgent customEntity)
                {
                    customEntity.UpdateCurrentTarget();
                    var target = customEntity.CurrentTarget;

                //    if (target != null)entity.Api.Logger.Notification($"Current target: {target.Code} (Entity ID: {target.EntityId})");
                }
            }
        }

        public override void OnGameTick(float dt)
        {
            base.OnGameTick(dt);

    //        if (entity.World.Side.IsServer()) 
    //        CheckTarget(dt);

            if (!entity.Alive)
                {
                    if (entity.World.Side.IsServer())
                    {
                        if (targetEntity != null || currentTargetType != TargetType.None)
                        {
                            ClearTarget();
                        }
                    }
                    else
                    {
                        UpdateLookAnimation(0f, yawAnimCode);
                        UpdateLookAnimation(0f, pitchAnimCode);
                    }

                    return;
                }

            if (entity.World.Side.IsServer())
            {
                targetSearchTimer += dt;
                targetValidationTimer += dt;

                if (targetValidationTimer >= targetValidationInterval)
                {
                    targetValidationTimer -= targetValidationInterval;

                    if (targetCooldowns.Count > 0)
                    {
                        UpdateFollowCooldown();
                    }

                    UpdateTaskTarget();

                    if (currentTargetType != TargetType.None && currentTargetType != TargetType.OwnedPlayer && currentTargetType != TargetType.TaskTarget)
                    {
                        UpdateFollowTimer();
                    }

                    if (targetEntity != null)
                    {
                        if (!IsTargetStillValid(targetEntity,currentTargetType) || StopOnAnimation())
                        {
                            ClearTarget();
                        }
                        else FindTarget();
                    }
                }

                if (targetEntity == null && targetSearchTimer >= targetSearchInterval)
                {
                    targetSearchTimer -= targetSearchInterval;
                    if (StopOnAnimation()) return;
                    FindTarget();
                }
            }
            
            else if (entity.World.Side.IsClient())
            {

                if (targetEntity == null && syncedTargetEntityId != 0)
                {
                    targetEntity = entity.World.GetEntityById(syncedTargetEntityId);
                }

                if (currentTargetType != TargetType.None)
                {
                    followTimerClient += dt;
                }
                else followTimerClient = 0;

                if (targetEntity == null)
                {
                    UpdateLookAnimation(0f, yawAnimCode);
                    UpdateLookAnimation(0f, pitchAnimCode);
                    return;
                }

                CalculateTargetPos();
            }
        }


        public void UpdateFollowTimer()
        {
            followTimerServer += targetValidationInterval;

            if (followTimerServer >= currentFollowTime)
            {
                targetCooldowns[targetEntity.EntityId] = followTargetCooldown * persfollowtime;
                ClearTarget();
            }
        }

        private readonly List<long> expiredCooldowns = new();

        public void UpdateFollowCooldown()
        {
            expiredCooldowns.Clear();

            foreach (var pair in targetCooldowns)
            {
                float remaining = pair.Value - targetValidationInterval;

                if (remaining <= 0)
                {
                    expiredCooldowns.Add(pair.Key);
                }
                else
                {
                    targetCooldowns[pair.Key] = remaining;
                }
            }

            foreach (long id in expiredCooldowns)
            {
                targetCooldowns.Remove(id);
            }
        }

#endregion  OnGameTick

        private void SyncTarget()
        {
            if (!entity.World.Side.IsServer()) return;

            var packet = new Packet_TargetUpdate
            {
                TargetEntityId = targetEntity?.EntityId ?? 0,
                TargetType = (int)currentTargetType,
                FollowTime = currentFollowTime
            };

            DebugLog(
                $"Sending packet | PacketID={PacketTargetUpdate} | " +
                $"TargetID={packet.TargetEntityId} | " +
                $"Type={(TargetType)packet.TargetType} | " +
                $"FollowTime={packet.FollowTime:F2}"
            );

            ((IServerNetworkAPI)entity.Api.Network).BroadcastEntityPacket(
                entity.EntityId,
                PacketTargetUpdate,
                SerializerUtil.Serialize(packet)
            );
        }

        public override void OnReceivedServerPacket(int packetid, byte[] data, ref EnumHandling handled)
        {
            if (packetid != PacketTargetUpdate) return;

            handled = EnumHandling.Handled;
            var packet = SerializerUtil.Deserialize<Packet_TargetUpdate>(data);

            if (packet == null) return;

            DebugLog(
                $"Received packet | PacketID={packetid} | " +
                $"TargetID={packet.TargetEntityId} | " +
                $"Type={(TargetType)packet.TargetType} | " +
                $"FollowTime={packet.FollowTime:F2}"
            );

            bool targetChanged =
                syncedTargetEntityId != packet.TargetEntityId ||
                currentTargetType != (TargetType)packet.TargetType;

            if (targetChanged)
            {
                followTimerClient = 0;
            }

            syncedTargetEntityId = packet.TargetEntityId;

            currentTargetType = (TargetType)packet.TargetType;
            currentFollowTime = packet.FollowTime;
//            followTimerServer = 0;

            targetEntity = syncedTargetEntityId == 0
                ? null
                : entity.World.GetEntityById(syncedTargetEntityId);

            DebugLog(
                $"Applied packet | SyncedTargetID={syncedTargetEntityId} | " +
                $"ResolvedTargetID={targetEntity?.EntityId.ToString() ?? "NULL"} | " +
                $"CurrentType={currentTargetType}"
            );

            if (targetChanged && currentTargetType != TargetType.None)
            {
                TargetTypeConfig config = GetTargetTypeConfig(currentTargetType);

                if (config?.Sound != null)
                {
                    entity.World.PlaySoundAt(
                        config.Sound,
                        entity.Pos.X,
                        entity.Pos.Y,
                        entity.Pos.Z,
                        null, false, 32, 1
                    );
                }

                if (config?.Animation != null)
                {
                    entity.AnimManager?.TryStartAnimation(config.Animation);
                }
            }
        }

#region Target Validation

        public bool StopOnAnimation()
        {
            if (entity.AnimManager == null) return false;

            foreach (string animCode in stopTrackingAnimations)
            {
                if (entity.AnimManager.IsAnimationActive(animCode)) return true;
            }

            return false;
        }      
        private bool IsTargetStillValid(Entity candidate, TargetType type)
        {
            if (candidate == null) return false;
            if (!candidate.Alive) return false;

            if (type != TargetType.TaskTarget && entity.Pos.SquareDistanceTo(candidate.Pos) > targetSearchRange * targetSearchRange * 1.2 * perstargetrange)
                return false;

            if (rideable?.AnyMounted() == true)
                {
                    if (rideable.Controller != null && candidate.EntityId == rideable.Controller.EntityId)
                    {
                        return false;
                    }
                }

            return true;
        }

#endregion Target Validation
#region Target Updates



        private void SetTarget(Entity candidate, TargetType type)
        {
            if (candidate == null) return;
            if (targetEntity == candidate && currentTargetType == type) return;
            if (targetEntity != candidate || currentTargetType != type) followTimerServer = 0;

            RecordLookedAt(candidate);

            DebugLog(
                $"SetTarget | OldTarget={targetEntity?.EntityId.ToString() ?? "none"} | " +
                $"NewTarget={candidate.EntityId} | " +
                $"OldType={currentTargetType} | NewType={type}"
            );

            targetEntity = candidate;
            currentTargetType = type;

            int seed = (int)(entity.EntityId + candidate.EntityId + entity.World.ElapsedMilliseconds);

            Random random = new Random(seed);

            float randomFactor = (float)random.NextDouble();

            TargetTypeConfig config = GetTargetTypeConfig(currentTargetType);
            float typeFollowTimeMult = config.FollowTimeMult;

            currentFollowTime = (minFollowTime + randomFactor * (maxFollowTime - minFollowTime)) * typeFollowTimeMult * persfollowtime;
            
            DebugLog(
                $"Target accepted | TargetID={targetEntity.EntityId} | " +
                $"Type={currentTargetType} | " +
                $"FollowTime={currentFollowTime:F2}"
            );
            
            SyncTarget();

        }

        private int GetLookCount(Entity candidate)
        {
            if (candidate == null) return 0;

            string key = GetTargetKey(candidate);
            ITreeAttribute tree = entity.WatchedAttributes.GetTreeAttribute(LookedAtTargetsKey);

            if (tree == null) return 0;
            return tree.GetInt(key);
        }

        private void RecordLookedAt(Entity candidate)
        {
            string key = GetTargetKey(candidate);

            if (lookedAtTargets.TryGetValue(key, out int count))
                lookedAtTargets[key] = count + 1;
            else
                lookedAtTargets[key] = 1;

            SaveLookedAtTarget(key);
        }

        private static string GetTargetKey(Entity candidate)
        {
            if (candidate is EntityPlayer player)
                return "player_" + player.PlayerUID;

            return "entity_" + candidate.EntityId;
        }
        private void SaveLookedAtTarget(string key)
        {
            ITreeAttribute tree = entity.WatchedAttributes.GetOrAddTreeAttribute(LookedAtTargetsKey);
            tree.SetInt(key, lookedAtTargets[key]);
            entity.WatchedAttributes.MarkPathDirty(LookedAtTargetsKey);
        }



        public void UpdateTaskTarget()
        {
            long id = entity.WatchedAttributes.GetLong("TaskTargetEntity");
            if (id == lastTaskTargetId) return;

            lastTaskTargetId = id;
            Entity target = id == 0 ? null : entity.World.GetEntityById(id);

            if (IsTargetStillValid(target,TargetType.TaskTarget))
                SetTarget(target, TargetType.TaskTarget);
            else if (currentTargetType == TargetType.TaskTarget)
            {
                ClearTarget();
            }
        }

        private void ClearTarget()
        {
            targetEntity = null;
            currentTargetType = TargetType.None;
            followTimerServer = 0;
            currentFollowTime = 0;
            SyncTarget();
        }


#endregion Target Updates
#region Target Discovery

        private void FindTarget()
        {
            if (currentTargetType == TargetType.TaskTarget) return;

            float actualSearchRange = targetSearchRange * perstargetrange;
            double maxDistanceSq = actualSearchRange * actualSearchRange;

            var entityPos = entity.Pos;
            double entityX = entityPos.X;
            double entityY = entityPos.Y;
            double entityZ = entityPos.Z;

            var nearbyEntities = entity.World.GetEntitiesAround(
                entityPos.XYZ,
                actualSearchRange,
                actualSearchRange
            );

            Entity bestCandidate = null;
            TargetType bestType = TargetType.None;

            float currentPriority = currentTargetType == TargetType.None ? float.NegativeInfinity : GetPriority(currentTargetType);
            float bestPriority = float.NegativeInfinity;

            double bestDistance = double.MaxValue;

            bool hasRider = rideable?.AnyMounted() == true;
            Entity rider = hasRider ? rideable.Controller : null;

//            DebugLog($"FindTarget | HasRider={hasRider} | " + $"RiderID={rider?.EntityId.ToString() ?? "none"}");

            string ownerId = ownable != null ? entity.WatchedAttributes.GetTreeAttribute("ownedby")?.GetString("uid"): null;

            nearbyCreatures = 0;

            foreach (Entity candidate in nearbyEntities)
            {   
                nearbyCreatures++;

                if (candidate == null) continue;
                if (candidate.EntityId == entity.EntityId) continue;
                if (!candidate.Alive) continue;
                if (candidate.Code == null) continue;

                if (targetCooldowns.ContainsKey(candidate.EntityId)) continue;

                double dx = candidate.Pos.X - entityX;
                double dy = candidate.Pos.Y - entityY;
                double dz = candidate.Pos.Z - entityZ;

                double distance = dx * dx + dy * dy + dz * dz;
                if (distance >= maxDistanceSq) continue;

                TargetType candidateType = GetCandidateType(candidate, ownerId, rider);

                if (candidateType == TargetType.None) continue;

                float candidatePriority = GetPriority(candidateType);
                if (candidatePriority <= currentPriority) continue;
                if (candidatePriority < bestPriority) continue;

                if (candidatePriority == bestPriority && distance >= bestDistance) continue;

                bestCandidate = candidate;
                bestType = candidateType;
                bestPriority = candidatePriority;
                bestDistance = distance;

            }

            if (bestCandidate == null) return;
            SetTarget(bestCandidate, bestType);
        }

        private TargetType GetCandidateType(Entity candidate, string ownerId, Entity rider)
        {
            if (candidate is EntityItem entityItem)
            {
            if (IsFood(entityItem))return TargetType.Food;
            else return TargetType.Item;
            }

            if (candidate is not EntityPlayer player)
            {
                if (MatchesEntityCode(candidate, priorityTargets )) return TargetType.Priority;
                else if (MatchesEntityCode(candidate, preferredTargets)) return TargetType.Preferred;
                else return  TargetType.AnyCreature;
            }

            if (rider != null)
            return player.EntityId == rider.EntityId ? TargetType.None : TargetType.AnyPlayer;

            if (ownable != null && ownerId != null)
            return player.PlayerUID == ownerId ? TargetType.OwnedPlayer : TargetType.AnyPlayer;

            return TargetType.AnyPlayer;
        }

        private static bool IsFood(EntityItem entityItem)
        {
            ItemStack stack = entityItem.Itemstack;
            if (stack?.Collectible == null)return false;
            return stack.Collectible.NutritionProps != null;
        }

        private static bool MatchesEntityCode(Entity candidate, string[] patterns)
        {
            if (candidate?.Code == null || patterns == null || patterns.Length == 0)
                return false;

            string path = candidate.Code.Path;

            foreach (string pattern in patterns)
            {
                if (path.IndexOf(pattern, StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }

            return false;
        }

#endregion Target Discovery
#region Target Position
        public void CalculateTargetPos()
        {
            
            var entityPos = entity.Pos;
            var targetPos = targetEntity.Pos;

            double dx = targetPos.X - entityPos.X;
            double dy = targetPos.Y + targetEntity.SelectionBox.Y2 - (entityPos.Y + entity.SelectionBox.Y2);
            double dz = targetPos.Z - entityPos.Z;

            float desiredYaw = (float)Math.Atan2(dx, dz);

            if (maxTurnAngleRad < GameMath.PI)
            {
                desiredYaw = GameMath.Clamp(desiredYaw, spawnAngleRad - maxTurnAngleRad, spawnAngleRad + maxTurnAngleRad);
            }

            float yawDiff = desiredYaw - entityPos.Yaw;

            while (yawDiff > GameMath.PI) yawDiff -= GameMath.TWOPI;
            while (yawDiff < -GameMath.PI) yawDiff += GameMath.TWOPI;
                
            float Absyawdiff = Math.Abs(yawDiff);
            if (Absyawdiff > 2.8 && currentTargetType != TargetType.OwnedPlayer) yawDiff = 0;


            float normalizedYaw = GameMath.Clamp(yawDiff / maxLookYaw,-1f,1f);

            double horizontalDistance = Math.Sqrt(dx * dx + dz * dz);
            float desiredPitch = (float)Math.Atan2(dy, horizontalDistance);
            float normalizedPitch = GameMath.Clamp(-desiredPitch / maxLookPitch,-1f,1f);

            UpdateLookAnimation(normalizedYaw,yawAnimCode);
            UpdateLookAnimation(normalizedPitch,pitchAnimCode); 
        }

#endregion Target Position
#region Animations

        private void StartLookAnimation(string animCode)
        {
            if (entity.AnimManager?.Animator == null) return;
            if (entity.AnimManager.IsAnimationActive(animCode)) return;

            if (animCode == pitchAnimCode) entity.AnimManager.TryStartAnimation(pitchAnimation); 
            else if (animCode == yawAnimCode) entity.AnimManager.TryStartAnimation(yawAnimation); 
            else entity.AnimManager.StartAnimation(animCode);
        }

        private void UpdateLookAnimation(float normalizedDirection, string animCode)
        {
            if (entity.AnimManager?.Animator == null) return;

            if (!entity.AnimManager.IsAnimationActive(animCode)) StartLookAnimation(animCode);

            if (entity.AnimManager.ActiveAnimationsByAnimCode.TryGetValue(animCode, out AnimationMetaData animMeta))
            {
                float targetFrame = centerFrame + normalizedDirection * frameRange;

                if (currentTargetType == TargetType.None){targetFrame = centerFrame;}

                RunningAnimation anim = entity.AnimManager?.GetAnimationState(animCode);

                if (anim == null) return;

                float currentFrame = anim.CurrentFrame;
                float frameDiff = targetFrame - currentFrame;
                float absFrameDiff = Math.Abs(frameDiff);

                float currentLookAnimSpeed = 0f;

                if (absFrameDiff > 1f)
                {
                    currentLookAnimSpeed = Math.Sign(frameDiff) * (absFrameDiff / frameRange) * lookAnimationSpeed;
                }

                animMeta.AnimationSpeed = currentLookAnimSpeed;
            }
        }


#endregion Animations
#region Information


        private void DebugLog(string message)
        {
        //    entity.Api.Logger.Notification( $"[JauntLookAt] Entity={entity.EntityId} " + $"Side={entity.World.Side} | {message}");
        }

        public override void GetInfoText(StringBuilder infotext)
        {
            if (entity.Api is not ICoreClientAPI) return;

            float followPercent = persfollowtime * 100f;
            float rangePercent = perstargetrange * 100f;

            TargetTypeConfig config = GetTargetTypeConfig(currentTargetType);

        //    infotext.AppendLine("Headtracking: " + $" FollowTime: ({followPercent:F0}%)" + $" | SearchRange: ({rangePercent:F0}%)");

            if (targetEntity != null)
            {
                float remainingFollowTime = Math.Max(0f, currentFollowTime - followTimerClient);
                double distance = Math.Sqrt(entity.Pos.SquareDistanceTo(targetEntity.Pos));
//                infotext.AppendLine($"Target Type: {currentTargetType}" + $"Prio: {config.Priority}" + $" | tracking: {targetEntity.GetName()}" + $" | distance: {distance:F1}" + $" | Time: {remainingFollowTime:F1}/{currentFollowTime:F1}s" );
            //    infotext.AppendLine($"Target Type: {currentTargetType}" + $" | Prio: {config.Priority}" + $" | Count: {GetLookCount(targetEntity)}" +  $" | tracking: {targetEntity.GetName()}" );
                infotext.AppendLine($"Target Type: {currentTargetType}" +  $" | tracking: {targetEntity.GetName()}" );
            }
        //    else infotext.AppendLine($"Target Type: {currentTargetType}");           
        }
#endregion Information
    }
}