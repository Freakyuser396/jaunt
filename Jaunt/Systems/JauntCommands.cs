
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

    public class JauntCommandSystem : ModSystem
    {
        public ICoreClientAPI capi { get; private set; }
        public enum XpCommand
        {
            Add,
            Set,
            Get
        }
        public override void StartClientSide(ICoreClientAPI api)
        {
            capi = api;

            api.ChatCommands.Create("jaunt").WithDescription("Jaunt Commands").RequiresPlayer()

                .BeginSubCommand("rayrender").WithDescription("Toggles ray rendering").HandleWith((args) =>
                    {
                        ClientJauntSettings.RayRendering = !ClientJauntSettings.RayRendering;
                        return TextCommandResult.Success("Ray rendering: " + (ClientJauntSettings.RayRendering ? "ON" : "OFF"));
                    })
                .EndSubCommand()   

                .BeginSubCommand("steeringassist").WithDescription("Toggles steering assist across mounts").HandleWith((args) =>
                    {
                        ClientJauntSettings.SteeringAssist = !ClientJauntSettings.SteeringAssist;
                        return TextCommandResult.Success("Steering Assist: " + (ClientJauntSettings.SteeringAssist ? "ON" : "OFF"));
                    })
                .EndSubCommand();
        }
        public override void StartServerSide(ICoreServerAPI api)
        {

            api.ChatCommands.Create("jauntxp").WithDescription("Jaunt Commands").RequiresPrivilege(Privilege.gamemode).RequiresPlayer()

                    .BeginSubCommand("add")
                        .WithArgs(api.ChatCommands.Parsers.Double("amount"))
                        .HandleWith(args => HandleRidingXp(args, XpCommand.Add))
                    .EndSubCommand()

                    .BeginSubCommand("set")
                        .WithArgs(api.ChatCommands.Parsers.Double("amount"))
                        .HandleWith(args => HandleRidingXp(args, XpCommand.Set))
                    .EndSubCommand()

                    .BeginSubCommand("get")
                        .HandleWith(args => HandleRidingXp(args, XpCommand.Get))
                    .EndSubCommand();

        }

        private TextCommandResult HandleRidingXp(TextCommandCallingArgs args,XpCommand command)
        {
            EntityPlayer player = args.Caller.Player.Entity;
            EntityAgent mount = player.MountedOn?.Entity as EntityAgent;

            if (mount == null)
                return TextCommandResult.Error("You must be riding a mount.");

            var ridingXp = mount.GetBehavior<EntityBehaviorJauntRidingExperience>();

            if (ridingXp == null)
                return TextCommandResult.Error("This mount does not have riding XP.");

            if (command == XpCommand.Get)
            {
                return TextCommandResult.Success(
                    $"Riding XP: {ridingXp.TotalXp:F2} | Level: {ridingXp.Level}"
                );
            }

            double amount = (double)args[0];

            if (double.IsNaN(amount) || double.IsInfinity(amount))
                return TextCommandResult.Error("Invalid XP amount.");

            switch (command)
            {
                case XpCommand.Add:
                    ridingXp.GiveXp(amount);
                    break;

                case XpCommand.Set:
                    if (amount < 0)
                        return TextCommandResult.Error("XP cannot be negative.");

                    ridingXp.SetXp(amount);
                    break;
            }

            return TextCommandResult.Success(
                $"Riding XP: {ridingXp.TotalXp:F2} | Level: {ridingXp.Level}"
            );
        }
    }
}
