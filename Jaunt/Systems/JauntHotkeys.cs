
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

namespace Jaunt.Systems
{

    public class JauntHotkeySystem : ModSystem
    {
        public ICoreClientAPI capi { get; private set; }
        public override void StartClientSide(ICoreClientAPI api)
        {
            capi = api;

            api.Input.RegisterHotKey("jauntToggleRaycasting", "Toggle mount raycasting", GlKeys.J, HotkeyType.CharacterControls);
            api.Input.SetHotKeyHandler("jauntToggleRaycasting", key => ToggleMountSetting(MountSetting.Raycasting));

            api.Input.RegisterHotKey("jauntTogglePathFollow", "Toggle mount PathFollow", GlKeys.K, HotkeyType.CharacterControls);
            api.Input.SetHotKeyHandler("jauntTogglePathFollow", key => ToggleMountSetting(MountSetting.PathFollow));  

    
            api.Input.RegisterHotKey("jauntMountedAttack","Mounted Attack", GlKeys.G, HotkeyType.CharacterControls);
            api.Input.SetHotKeyHandler("jauntMountedAttack",key => OnHotKeyMountAction(MountAction.Attack));

            api.Input.RegisterHotKey("jauntMountedRoar","Mounted Roar", GlKeys.R, HotkeyType.CharacterControls);
            api.Input.SetHotKeyHandler("jauntMountedRoar",key => OnHotKeyMountAction(MountAction.Roar));

            api.Input.RegisterHotKey("jauntMountedSkill1","Mounted Skill 1", GlKeys.Z, HotkeyType.CharacterControls);
            api.Input.SetHotKeyHandler("jauntMountedSkill1",key => OnHotKeyMountAction(MountAction.Special1));

            api.Input.RegisterHotKey("jauntMountedSkill2","Mounted Skill 2", GlKeys.V, HotkeyType.CharacterControls);
            api.Input.SetHotKeyHandler("jauntMountedSkill2",key => OnHotKeyMountAction(MountAction.Special2));

        }
        public enum MountSetting
        {
            Raycasting, // toggles all raycasting features on and off
            PathFollow // toggles following paths on and off while Raycasting is active
        }

        private bool OnHotKeyMountAction(MountAction action)
        {
            EntityPlayer player = capi.World.Player.Entity;
            EntityAgent mount = player.MountedOn?.Entity as EntityAgent;
            var riderid = player.EntityId;

            if (mount == null) return false;

            EntityBehaviorJauntMountedExtraControls controls =
                mount.GetBehavior<EntityBehaviorJauntMountedExtraControls>();

            if (controls == null) return false;

            controls.ExecuteAction(action,riderid);

            return true;
        }

        private bool ToggleMountSetting(MountSetting setting)
        {
            EntityPlayer player = capi.World.Player.Entity;
            EntityAgent mount = player.MountedOn?.Entity as EntityAgent;

            if (mount == null) return false;

            EntityBehaviorJauntRayCasting raycasting = mount.GetBehavior<EntityBehaviorJauntRayCasting>();

            if (raycasting == null) return false;

            //string settingName;
            bool enabled;

            switch (setting)
            {
                case MountSetting.Raycasting:
                    raycasting.ToggleRaycasting();
                    //settingName = "Mount Collision Avoidance";
                    enabled = raycasting.RayCastPlayerToggle;
                    break;

                case MountSetting.PathFollow:
                    raycasting.TogglePathFollow();
                    //settingName = "Mount Path Follow";
                    enabled = raycasting.PathFollowPlayerToggle;
                    break;

                default:
                    return false;
            }

            return true;
        }
    }
}
