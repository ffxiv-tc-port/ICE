using Dalamud.Game.ClientState.Conditions;
using ECommons.GameHelpers;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Component.GUI;
using ICE.Config;
using ICE.Ui.DebugWindowTabs;
using ICE.Utilities.Cosmic_Helper;
using ICE.Utilities.GatheringHelper;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection.Metadata.Ecma335;
using System.Text;
using System.Threading.Tasks;
using static ECommons.UIHelpers.AddonMasterImplementations.AddonMaster;

namespace ICE.Scheduler.Tasks
{
    internal static class Task_DualClass
    {
        private static FishingDebug _fishingDebug = null;

        public static void Enqueue()
        {
            Task_CheckScore.Enqueue();
            P.TaskManager.Enqueue(() => CheckMaterials(), "Checking status for dual craft missions", Utils.TaskConfig);
        }

        private static unsafe bool? CheckMaterials()
        {
            if (P.Artisan.IsBusy())
            {
                if (EzThrottler.Throttle("Waiting for artisan to finish making macro's...", 3000))
                    IceLogging.Debug("Waiting for artisan to finish making macros");

                return false;
            }

            const string handle = "[Task_DualClass | Check Materials]";

            // 🔴 底下有兩條破壞性出口（「沒箱子了 → AbandonMission + Tasks.Clear()」、
            //    「材料不夠 → Tasks.Clear() + 切去採集」），兩條都只看 GetItemCount 的結果。
            //    傳送／換區途中那個 API 一律回 0，於是「身上有材料」跟「現在讀不到」
            //    會得到一模一樣的結論。
            if (!PlayerHelper.InventoryReadable())
            {
                if (EzThrottler.Throttle("ICE: dualclass inventory unreadable log", 5000))
                    IceLogging.Info("玩家目前處於傳送／讀取中，暫停雙職業材料檢查" +
                                    "（此時道具數量讀出來會全是 0，會被誤判成沒材料）。", handle);
                return false;
            }

            // SheetMissionDict 沒有 key 0，而遊戲端取消任務時 CurrentLunarMission 就是 0。
            if (SchedulerMain.CurrentMissionUnavailable(handle, out var mission))
                return true;

            var id = CosmicHelper.CurrentLunarMission;

            // MissionConfig 的鍵集合跟 SheetMissionDict 不一樣（前者被 MissionTimer 按需補上），
            // 所以「任務在 SheetMissionDict 裡」不代表「它也在 MissionConfig 裡」，要分開守。
            if (!C.MissionConfig.TryGetValue(id, out var missionConfig))
            {
                IceLogging.ChatError($"任務 {id} 沒有對應的 MissionConfig，雙職業流程無法判斷回報條件。", "[ICE]");
                SchedulerMain.AbortToStateCheck();
                return true;
            }

            var crafterJobId = mission.Jobs.Where(x => CosmicHelper.CrafterJobList.Contains(x)).FirstOrDefault();
            var gatheringJobId = mission.Jobs.Where(x => CosmicHelper.GatheringJobList.Contains(x)).FirstOrDefault();

            // Should only be one of these existing here for dual crafts.
            var mainCraft = mission.Crafts_Main.Values.FirstOrDefault();
            var recipeId = mission.Crafts_Main.Keys.FirstOrDefault();
            var itemId = mainCraft.ItemId;

            var gatherProfileId = missionConfig.GProfileId;
            var dualCraftAmount = DualCraftAmount(mainCraft, missionConfig);

            foreach (var requiredItem in mainCraft.RequiredItems)
            {
                uint crateId = 48233;

                var materialItemId = requiredItem.Key;
                var amountNeeded = requiredItem.Value;

                if (materialItemId == crateId && PlayerHelper.GetItemCount(crateId, out var crateAmount) && crateAmount == 0)
                {
                    // This means we've ran out of crates. Going to just exit out and abandon
                    SchedulerMain.State = IceState.AbandonMission;
                    P.TaskManager.Tasks.Clear();
                    IceLogging.Info("We've ran out of crates. Proceeding to turnin/abandon mission");
                    return true;
                }
                else
                {
                    amountNeeded = MaterialNeeded(mainCraft, amountNeeded, dualCraftAmount);

                    if (PlayerHelper.GetItemCount(materialItemId, out var gatherAmount) && gatherAmount < amountNeeded)
                    {
                        // We don't have enough to craft. So going to actually exit out and enter the gathering state.
                        IceLogging.Info("We don't have enough to craft the dual class item, so proceeding to gather");
                        P.TaskManager.Tasks.Clear();
                        P.TaskManager.Insert(() => CheckGatheringState(), "Checking the current state of gathering");
                        return true;
                    }
                }
            }

            // If we've gotten this far. That means that we *-should-* be able to craft
            // Order of operations will be:
            // 1: If we're in the middle of a gathering node, need to exit out of it and wait for us to not be gathering/busy
            // 2: Swap to the crafter (if we're not there already)
            // 3: Tell Artisan to craft
            // 4: Wait for Artisan to not be busy

            if (Svc.Condition[ConditionFlag.Gathering])
            {
                if (GenericHelpers.TryGetAddonByName("Gathering", out AtkUnitBase* gather) && GenericHelpers.IsAddonReady(gather))
                {
                    // -1 是關窗：關閉中的那幾幀 IsAddonReady 仍過、本步每幀重跑，500ms 節流不是防護。擋下＝這一幀不送。
                    if (EzThrottler.Throttle("Closing Gathering Window")
                        && AddonPressGuard.TryBeginPress("雙職業：關閉採集視窗", "Gathering", gather, AddonPressGuard.BuildPressKey(true, -1)))
                        ECommons.Automation.Callback.Fire(gather, true, -1);
                }
                else if (Player.JobId == 18)
                {
                    StopFishing();
                }
                return false;
            }

            if (Player.JobId != crafterJobId)
            {
                if (EzThrottler.Throttle("Swapping to crafter job"))
                    GearsetHandler.TaskClassChange((Job)crafterJobId);
                return false;
            }

            // 前一次要求製作完全沒有進展時的退避期（同 Task_Craft.CheckMaterials）。
            if (!CraftProgressGuard.MayAttemptNow(out var waitSeconds))
            {
                if (EzThrottler.Throttle("ICE: dualclass craft backoff log", 5000))
                    IceLogging.Info(
                        $"上一次要求 Artisan 製作沒有任何進展（連續第 {CraftProgressGuard.ConsecutiveFailures} 次），"
                        + $"退避中，還要等 {waitSeconds:0.0} 秒。", "[Task_DualClass: Check Craft State]");
                return false;
            }

            // 坐騎上開工遊戲會拒絕；等滿上限仍下不來就不送，Arm 過的這一輪照「沒有進展」走斷路器。
            var dismounted = Utils.DismountBeforeCraft("[Task_DualClass: Dismount]");
            if (dismounted == false)
                return false;

            if (PlayerHelper.GetItemCount(itemId, out var count) && count < dualCraftAmount)
            {
                // We have enough to craft. Telling it to craft the item... x amount of times
                CraftProgressGuard.Arm(recipeId, itemId, mainCraft.RequiredItems);
                if (dismounted == true)
                    CosmicCraftHandback.SendCraft(recipeId, dualCraftAmount);
                P.TaskManager.Tasks.Clear();
                InsertArtisanWait();
                IceLogging.Info($"Told artisan to craft {dualCraftAmount} of the following recipe: {recipeId}");
                return true;
            }
            else
            {
                // We have enough for atleast 1 more craft, telling artisan to craft. Uno mas.
                CraftProgressGuard.Arm(recipeId, itemId, mainCraft.RequiredItems);
                if (dismounted == true)
                    CosmicCraftHandback.SendCraft(recipeId, 1);
                P.TaskManager.Tasks.Clear();
                InsertArtisanWait();
                IceLogging.Info($"Told Artisan to craft 1 item of the following recipe: {recipeId}");
                return true;
            }
        }

        private const uint CrateItemId = 48233;

        /// <summary>這一輪要做幾個成品：金／自動交件 3、銀 2；手上已經有那麼多就只再做 1。</summary>
        private static int DualCraftAmount(CosmicHelper.CraftingInfo mainCraft, MissionSettings missionConfig)
        {
            var amount = 3;
            if (missionConfig.TurninGold || missionConfig.AutoTurnin)
                amount = 3;
            else if (missionConfig.TurninSilver)
                amount = 2;
            if (PlayerHelper.GetItemCount(mainCraft.ItemId, out var craftAmount) && craftAmount >= amount)
                amount = 1;
            return amount;
        }

        private static int MaterialNeeded(CosmicHelper.CraftingInfo mainCraft, int perCraft, int dualCraftAmount)
            => PlayerHelper.GetItemCount(mainCraft.ItemId, out var mainItemCount) && mainItemCount < dualCraftAmount
                ? perCraft * dualCraftAmount
                : perCraft;

        /// <summary>
        /// 採集點上「還缺、而且這個點採得到」的第一項素材所在的格，<paramref name="remaining"/>＝還缺幾個（份數規則同 <see cref="CheckMaterials"/>）。
        /// 找不到時退回第一格、<paramref name="remaining"/> 為 null，原因寫進 <paramref name="source"/>。
        /// </summary>
        private static Gathering.GatheredItem? PickDualTargetSlot(Gathering.GatheredItem[] slots, CosmicHelper.CosmicInfo mission,
                                                                  out int? remaining, out string source)
        {
            remaining = null;
            var first = slots.FirstOrDefault(x => x.ItemID != 0);
            var mainCraft = mission.Crafts_Main.Values.FirstOrDefault();
            if (mainCraft == null || !C.MissionConfig.TryGetValue(CosmicHelper.CurrentLunarMission, out var missionConfig))
            {
                source = $"找不到配方或任務設定，退回第一格 {first?.ItemID ?? 0}";
                return first;
            }

            var amount = DualCraftAmount(mainCraft, missionConfig);
            bool anyShort = false;
            foreach (var (materialId, perCraft) in mainCraft.RequiredItems)
            {
                if (materialId == CrateItemId || !PlayerHelper.GetItemCount(materialId, out var have))
                    continue;
                var need = MaterialNeeded(mainCraft, perCraft, amount);
                if (have >= need)
                    continue;
                anyShort = true;
                var slot = slots.FirstOrDefault(x => x.ItemID == materialId);
                if (slot == null)
                    continue;
                remaining = need - have;
                source = $"素材 {materialId}";
                return slot;
            }
            source = (anyShort ? "缺的素材不在這個點" : "素材已足夠") + $"，退回第一格 {first?.ItemID ?? 0}";
            return first;
        }

        private static unsafe bool? CheckGatheringState()
        {
            string handle = "[Task_DualClass | Check Gather State]";

            IceLogging.Debug("Starting 'Check Gather State'");

            if (SchedulerMain.CurrentMissionUnavailable(handle, out var mission))
                return true;

            var crafterJobId = mission.Jobs.Where(x => CosmicHelper.CrafterJobList.Contains(x)).FirstOrDefault();
            var gatheringJobId = mission.Jobs.Where(x => CosmicHelper.GatheringJobList.Contains(x)).FirstOrDefault();

            if (Svc.Condition[ConditionFlag.Crafting] || (Svc.Condition[ConditionFlag.PreparingToCraft]))
            {
                if (GenericHelpers.TryGetAddonByName("WKSRecipeNotebook", out AtkUnitBase* moonCraft) && GenericHelpers.IsAddonReady(moonCraft))
                {
                    // -1 是關窗：關閉中的那幾幀仍會進來。擋下＝這一幀不送，照舊 return false。
                    if (EzThrottler.Throttle("Exiting out of the gathering state")
                        && AddonPressGuard.TryBeginPress("雙職業：關閉宇宙製作筆記", "WKSRecipeNotebook", moonCraft, AddonPressGuard.BuildPressKey(true, -1)))
                        ECommons.Automation.Callback.Fire(moonCraft, true, -1);
                }
                return false;
            }
            else if (GenericHelpers.TryGetAddonMaster<Gathering>("Gathering", out var gatheringAddon))
            {
                IceLogging.Info($"We're currently in the middle of gathering, so going to just swap over to interacting with the gathering node", handle);
                // 要帶 Utils.TaskConfig（與 Task_Gather.Enqueue() 一致）：
                // 採一個點（含技能、暈眩、GP 等待）超過 30 秒很常見。
                P.TaskManager.Enqueue(() => GatheringInteraction(), "Interacting with the gathering node", Utils.TaskConfig);
                return true;
            }
            else if (Player.JobId != gatheringJobId)
            {
                if (EzThrottler.Throttle("Swapping to crafter job"))
                    GearsetHandler.TaskClassChange((Job)gatheringJobId);
                return false;
            }
            else if (Player.JobId == 16 || Player.JobId == 17)
            {
                bool selfRepairGather = C.SelfRepairGather && !Task_Repair.SelfRepairGaveUp && PlayerHelper.NeedsRepair(C.RepairPercent);

                if (selfRepairGather)
                {
                    IceLogging.Info("You have enabled self repair, and you are need in repair. throwing in task to repair self", handle);
                    P.TaskManager.EnqueueMulti
                    (
                        new(Task_Repair.OpenSelfRepair, "Opening the self repair window", Utils.TaskConfig),
                        new(Task_Repair.SelfRepair, "Executing the self repair", Utils.TaskConfig),
                        new(Task_Repair.CloseRepair, "Closing Self Repair", Utils.TaskConfig)
                    );
                }

                // Us getting here means that we're fresh into the node gathering. So just going to queue up the rest of the gathering process.
                IceLogging.Info("You've gotten to this point so. Queueing up checking the gathering location, pathing to node, and navmesh movement", handle);
                // PathandCheckNode 是 vnav 走去採集點，分鐘級。預設 30 秒 + AbortOnTimeout
                // 會在半路把整個佇列清掉（含後面的採集步驟），而且不留任何訊息。
                P.TaskManager.Enqueue(() => Task_Gather.CheckCurrentLocation(), "Checking Gathering Location Info", Utils.TaskConfig);
                P.TaskManager.Enqueue(() => Task_Gather.PathandCheckNode(), "Pathing to the gathering node", Utils.TaskConfig);
                return true;
            }
            else if (Player.JobId == 18)
            {
                IceLogging.Info("We're on a fishing job, so going fishing.", handle);
                bool selfRepairGather = C.SelfRepairGather && !Task_Repair.SelfRepairGaveUp && PlayerHelper.NeedsRepair(C.RepairPercent);

                if (selfRepairGather)
                {
                    IceLogging.Info("You have enabled self repair, and you are need in repair. throwing in task to repair self", "[Task_DualClass | Check Gather State]");
                    P.TaskManager.EnqueueMulti
                    (
                        new(Task_Repair.OpenSelfRepair, "Opening the self repair window", Utils.TaskConfig),
                        new(Task_Repair.SelfRepair, "Executing the self repair", Utils.TaskConfig),
                        new(Task_Repair.CloseRepair, "Closing Self Repair", Utils.TaskConfig)
                    );
                }

                // 要帶 Utils.TaskConfig（與 Task_Fishing.Enqueue() 的 FishingCheck 一致）：
                // 等咬鉤本來就會連續回 false 好幾分鐘。
                P.TaskManager.Enqueue(() => FishingCheck(), "Checking to see what to fish for", Utils.TaskConfig);
                return true;
            }

            return false;
        }

        private static bool? WaitingForArtisan()
        {
            if (!P.Artisan.IsBusy())
            {
                IceLogging.Info("Artisan is no longer running, continuing the process");

                return CraftProgressGuard.FinishArtisanWait("[Task_DualClass: Waiting For Artisan]", clearQueue: true);
            }
            else
            {
                if (Svc.Condition[ConditionFlag.ExecutingCraftingAction])
                {
                    // Need to add a timer check here. Make it configuarable maybe... 10s?
                    // If the timer exceeds 10 seconds, then that means we're stuck in an animation lock
                    // then need to cancel them all and just force abandon lock failsafe
                }
                CosmicHelper.OpenMissionInfoWhileCrafting();
            }
            return false;
        }
        private static void InsertArtisanWait()
        {
            P.TaskManager.Insert(() => WaitingForArtisan(), "Waiting for artisan to finish", Utils.TaskConfig);
        }

        #region Gathering

        public static unsafe bool? GatheringInteraction()
        {
            if (SchedulerMain.CurrentMissionUnavailable("[Task_DualClass | Gathering Interaction]", out var missionInfo))
                return true;

            bool collectableItem = missionInfo.Attributes.HasFlag(MissionAttributes.Collectables);
            bool reduceItems = missionInfo.Attributes.HasFlag(MissionAttributes.ReducedItems);
            // MissionConfig 的鍵集合跟 SheetMissionDict 不同，要分開守；查不到就退回預設採集設定檔。
            var configId = C.MissionConfig.TryGetValue(CosmicHelper.CurrentLunarMission, out var gatherMissionConfig)
                ? gatherMissionConfig.GProfileId
                : 0;
            // GatherProfiles 也要 TryGetValue：設定檔裡沒有 0 號採集設定檔（使用者刪掉、或設定檔壞掉）時
            // 直接索引就是 KeyNotFoundException。同 Task_Gather 的處置。
            if (!C.GatherProfiles.TryGetValue(configId, out var gatherConfig) &&
                !C.GatherProfiles.TryGetValue(0, out gatherConfig))
            {
                IceLogging.ChatError("找不到任何可用的採集設定檔（連預設的 0 號都沒有），無法自動採集。", "[ICE]");
                SchedulerMain.AbortToStateCheck();
                return true;
            }
            var profileId = C.GatherProfiles.ContainsKey(configId) ? configId : 0;
            Mission_Settings.SyncSkillUseMission(CosmicHelper.CurrentLunarMission);

            var gathActions = GatheringUtil.GathActionDict;

            var collectorBuffs = GatheringUtil.GathCollectableBuffs;
            var collectorAction = GatheringUtil.GathCollectableActions;
            var jobId = Player.JobId;

            if (P.Navmesh.IsRunning())
            {
                if (EzThrottler.Throttle("Stopping navmesh, cause we shouldn't be running here"))
                    P.Navmesh.Stop();
            }

            if (Svc.Condition[ConditionFlag.Gathering])
            {
                // This should always be true while either
                // -> Enter gathering window
                // -> Using Actions
                // -> Gathering item
                // -> Exiting the gathering state.

                if (!Svc.Condition[ConditionFlag.ExecutingGatheringAction])
                {
                    // We don't want to try and execute another action while we're currently in the middle of one

                    if (GenericHelpers.TryGetAddonMaster<Gathering>("Gathering", out var gather) && gather.IsAddonReady)
                    {
                        // this is the first window that you see. 
                        if (gather.CurrentIntegrity != 0)
                        {
                            var slots = gather.GatheredItems;
                            var targetSlot = PickDualTargetSlot(slots, missionInfo, out var remainingNeeded, out var slotSource);
                            int boonChance = targetSlot?.BoonChance ?? 0;
                            GatherSkillDiag.Begin("雙職業", CosmicHelper.CurrentLunarMission, missionInfo.Attributes, profileId, gatherConfig, PlayerHelper.GetGp(),
                                                  targetSlot?.GatherChance ?? 0, boonChance, gather.CurrentIntegrity != gather.TotalIntegrity, slotSource, remainingNeeded, slots);
                            foreach (var action in Mission_Settings.SkillUseAmount)
                            {
                                var key = action.Key;
                                var amount = action.Value;
                                bool missingDur = gather.CurrentIntegrity != gather.TotalIntegrity;

                                bool useBuff = Task_Gather.CanUseGatheringAction(key, profileId, missingDur, boonChance, remainingNeeded);
                                if (EzThrottler.Throttle($"Checking buff: {key}"))
                                {
                                    IceLogging.Debug($"Action name: {key} | Using? {useBuff}");
                                }
                                if (useBuff)
                                {
                                    if (EzThrottler.Throttle($"Using Gathering Action: {key}"))
                                    {
                                        IceLogging.Debug($"Using the following action: {key} in full durability section", debugOnly: true);
                                        var actionId = gathActions[key].ClassAction[jobId].ActionId;
                                        var gpBefore = PlayerHelper.GetGp();
                                        GatherSkillDiag.Record(key, gpBefore, ActionManager.Instance()->UseAction(ActionType.Action, actionId));
                                        Mission_Settings.SkillUseAmount[key] += 1;
                                    }
                                    return false;
                                }
                            }

                            if (EzThrottler.Throttle("Gathering item for score"))
                            {
                                // if we're here, then we just need to gather for score. So... gathering for score lol
                                // 採集窗按後不關（直到耐久歸 0），屬多次互動窗：逃生口 15 幀，key 帶道具 ID。
                                var scoreItem = gather.GatheredItems.Where(x => x.ItemID != 0).FirstOrDefault();
                                if (AddonPressGuard.TryBeginPress("雙職業：為分數採集", "Gathering", gather, $"Gather|{scoreItem.ItemID}", AddonPressGuard.RoutineRePressEscapeFrames))
                                    scoreItem.Gather();
                            }
                        }
                        else
                        {
                            // No more integrity is left, time to just wait for you to stop gathering
                        }
                    }
                }
                else
                {
                    P.TaskManager.Insert(() => WaitToGather());
                    return true;
                }
            }
            else
            {
                // No longer gathering an item. Time to check current state
                GatherSkillDiag.Flush();
                return true;
            }

            return false;
        }
        private static bool? WaitToGather()
        {
            if (!Svc.Condition[ConditionFlag.ExecutingGatheringAction])
            {
                IceLogging.Info("No longer executing a gathering action", "[Task Gather: Wait To Gather]");
                return true;
            }

            return false;
        }

        #endregion

        #region Fishing

        private static unsafe bool? FishingCheck()
        {
            string handle = "[Dual Class: Fishing Check]";

            if (_fishingDebug == null)
            {
                _fishingDebug = new FishingDebug();
            }

            // 跟 Task_Fishing.FishingCheck() 同形狀：底下會直接解參考任務資料，
            // 而遊戲端隨時可能把任務取消掉（CurrentLunarMission 變 0）。
            if (SchedulerMain.CurrentMissionUnavailable(handle, out var currentMission))
                return true;

            if (CosmicHelper.CurrentBait == 0)
            {
                if (EzThrottler.Throttle("Equipping bait"))
                {
                    var presetBait = PresetBaitPlans.PreferredInitialBait(CosmicHelper.CurrentLunarMission, handle);
                    if (presetBait != 0)
                    {
                        P.AutoHook.TrySwapBait(presetBait);
                        if (EzThrottler.Throttle("ICE: dualclass bait equip log", 5000))
                            IceLogging.Info($"目前沒有掛餌，要求裝上 preset 指定的起始餌 {presetBait}。", handle);
                        return false;
                    }

                    foreach (var bait in GatheringUtil.MoonBaits)
                    {
                        foreach (var baitId in bait.Value)
                        {
                            if (PlayerHelper.GetItemCount(baitId, out var count) && count > 0)
                            {
                                // 見 AutoHookIPC.TrySwapBait 的註解：不要直接叫 SwapBaitById，
                                // 使用者的 AutoHook 可能還沒更新到有那支端點的版本。
                                P.AutoHook.TrySwapBait(baitId);
                                if (EzThrottler.Throttle("ICE: dualclass bait equip log", 5000))
                                    IceLogging.Info($"目前沒有掛餌，要求裝上餌 ID {baitId}（{bait.Key}）。", handle);
                                return false;
                            }
                        }
                    }
                }
                return false;
            }
            else if (!Svc.Condition[ConditionFlag.Gathering])
            {
                if (!_fishingDebug.IsFishable())
                {
                    if (_fishingDebug.FindFishableLocation(out var fishablePos, searchSteps: 64))
                    {
                        IceLogging.Info("We're not in a fishable spot, so going to face one", handle);
                        P.TaskManager.Tasks.Clear();
                        P.TaskManager.Enqueue(() => Task_Fishing.FacePosition(fishablePos.Value));
                        return true;
                    }
                    else
                    {
                        IceLogging.Debug("Our current fishing position isn't viable. So going to move to the next fishing spot");
                        var flag = currentMission.MapPosition;
                        var territoryId = currentMission.TerritoryId;

                        var nextFishingSpot = Task_Fishing.GetNextFishingSpot(territoryId, flag, Player.Position);
                        if (nextFishingSpot != null)
                        {
                            IceLogging.Info($"We found another fishing spot to move to! {nextFishingSpot.FishingSpot} | moving to it");
                            P.TaskManager.Tasks.Clear();
                            // 同 Task_Fishing：vnav 移動是分鐘級，不能吃 30 秒的預設逾時。
                            P.TaskManager.Enqueue(() => Task_Fishing.InitiateMoving(nextFishingSpot.FishingSpot), "Vnav moving to fishing", Utils.TaskConfig);
                            return true;
                        }
                    }
                }
                else if (EzThrottler.Throttle("Starting to fish", 1000))
                {
                    IceLogging.Debug("Telling it to start fishing", handle);
                    ActionManager.Instance()->UseAction(ActionType.Action, 289);
                }
                return false;
            }
            else
            {
                // Means we are fishing, all we need to do is enable autohook then wait for us to get the amount of fish we need
                P.AutoHook.BorrowEnabled(handle);
                IceLogging.Info("We're starting to fish. So kicking it over to checking the fish items", handle);
                P.TaskManager.Insert(() => CheckItems(), "Checking for items to meet the quantity set", Utils.TaskConfig);
                return true;
            }
        }

        private static unsafe bool? CheckItems()
        {
            string handle = "[Dual Class: Check Items]";

            if (!Svc.Condition[ConditionFlag.Gathering])
            {
                IceLogging.Info("We've stopped fishing for some reason... going to go back and check if we have enough of the materials, or just ran out of bait", handle);
                P.TaskManager.Tasks.Clear();
                return true;
            }
            else
            {
                // Currently in the middle of gathering here. Going to check for just general item progress.
                if (SchedulerMain.CurrentMissionUnavailable(handle, out var mission))
                    return true;

                if (!C.MissionConfig.TryGetValue(CosmicHelper.CurrentLunarMission, out var missionConfig))
                {
                    IceLogging.ChatError($"任務 {CosmicHelper.CurrentLunarMission} 沒有對應的 MissionConfig，" +
                                         "無法判斷要收集幾個道具。", "[ICE]");
                    SchedulerMain.AbortToStateCheck();
                    return true;
                }

                if (EzThrottler.Throttle("Checking for current item count"))
                {
                    var mainCraft = mission.Crafts_Main.Values.FirstOrDefault();

                    // Need to really figure out what all we need... 
                    // If going for gold, should really only need x3 of the item
                    // If going for silver, should really only need x2 of the item
                    // Once we get the initial multiplier amount, should only go for x1 more for the crafts

                    var itemAmount = 1;
                    if (missionConfig.TurninGold || missionConfig.AutoTurnin)
                    {
                        // Currently, gold needs x3 of the items
                        itemAmount = 3;
                    }
                    else if (missionConfig.TurninSilver)
                    {
                        // Currently, silver needs x2 of the items
                        itemAmount = 2;
                    }
                    if (PlayerHelper.GetItemCount(mainCraft.ItemId, out var craftAmount) && craftAmount >= itemAmount)
                    {
                        // Anything extra after we initial crafts, really just want to only craft x1
                        itemAmount = 1;
                    }
                    if (EzThrottler.Throttle("Item Multiplier Amount", 5000))
                    {
                        IceLogging.Info($"[Fishing] Item Multiplier: {itemAmount}", handle ,debugOnly: true);
                    }

                    foreach (var requiredItem in mainCraft.RequiredItems)
                    {
                        uint crateId = 48233;
                        var materialItemId = requiredItem.Key;
                        var amountNeeded = requiredItem.Value;
                        if (materialItemId == crateId) continue;
                        amountNeeded = amountNeeded * itemAmount; // This is to make sure the multiplier is there if needing to craft multiple (aka if 7 * 3 for gold)

                        if (PlayerHelper.GetItemCount(materialItemId, out var mainItemCount) && mainItemCount < amountNeeded)
                        {
                            if (EzThrottler.Throttle("Item Count Checker", 5000))
                            {
                                IceLogging.Debug($"We still need {materialItemId}, so still fishing", handle);
                            }
                        }
                        else
                        {
                            IceLogging.Info($"Current Amount: {mainItemCount} | Amount needed: {amountNeeded} is complete", debugOnly: true);
                            StopFishing();
                        }
                    }
                }

                return false;
            }
        }

        public static unsafe void StopFishing()
        {
            if (EzThrottler.Throttle("Telling it to stop fishing"))
            {
                ActionManager.Instance()->UseAction(ActionType.Action, 299);
            }
        }

        #endregion
    }
}