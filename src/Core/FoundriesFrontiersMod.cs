using System;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Server;

namespace FoundriesFrontiers
{
    /// <summary>
    /// Root mod system. Owns startup, class registration and logging.
    /// Everything else hangs off this.
    /// </summary>
    public class FoundriesFrontiersMod : ModSystem
    {
        public const string ModId = "foundriesfrontiers";
        public const string LogPrefix = "[F&F]";

        /// <summary>
        /// When on, every villager's floating tag is replaced with its live state.
        /// The cheapest possible debug overlay: no client code, no renderer, and it
        /// works over the network for free because nametags already sync.
        /// </summary>
        public bool DebugLabels;

        private ICoreAPI api;
        private ICoreServerAPI sapi;

        public void Log(string message, params object[] args)
        {
            api?.Logger?.Notification(LogPrefix + " " + (args.Length == 0 ? message : string.Format(message, args)));
        }

        public void Warn(string message, params object[] args)
        {
            api?.Logger?.Warning(LogPrefix + " " + (args.Length == 0 ? message : string.Format(message, args)));
        }

        public override void Start(ICoreAPI api)
        {
            base.Start(api);
            this.api = api;

            // Before anything else - other systems read config during their own startup.
            FFConfig.Load(api);

            // Must be registered on both sides - the client builds the entity too.
            api.RegisterEntity("FFVillager", typeof(FFVillager));
            api.RegisterEntityBehaviorClass("ffchatter", typeof(EntityBehaviorVillagerChatter));

            // Blocks. Both sides again: the client needs the class to draw and describe it.
            api.RegisterBlockClass("BlockVillageCairn", typeof(BlockVillageCairn));
            api.RegisterBlockEntityClass("VillageCairn", typeof(BlockEntityVillageCairn));
            api.RegisterBlockClass("BlockStorehouse", typeof(BlockStorehouse));
            api.RegisterBlockEntityClass("Storehouse", typeof(BlockEntityStorehouse));

            // Our AI tasks. Registered by code so entity JSON can reference them,
            // which keeps tuning in data rather than requiring a rebuild.
            Vintagestory.GameContent.AiTaskRegistry.Register<AiTaskVillagerLoiter>("ffloiter");
            Vintagestory.GameContent.AiTaskRegistry.Register<AiTaskVillagerGoto>("ffgoto");
            Vintagestory.GameContent.AiTaskRegistry.Register<AiTaskVillagerReturnHome>("ffhome");
            Vintagestory.GameContent.AiTaskRegistry.Register<AiTaskVillagerSleep>("ffsleep");
            Vintagestory.GameContent.AiTaskRegistry.Register<AiTaskVillagerWander>("ffwander");
            Vintagestory.GameContent.AiTaskRegistry.Register<AiTaskVillagerReact>("ffreact");

            // The producing jobs. All four are the same work loop with different answers
            // to what counts as a target, so a villager only ever runs the one whose
            // trade matches theirs and the rest cost a field comparison to refuse.
            Vintagestory.GameContent.AiTaskRegistry.Register<AiTaskVillagerLumberjack>("fflumberjack");
            Vintagestory.GameContent.AiTaskRegistry.Register<AiTaskVillagerFarmer>("fffarmer");
            Vintagestory.GameContent.AiTaskRegistry.Register<AiTaskVillagerHerder>("ffherder");
            Vintagestory.GameContent.AiTaskRegistry.Register<AiTaskVillagerForager>("ffforager");
            Vintagestory.GameContent.AiTaskRegistry.Register<AiTaskVillagerDigger>("ffdigger");
            Vintagestory.GameContent.AiTaskRegistry.Register<AiTaskVillagerQuarrier>("ffquarry");
            Vintagestory.GameContent.AiTaskRegistry.Register<AiTaskVillagerMiner>("ffminer");
            Vintagestory.GameContent.AiTaskRegistry.Register<AiTaskVillagerBuilder>("ffbuilder");
            Vintagestory.GameContent.AiTaskRegistry.Register<AiTaskVillagerFetchTool>("fffetchtool");
        }

        public override void StartServerSide(ICoreServerAPI sapi)
        {
            base.StartServerSide(sapi);

            // Block ids belong to one world and the remap's lookup table does not, so it
            // starts every server empty. Without this a player who leaves to the menu and
            // loads a different world gets the first world's blocks built into the
            // second one's houses.
            MaterialRemap.Reset();
            this.sapi = sapi;

            Log("Foundries & Frontiers {0} starting (game {1})",
                Mod.Info.Version, GameVersion.ShortGameVersion);

            DevCommands.Register(sapi, this);

            Log("Ready. /ff status, /ff spawn, /ff trades registered.");
        }
    }
}
