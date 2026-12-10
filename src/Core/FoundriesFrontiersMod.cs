using System;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Server;
using Vintagestory.API.Client;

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
        private HarmonyLib.Harmony harmony;
        private const string HarmonyId = "foundriesfrontiers.caravanraft";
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

            // The trader stall's messages (E19). Both sides, same order.
            api.Network.RegisterChannel(VillageRegistry.StallChannel)
                .RegisterMessageType<StallOffer>()
                .RegisterMessageType<StallAction>();

            // Caravan members into their own raft's seats (E19). Both sides.
            // Once per process: single player runs both sides in one, and Dispose unpatches by id.
            if (!HarmonyLib.Harmony.HasAnyPatches(HarmonyId))
            {
                harmony = new HarmonyLib.Harmony(HarmonyId);
                CaravanRaftSeatPatch.Apply(harmony);
            }

            // Must be registered on both sides - the client builds the entity too.
            api.RegisterEntity("FFVillager", typeof(FFVillager));
            api.RegisterEntityBehaviorClass("ffchatter", typeof(EntityBehaviorVillagerChatter));

            // Blocks. Both sides again: the client needs the class to draw and describe it.
            //
            // **Namespaced, because the engine's class registry is one flat dictionary for
            // every mod and a second registration silently replaces the first.** A plain
            // "Storehouse" is a name another mod could easily use, and whichever loaded
            // last would own every storehouse block in the world.
            api.RegisterBlockClass(ModId + ".BlockVillageCairn", typeof(BlockVillageCairn));
            api.RegisterBlockClass(ModId + ".BlockStorehouse", typeof(BlockStorehouse));
            RegisterBlockEntity(api, "VillageCairn", typeof(BlockEntityVillageCairn));
            RegisterBlockEntity(api, "Storehouse", typeof(BlockEntityStorehouse));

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
            Vintagestory.GameContent.AiTaskRegistry.Register<AiTaskVillagerClayPit>("ffclaypit");
            Vintagestory.GameContent.AiTaskRegistry.Register<AiTaskVillagerDepart>("ffdepart");
            Vintagestory.GameContent.AiTaskRegistry.Register<AiTaskVillagerBuilder>("ffbuilder");
            Vintagestory.GameContent.AiTaskRegistry.Register<AiTaskVillagerPaver>("ffpaver");
            Vintagestory.GameContent.AiTaskRegistry.Register<AiTaskVillagerHealer>("ffhealer");
            Vintagestory.GameContent.AiTaskRegistry.Register<AiTaskVillagerFireTender>("fffiretender");
            Vintagestory.GameContent.AiTaskRegistry.Register<AiTaskVillagerHearthTender>("ffhearth");
            Vintagestory.GameContent.AiTaskRegistry.Register<AiTaskVillagerSmith>("ffsmith");
            Vintagestory.GameContent.AiTaskRegistry.Register<AiTaskVillagerCaravan>("ffcaravan");
            Vintagestory.GameContent.AiTaskRegistry.Register<AiTaskVillagerStall>("ffstall");
            Vintagestory.GameContent.AiTaskRegistry.Register<AiTaskVillagerCourier>("ffcourier");
            Vintagestory.GameContent.AiTaskRegistry.Register<AiTaskVillagerGuard>("ffguard");
            Vintagestory.GameContent.AiTaskRegistry.Register<AiTaskVillagerWarmUp>("ffwarmup");
            Vintagestory.GameContent.AiTaskRegistry.Register<AiTaskVillagerConvalesce>("ffconvalesce");
            Vintagestory.GameContent.AiTaskRegistry.Register<AiTaskVillagerTailor>("fftailor");
            Vintagestory.GameContent.AiTaskRegistry.Register<AiTaskVillagerPreserver>("ffpreserver");
            Vintagestory.GameContent.AiTaskRegistry.Register<AiTaskVillagerFetchTool>("fffetchtool");
        }

        /// <summary>
        /// Registers a block entity class under its namespaced name, and under the bare
        /// name it had before, so that existing saves still load.
        ///
        /// The class name is written into the chunk beside each block entity, so a
        /// storehouse saved as "Storehouse" is looked up by that name on load, and with no
        /// mapping the engine throws it away along with the village's goods. The old name
        /// goes in first and only if nobody else holds it. The namespaced one goes in last
        /// because the engine keeps the most recent name for a type, and that is the name
        /// every save from now on is written under, so an old storehouse is rewritten
        /// under the new name the next time its chunk saves.
        ///
        /// The check only sees mods that started before this one. A mod that registers the
        /// same bare name later takes it over without any warning here, and then an old
        /// save's storehouse loads as that mod's class. Nothing in the API can prevent that;
        /// it only matters for a save made before the rename, and only with such a mod.
        /// </summary>
        private void RegisterBlockEntity(ICoreAPI api, string legacyName, Type type)
        {
            Type holder = api.ClassRegistry.GetBlockEntity(legacyName);
            if (holder == null)
            {
                api.RegisterBlockEntityClass(legacyName, type);
            }
            else if (holder != type)
            {
                api.Logger.Warning(
                    "{0} Another mod already registers a block entity called '{1}' ({2}). A {1} saved "
                    + "by an older Foundries & Frontiers will load as that mod's class, not ours.",
                    LogPrefix, legacyName, holder.FullName);
            }

            api.RegisterBlockEntityClass(ModId + "." + legacyName, type);
        }

        private GuiDialogStall stallDialog;

        public override void StartClientSide(ICoreClientAPI capi)
        {
            base.StartClientSide(capi);
            IClientNetworkChannel channel = capi.Network.GetChannel(VillageRegistry.StallChannel);
            channel?.SetMessageHandler<StallOffer>(offer =>
            {
                if (offer.Closed)
                {
                    if (stallDialog?.IsOpened() == true && stallDialog.TraderId == offer.TraderId) stallDialog.TryClose();
                    if (!string.IsNullOrEmpty(offer.Message)) capi.TriggerIngameError(this, "ffstall", offer.Message);
                    return;
                }
                if (stallDialog?.IsOpened() == true && stallDialog.TraderId == offer.TraderId) { stallDialog.Update(offer); return; }
                stallDialog?.TryClose();
                stallDialog = new GuiDialogStall(capi, channel, offer);
                stallDialog.TryOpen();
            });
        }

        public override void StartServerSide(ICoreServerAPI sapi)
        {
            base.StartServerSide(sapi);

            // Block ids belong to one world and the remap's lookup table does not, so it
            // starts every server empty. Without this a player who leaves to the menu and
            // loads a different world gets the first world's blocks built into the
            // second one's houses.
            MaterialRemap.Reset();
            SafeDrops.Reset();
            LandClaims.Start(sapi);
            this.sapi = sapi;

            // First, so the file has the startup lines too.
            FFLog.Start(sapi, Mod.Info.Version);

            Log("Foundries & Frontiers {0} starting (game {1})",
                Mod.Info.Version, GameVersion.ShortGameVersion);

            DevCommands.Register(sapi, this);

            Log("Ready. /ff status, /ff spawn, /ff trades registered.");
        }

        public override void Dispose()
        {
            // The claim snapshot holds the last world's claims. A player who leaves to the
            // menu and loads another world must not have the first world's claims answer.
            if (sapi != null) LandClaims.Stop();
            if (sapi != null) FFLog.Stop();
            harmony?.UnpatchAll(HarmonyId);
            if (sapi != null) VillageRegistry.ServerMayBoard = null;
            base.Dispose();
        }
    }
}
