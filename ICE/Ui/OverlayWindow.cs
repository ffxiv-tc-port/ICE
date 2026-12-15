using Dalamud.Game.Text;
using Dalamud.Interface;
using Dalamud.Interface.Colors;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using ECommons.GameHelpers;
using FFXIVClientStructs.FFXIV.Client.Game.WKS;
using ICE.Config;
using ICE.Utilities.Cosmic_Helper;
using ICE.Utilities.GatheringHelper;
using Lumina.Excel.Sheets;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using static ECommons.UIHelpers.AddonMasterImplementations.AddonMaster;
using AtkUnitBase = FFXIVClientStructs.FFXIV.Component.GUI.AtkUnitBase;
using AtkValueType = FFXIVClientStructs.FFXIV.Component.GUI.ValueType;
using TcUiKit;

namespace ICE.Ui
{
    internal class OverlayWindow : Window
    {
        public OverlayWindow() : base("ICE Overlay".Loc() + "###ICEOverlayWindow", ImGuiWindowFlags.AlwaysAutoResize)
        {
            P.windowSystem.AddWindow(this);

            // Do not swallow the game's ESC key while this window is focused.
            // Trade-off: ESC no longer closes this window; toggle it in ICE settings.
            RespectCloseHotkey = false;
        }

        public void Dispose()
        {
            P.windowSystem.RemoveWindow(this);
        }

        public override bool DrawConditions()
        {
            return C.ShowOverlay
                && (PlayerHelper.IsInCosmicZone());
        }

        // 狀態列只在狀態或譯文前綴換了才重組，平常每幀不配置字串。
        private IceState lastState;
        private string? lastStatePrefix;
        private string stateLine = "";

        /// <summary>
        /// 疊加層顯示用的狀態名稱。只給畫面用：IPC 對外照舊回 <c>State.ToString()</c>。
        /// 對不到的值（日後新增的列舉、旗標組合）退回列舉名。
        /// </summary>
        private static string StateDisplayName(IceState state) => state switch
        {
            IceState.Idle => "Idle".Loc(),
            IceState.Start => "Deciding next step".Loc(),
            IceState.GrabMission => "Picking up a mission".Loc(),
            IceState.ExecutingMission => "Executing mission".Loc(),
            IceState.AbandonMission => "Abandoning mission".Loc(),
            IceState.ForceTurnin => "Forcing turn-in".Loc(),
            IceState.ScoreCheck => "Checking score".Loc(),
            IceState.ManualMode => "Manual mode".Loc(),
            IceState.Waiting => "Waiting".Loc(),
            IceState.HubReturn => "Returning to base".Loc(),
            IceState.Repair => "Repairing gear".Loc(),
            IceState.Gambling => "Spinning the wheel".Loc(),
            IceState.RelicTurnin => "Turning in relic".Loc(),
            IceState.Spiritbond => "Extracting materia".Loc(),
            IceState.Shopping => "Buying from shop".Loc(),
            IceState.Craft => "Craft".Loc(),
            IceState.Gather => "Gather".Loc(),
            IceState.Fish => "Fish".Loc(),
            IceState.DualClass => "Running dual-class mission".Loc(),
            IceState.ScoringMission => "Scoring mission".Loc(),
            IceState.AnimationLock => "Waiting for animation".Loc(),
            IceState.TurninMission => "Turning in mission".Loc(),
            _ => state.ToString(),
        };

        public override void Draw()
        {
            var state = SchedulerMain.State;
            var statePrefix = "Current state: ".Loc();
            if (state != lastState || !ReferenceEquals(statePrefix, lastStatePrefix))
            {
                lastState = state;
                lastStatePrefix = statePrefix;
                stateLine = statePrefix + StateDisplayName(state);
            }
            ImGui.Text(stateLine);
            var currentMissionId = CosmicHelper.CurrentLunarMission;

            // 沒有進行中的任務就把金星通知的門閂放掉：交件／放棄之後重接**同一個**任務時，
            // 門閂若還鎖在那個 ID 上，第二趟達標就會靜默地不通知。
            if (currentMissionId == 0)
                MedalNotifier.ObserveScore(0, null, null);

            if (CosmicHelper.SheetMissionDict.TryGetValue(currentMissionId, out var missionName) && SchedulerMain.State != IceState.AbandonMission)
            {
                ImGui.Text("Current Mission: [??]".Loc(currentMissionId));
                ImGui.SameLine(0, 4);
                DrawMissionTypeTag(missionName);
                DrawUnsupportedTag(currentMissionId);
                // ⚠️ 任務名開頭夾著私用區圖示字元，ImGui 的字型畫不出來，
                //    直接畫會在名字前面多一個「�」。任務類型另外有 DrawMissionTypeTag 的標籤在，
                //    剝掉不會少掉資訊。
                ImGui.Text(GameTextUtil.StripGameIcons(missionName.Name));
                ImGui.SameLine();
                DrawMissionStatusIcons(currentMissionId);
                DrawObjectives(currentMissionId);
            }
            else
            {
                ImGui.Text("Current Mission: None".Loc());

                // 還沒接到任務時，如果排程器已經選定了要去領哪一個，就把那個目標顯示出來。
                // 標籤刻意跟「目前任務」不同，避免被誤讀成已經接了。
                var target = Task_FindMission.TargetMissionId;
                if (target != 0 && CosmicHelper.SheetMissionDict.TryGetValue(target, out var targetInfo))
                {
                    ImGui.TextColored(ImGuiColors.DalamudYellow, "Heading to pick up: [??]".Loc(target));
                    ImGui.SameLine(0, 4);
                    DrawMissionTypeTag(targetInfo);
                    DrawUnsupportedTag(target);
                    ImGui.TextColored(ImGuiColors.DalamudYellow, GameTextUtil.StripGameIcons(targetInfo.Name));
                    ImGui.SameLine();
                    DrawMissionStatusIcons(target);
                }

                DrawProvisionalWait();
            }

            DrawUnsupportedOnBoard();
#if DEBUG
            if (C.ShowDebugGatherInfo)
            {
                ImGui.Text($"Current Collectable State: {Mission_Settings.CollectableStep}");
                ImGui.Text($"Current Node Count: {Mission_Settings.nodeTotal}");
            }
#endif

            ImGuiHelpers.ScaledDummy(2);
            ImGui.Separator();
            ImGuiHelpers.ScaledDummy(2);

            // ⚠️ 區塊開關放在**查資料之前**：關掉的意思是「這一塊我不想看」，
            //    沒必要為了不畫的東西去算一次天氣預報。
            if (C.ShowOverlayWeather)
            {
                (string currentWeather, uint currentWeatherId, string nextWeather, uint nextWeatherId, string nextWeatherTime) = WeatherForecastHandler.GetNextWeather();

                if (currentWeather != null)
                {
                    ImGui.AlignTextToFramePadding();
                    ImGui.Text("Weather Forcast:".Loc());
                    Svc.Texture.TryGetFromGameIcon(currentWeatherId, out var currentWeatherIcon);
                    ImGui.SameLine(0, 2);
                    ImGui.Image(currentWeatherIcon.GetWrapOrEmpty().Handle, new Vector2(23, 23));
                    if (ImGui.IsItemHovered())
                    {
                        ImGui.BeginTooltip();
                        ImGui.Text($"{currentWeather}");
                        ImGui.EndTooltip();
                    }
                    ImGui.SameLine(0, 2);
                    ImGui.AlignTextToFramePadding();
                    ImGuiEx.Icon(FontAwesomeIcon.LongArrowAltRight);
                    Svc.Texture.TryGetFromGameIcon(nextWeatherId, out var nextWeatherIcon);
                    ImGui.SameLine(0, 2);
                    ImGui.Image(nextWeatherIcon.GetWrapOrEmpty().Handle, new Vector2(23, 23));
                    if (ImGui.IsItemHovered())
                    {
                        ImGui.BeginTooltip();
                        ImGui.Text($"{nextWeather}");
                        ImGui.EndTooltip();
                    }
                    ImGui.SameLine(0, 2);
                    ImGui.AlignTextToFramePadding();
                    ImGui.Text("Next in: ??".Loc(nextWeatherTime));
                }
            }

            if (C.ShowOverlayTimedMissions)
            {
                ImGui.AlignTextToFramePadding();
                ImGui.Text("Timed Mission(s): ".Loc());
                // GetMissionsForHour() 已經濾掉「這個客戶端查不到資料」的任務
                //（見 PlayerHandlers.KnownMissionsOnly），所以下面的 TryGetValue 正常情況不會落空。
                var (currentList, nextList) = PlayerHandlers.GetMissionsForHour();
                foreach (var mission in currentList)
                {
                    if (CosmicHelper.JobIconDict.TryGetValue(mission.ClassId, out var jobIcon))
                    {
                        ImGui.SameLine(0, 2);
                        var imageSize = new Vector2(23, 23);
                        ImGui.Image(jobIcon.GetWrapOrEmpty().Handle, imageSize);
                        if (ImGui.IsItemHovered())
                        {
                            ImGui.BeginTooltip();
                            ImGui.Text($"[{mission.MissionId}]");
                            ImGui.SameLine(0, 2);
                            // ⚠️ 來源是寫死的 PhaennaMapV2/SinusMapV2，跟 SheetMissionDict 沒有共同保證，
                            //    所以名字一律走 TryGetValue。
                            ImGui.Text(CosmicHelper.SheetMissionDict.TryGetValue(mission.MissionId, out var timedEntry) ? GameTextUtil.StripGameIcons(timedEntry.Name) : "???");
                            ImGui.EndTooltip();
                        }
                    }
                }
                ImGui.SameLine(0, 2);
                ImGui.AlignTextToFramePadding();
                ImGuiEx.Icon(FontAwesomeIcon.LongArrowAltRight);
                ImGui.SameLine();
                foreach (var mission in nextList)
                {
                    if (CosmicHelper.JobIconDict.TryGetValue(mission.ClassId, out var jobIcon))
                    {
                        ImGui.SameLine(0, 2);
                        var imageSize = new Vector2(23, 23);
                        ImGui.Image(jobIcon.GetWrapOrEmpty().Handle, imageSize);
                        if (ImGui.IsItemHovered())
                        {
                            ImGui.BeginTooltip();
                            ImGui.Text($"[{mission.MissionId}]");
                            ImGui.SameLine(0, 2);
                            // ⚠️ 來源是寫死的 PhaennaMapV2/SinusMapV2，跟 SheetMissionDict 沒有共同保證，
                            //    所以名字一律走 TryGetValue。
                            ImGui.Text(CosmicHelper.SheetMissionDict.TryGetValue(mission.MissionId, out var timedEntry) ? GameTextUtil.StripGameIcons(timedEntry.Name) : "???");
                            ImGui.EndTooltip();
                        }
                    }
                }
            }

            if (C.ShowOverlayJobScore && PlayerHelper.UsingSupportedJob())
            {
                if (CosmicHelper.CurrentLunarMission != 0)
                {
                    var missionId = CosmicHelper.CurrentLunarMission;
                    if (CosmicHelper.SheetMissionDict.TryGetValue(missionId, out var missionInfo))
                    {
                        foreach (var jobId in missionInfo.Jobs)
                        {
                            if (CosmicHelper.JobIconDict.TryGetValue(jobId, out var jobIcon))
                            {
                                var imageSize = new Vector2(23, 23);
                                ImGui.Image(jobIcon.GetWrapOrEmpty().Handle, imageSize);
                                ImGui.SameLine();
                                ImGui.AlignTextToFramePadding();
                                Relic_XP.DrawScoreBar(new Vector2(340, 10), false, jobId);
                            }
                        }
                    }
                }
                else
                {
                    var jobId = Player.JobId;
                    if (CosmicHelper.JobIconDict.TryGetValue(jobId, out var jobIcon))
                    {
                        var imageSize = new Vector2(23, 23);
                        ImGui.Image(jobIcon.GetWrapOrEmpty().Handle, imageSize);
                        ImGui.SameLine();
                        ImGui.AlignTextToFramePadding();
                        Relic_XP.DrawScoreBar(new Vector2(340, 10), false);
                    }
                }
            }
            if (C.ShowTotalScore)
            {
                (uint TotalScore, uint TotalComplete, uint MaxScore, Dictionary<uint, uint> ClassInfo) = Relic_XP.GetTotalScores();

                // ClassInfo 是空的＝這一輪讀不到 WKSManager（見 Relic_XP.GetTotalScores 的判空）。
                // 這種時候整條總分條都不畫，不要畫一條「0 / 5,500,000」——那會被讀成「進度被清空了」。
                // ⚠️ 刻意用 if 包起來而不是 return：底下還有開始／停止按鈕與相關工具經驗值。
                if (ClassInfo.Count > 0)
                {
                    var ScoreBarSize = new Vector2(340, 10);
                    Relic_XP.DrawXPBar("Total Score | Completed: [?? / 11]".Loc(TotalComplete), TotalScore, MaxScore, ScoreBarSize);
                    if (ImGui.IsItemHovered())
                    {
                        ImGui.BeginTooltip();
                        foreach (var job in ClassInfo)
                        {
                            var jobIdInfo = job.Key;
                            var jobScore = job.Value;
                            var jobImage = CosmicHelper.JobIconDict[jobIdInfo];
                            ImGui.Image(jobImage.GetWrapOrEmpty().Handle, new Vector2(23, 23));
                            ImGui.SameLine();
                            ImGui.AlignTextToFramePadding();
                            ImGui.Text("Score: ??".Loc(jobScore.ToString("N0")));
                        }
                        ImGui.EndTooltip();
                    }
                }
            }

            ImGuiHelpers.ScaledDummy(2);
            ImGui.Separator();
            ImGuiHelpers.ScaledDummy(2);

            if (ImGuiEx.IconButton(FontAwesomeIcon.Home, "Open ICE"))
            {
                P.mainWindow.IsOpen = true;
            }
            ImGui.SameLine();

            // Start button (disabled while already ticking).
            using (ImRaii.Disabled(SchedulerMain.State != IceState.Idle || !PlayerHelper.UsingSupportedJob()))
            {
                if (ImGui.Button("Start".Loc() + "###ICEOverlayStart"))
                {
                    SchedulerMain.EnablePlugin();
                }
            }

            ImGui.SameLine();

            // Stop button (disabled while not ticking).
            using (ImRaii.Disabled(SchedulerMain.State == IceState.Idle))
            {
                if (ImGui.Button("Stop".Loc() + "###ICEOverlayStop"))
                {
                    SchedulerMain.DisablePlugin(StopReasons.User, byUser: true);
                }
            }
            ImGui.SameLine();
            ImGui.Checkbox("Stop after current mission".Loc() + "###ICEOverlayStopAfterCurrent", ref Mission_Settings.StopAfterCurrent);
            // AutoRetainer 逾期提醒過、還沒處理：給一顆「跑一輪就回來」；按了在等 ICE 停就只顯示狀態。
            if (AutoRetainerOverdue.Pending)
            {
                ImGui.SameLine();
                ImGui.TextColored(ImGuiColors.DalamudYellow, "AutoRetainer runs after this mission".Loc());
            }
            else if (AutoRetainerOverdue.Reminded)
            {
                ImGui.SameLine();
                var arOk = AutoRetainerOverdue.CanRequest(out var arWhy);
                using (ImRaii.Disabled(!arOk))
                {
                    if (ImGui.SmallButton("Run once and return".Loc() + "###ICEOverlayArRoundTrip"))
                        AutoRetainerOverdue.Request("浮動視窗按鈕");
                }
                if (!arOk && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                    Utilities.ImGuiTools.ImGui_Tools.TooltipInDisabled(arWhy);
            }

            ImGuiHelpers.ScaledDummy(2);
            ImGui.Separator();
            ImGuiHelpers.ScaledDummy(2);

            // 🔑 預設**展開**而不是像相鄰那塊一樣收合：這一區的主要內容是倒數
            //    （下次事件幾點、報名還剩多久），收起來等於看不到，要點開才知道就失去意義了。
            // ⚠️ 沒有內容時連標題都不畫——空標題會讓人以為功能壞了。
            if (C.ShowMechaInOverlay && MechaOpsWindow.HasContent())
            {
                if (ImGui.CollapsingHeader("Mecha Ops".Loc() + "###ICEOverlayMechaOps", ImGuiTreeNodeFlags.DefaultOpen))
                {
                    MechaOpsWindow.DrawContent();
                }
            }

            if (C.ShowExpBars)
            {
                var currentJobId = Player.JobId;

                bool showExp = (CosmicHelper.CrafterJobList.Contains(currentJobId) || CosmicHelper.GatheringJobList.Contains(currentJobId));

                if (CosmicHelper.CrafterJobList.Contains(currentJobId) || CosmicHelper.GatheringJobList.Contains(currentJobId))
                {
                    if (ImGui.CollapsingHeader("Relic Tool XP".Loc() + "###ICEOverlayRelicToolXP"))
                    {
                        Relic_XP.DrawRelicXP((uint)currentJobId);
                    }
                }
            }
        }

        /// <summary>
        /// 畫出目前任務各目標的完成進度，以及底下那一行的獎章達成摘要
        /// （見 <see cref="DrawMedalProgress"/>）。
        /// 目標列資料完全來自遊戲的 <c>WKSMissionInfomation</c> 面板文字（見
        /// <see cref="MissionObjectiveReader"/>），抓不到符合形狀的資料就什麼都不畫，不會退回去猜。
        /// 目標列與獎章列可以並存：目標列優先顯示，獎章列附加在後面。
        /// </summary>
        private static void DrawObjectives(uint missionId)
        {
            var objectives = MissionObjectiveReader.Get(missionId);

            foreach (var objective in objectives)
            {
                ImGui.Text("    ");
                ImGui.SameLine(0, 0);
                if (objective.Done)
                {
                    ImGui.TextColored(ImGuiColors.HealerGreen, $"{objective.Text}  {objective.Progress}");
                    ImGui.SameLine(0, 4);
                    ImGuiEx.Icon(ImGuiColors.HealerGreen, FontAwesomeIcon.Check);

                    // ImGuiEx.Icon 內部無條件 SameLine，
                    // 不收掉的話下一列目標（或底下的獎章列）會被黏到這一列尾巴。
                    ImGui.NewLine();
                }
                else
                {
                    ImGui.TextUnformatted($"{objective.Text}  {objective.Progress}");
                }
            }

            var scoreReadable = DrawMedalProgress(missionId);

            LogScanDiagnosticsOnce(missionId, objectives.Count, scoreReadable, MissionObjectiveReader.TimeRemaining != null);
        }

        /// <summary>讀不到的值一律畫這個，<b>絕不畫 0</b>。</summary>
        private const string UnknownMark = "?";

        /// <summary>
        /// 「目前任務」<b>下一行</b>的達成進度摘要（一行畫完）。
        /// </summary>
        /// <remarks>
        /// 📌 刻意另起一行而不是接在任務名後面：那一行已經有「[任務 ID]＋類型標籤＋任務名＋
        /// 完成狀態圖示」，再接下去會長到看不完。
        /// </remarks>
        private static bool DrawMedalProgress(uint missionId)
        {
            CosmicHelper.SheetMissionDict.TryGetValue(missionId, out var sheet);

            var silver = MissionObjectiveReader.SilverCondition;
            var gold = MissionObjectiveReader.GoldCondition;

            // 時間型的判定優先信面板自己印出來的條件文字（「剩餘時間 25:10以上」——零解讀）；
            // 面板沒開、讀不到文字時才退回資料表的旗標（CosmicInfo.IsTimeGraded，就是排程器
            // 交件邏輯在用的那個 ScoreTimeRemaining，兩邊共用不會分岔）。
            var timeGraded = silver.IsTimeBased || gold.IsTimeBased || (sheet?.IsTimeGraded ?? false);

            ImGui.Text("    ");
            ImGui.SameLine(0, 0);

            ImGui.BeginGroup();
            var readable = timeGraded
                ? DrawTimeGradedLine(sheet, silver, gold)
                : DrawScoreGradedLine(missionId, sheet, silver, gold);
            ImGui.EndGroup();

            // 「起疑才查」的明細放 tooltip：面板原文、資料表數字。
            if (ImGui.IsItemHovered())
                DrawMedalTooltip(sheet, silver, gold, timeGraded);

            DrawCriticalProgress(missionId);

            return readable;
        }

        /// <summary>
        /// 時間型任務那一行：<c>剩餘 26:34 / 30:00　✓ 銀星 25:10　✓ 金星 25:50</c>。
        /// 勾／叉表示「<b>現在交件</b>拿不拿得到」，隨時間推移會從勾變叉。
        /// </summary>
        private static bool DrawTimeGradedLine(CosmicHelper.CosmicInfo? sheet,
            MissionObjectiveReader.MedalCondition silver,
            MissionObjectiveReader.MedalCondition gold)
        {
            var remaining = MissionObjectiveReader.RemainingSeconds;
            var total = MissionObjectiveReader.TotalSeconds
                ?? (sheet is { TimeLimitSeconds: > 0 } ? (int)sheet.TimeLimitSeconds : null);

            // 🔴 讀不到就畫「?」，不要畫 0 —— 掛機的人看到 0:00 會以為任務已經超時。
            ImGui.TextUnformatted("Remaining: ?? / ??".Loc(
                remaining is int r ? GameTextUtil.FormatDuration(r) : UnknownMark,
                total is int t ? GameTextUtil.FormatDuration(t) : UnknownMark));

            var silverThreshold = TimeThreshold(silver, sheet?.SilverScore);
            var goldThreshold = TimeThreshold(gold, sheet?.GoldScore);

            DrawMedalTag("Silver".Loc(), DurationOrRaw(silverThreshold, silver), Reached(remaining, silverThreshold));
            DrawMedalTag("Gold".Loc(), DurationOrRaw(goldThreshold, gold), Reached(remaining, goldThreshold));

            return remaining != null;
        }

        /// <summary>
        /// 評價型任務那一行：<c>評價 1,820　✓ 銀星 1,200　✗ 金星 2,400　距金星還差 580</c>。
        /// </summary>
        /// <remarks>
        /// 尾巴那個「距金星還差 ??」<b>只有在目前評價與金星門檻兩邊都讀得到、而且還沒達標時才畫</b>
        /// （已達金星時畫「還差 0」等於在講廢話，還白白撐寬版面）。
        /// </remarks>
        private static bool DrawScoreGradedLine(uint missionId, CosmicHelper.CosmicInfo? sheet,
            MissionObjectiveReader.MedalCondition silver,
            MissionObjectiveReader.MedalCondition gold)
        {
            uint? current = null, panelSilver = null, panelGold = null;
            if (GenericHelpers.TryGetAddonMaster<WKSMissionInfomation>("WKSMissionInfomation", out var missionInfo) && missionInfo.IsAddonReady)
            {
                current = PanelCurrentScore.Get(missionInfo);
                panelSilver = PanelSilverScore.Get(missionInfo);
                panelGold = PanelGoldScore.Get(missionInfo);
            }

            // 面板讀不到門檻就退回資料表（評價型的 SilverScore/GoldScore 就是分數本身）。
            var silverThreshold = panelSilver ?? PositiveOrNull(sheet?.SilverScore);
            var goldThreshold = panelGold ?? PositiveOrNull(sheet?.GoldScore);

            // 🔴 讀不到分數時畫「評價 ?」而且是黃字（跟 DrawMedalTag 的第三態同色）——
            //    「不知道」本身要在列上看得見，不能只有一個不起眼的問號，更不能畫成 0。
            if (current is uint c)
            {
                ImGui.TextUnformatted("Rating: ??".Loc(c.ToString("N0", CultureInfo.InvariantCulture)));
            }
            else
            {
                ImGui.TextColored(ImGuiColors.DalamudYellow, "Rating: ??".Loc(UnknownMark));
            }

            DrawMedalTag("Silver".Loc(), ScoreOrRaw(silverThreshold, silver), Reached(current, silverThreshold));
            DrawMedalTag("Gold".Loc(), ScoreOrRaw(goldThreshold, gold), Reached(current, goldThreshold));

            if (current is uint cur && goldThreshold is uint goldTarget && cur < goldTarget)
            {
                ImGui.SameLine(0, 10);
                ImGui.TextColored(ImGuiColors.DalamudGrey3,
                    "?? to gold".Loc((goldTarget - cur).ToString("N0", CultureInfo.InvariantCulture)));
            }

            MedalNotifier.ObserveScore(missionId, current, goldThreshold);

            return current != null;
        }

        /// <summary>
        /// 一個獎章標記：圖示＋名稱＋門檻。三態——達成（綠勾）／未達成（灰叉）／
        /// <b>不知道</b>（黃問號）。
        /// </summary>
        /// <remarks>
        /// 🔴 第三態是刻意的：把「讀不到」畫成灰叉等於斷言「還沒達成」，那是在騙人。
        /// 顏色與圖示<b>同時</b>帶訊息，所以就算色弱也分得出來，且不疊背景色。
        /// </remarks>
        private static void DrawMedalTag(string label, string valueText, bool? achieved)
        {
            var (color, icon) = achieved switch
            {
                true => (ImGuiColors.HealerGreen, FontAwesomeIcon.Check),
                false => (ImGuiColors.DalamudGrey3, FontAwesomeIcon.Times),
                _ => (ImGuiColors.DalamudYellow, FontAwesomeIcon.Question),
            };

            ImGui.SameLine(0, 10);
            ImGuiEx.Icon(color, icon);
            ImGui.SameLine(0, 3);
            ImGui.TextColored(color, $"{label} {valueText}");
        }

        /// <summary>
        /// 時間型門檻：優先用面板條件文字解出來的秒數，面板沒開就換算資料表的值。
        /// </summary>
        /// <remarks>
        /// 資料表那條路的單位是「剩餘秒數 × 10」，所以要除以 10。
        /// </remarks>
        private static int? TimeThreshold(MissionObjectiveReader.MedalCondition condition, uint? sheetValue)
        {
            if (condition.RequiredRemainingSeconds is int fromPanel)
                return fromPanel;

            if (sheetValue is uint raw && raw > 0)
                return (int)(raw / 10);

            return null;
        }

        /// <summary>0 一律當成「沒有資料」——門檻 0 會讓「已達成」恆真。</summary>
        private static uint? PositiveOrNull(uint? value) => value is uint v && v > 0 ? v : null;

        /// <summary>
        /// 門檻的顯示文字：解析得出來就畫成 <c>25:10</c>；解析不出來但面板有原文就<b>原樣顯示</b>；
        /// 兩者皆無才畫「?」。
        /// </summary>
        private static string DurationOrRaw(int? seconds, MissionObjectiveReader.MedalCondition condition)
            => seconds is int s ? GameTextUtil.FormatDuration(s)
             : condition.HasText ? condition.Raw!
             : UnknownMark;

        /// <inheritdoc cref="DurationOrRaw"/>
        private static string ScoreOrRaw(uint? score, MissionObjectiveReader.MedalCondition condition)
            => score is uint v ? v.ToString("N0", CultureInfo.InvariantCulture)
             : condition.HasText ? condition.Raw!
             : UnknownMark;

        /// <summary>「達成了沒」——任一邊不知道就回 null（＝畫成問號），不要當成未達成。</summary>
        private static bool? Reached(int? currentValue, int? threshold)
            => currentValue is int c && threshold is int t ? c >= t : null;

        /// <inheritdoc cref="Reached(int?, int?)"/>
        private static bool? Reached(uint? currentValue, uint? threshold)
            => currentValue is uint c && threshold is uint t ? c >= t : null;

        /// <summary>
        /// 獎章那一行的 tooltip：面板原文與資料表數字。這些是「起疑才查」的東西，不占列上版面。
        /// </summary>
        private static void DrawMedalTooltip(CosmicHelper.CosmicInfo? sheet,
            MissionObjectiveReader.MedalCondition silver,
            MissionObjectiveReader.MedalCondition gold,
            bool timeGraded)
        {
            ImGui.BeginTooltip();

            ImGui.TextUnformatted("Time limit: ??".Loc(MissionObjectiveReader.TimeRemaining ?? "Not read from the mission panel".Loc()));
            ImGui.TextUnformatted("Silver condition: ??".Loc(silver.HasText ? silver.Raw! : "Not read from the mission panel".Loc()));
            ImGui.TextUnformatted("Gold condition: ??".Loc(gold.HasText ? gold.Raw! : "Not read from the mission panel".Loc()));

            if (!timeGraded
                && GenericHelpers.TryGetAddonMaster<WKSMissionInfomation>("WKSMissionInfomation", out var missionInfo)
                && missionInfo.IsAddonReady)
            {
                ImGui.TextUnformatted("Panel scores: current ?? / silver ?? / gold ??".Loc(
                    missionInfo.CurrentScore?.ToString() ?? UnknownMark,
                    missionInfo.SilverScore?.ToString() ?? UnknownMark,
                    missionInfo.GoldScore?.ToString() ?? UnknownMark));
            }

            if (sheet != null)
            {
                // ⚠️ 時間型任務的 SilverScore/GoldScore 單位是「剩餘秒數 × 10」不是分數，
                //    所以這裡刻意標成「資料表原始值」，不要讓人以為那是評價分數。
                ImGui.TextUnformatted("Sheet: limit ??s / silver ?? / gold ??".Loc(
                    sheet.TimeLimitSeconds, sheet.SilverScore, sheet.GoldScore));
            }

            ImGui.EndTooltip();
        }

        /// <summary>
        /// 緊急任務的進度（另起一行、達標變綠）。
        /// </summary>
        private static void DrawCriticalProgress(uint missionId)
        {
            if (!CosmicHelper.SheetMissionDict.TryGetValue(missionId, out var missionEntry)
                || !missionEntry.Attributes.HasFlag(MissionAttributes.Critical))
                return;

            if (!GenericHelpers.TryGetAddonMaster<WKSMissionInfomation>("WKSMissionInfomation", out var missionInfo)
                || !missionInfo.IsAddonReady)
                return;

            // 🔴 CriticalScore 讀不出來時不可以整列不畫 —— 那會讓使用者以為「這個任務沒有緊急進度」，
            //    而不是「進度讀不到」。未知本身要在列上看得見（畫 ?，而且刻意不畫成 0）。
            var critical = PanelCriticalScore.Get(missionInfo);

            ImGui.Text("    ");
            ImGui.SameLine(0, 0);
            var criticalText = "Critical Progress: ??/1".Loc(critical?.ToString() ?? UnknownMark);
            if (critical is null)
                ImGui.TextColored(ImGuiColors.DalamudYellow, criticalText);
            else if (critical >= 1)
                ImGui.TextColored(ImGuiColors.HealerGreen, criticalText);
            else
                ImGui.TextUnformatted(criticalText);
        }

        /// <summary>
        /// 任務類型標籤——用 <see cref="CosmicHelper.GetMissionCategoryKey"/> 同一套跟主視窗任務分頁
        /// （緊急任務／天氣限定／時間限定／連續任務／A~D 階，互斥、依優先序判斷）一致的分類，
        /// 畫在任務名稱前面。查不到分類（理論上不會發生，Rank 保底是 1）就什麼都不畫，不畫假標籤。<br/>
        /// 這跟任務名稱本身可能自帶的「【高難】」前綴（部分任務在台服 sheet 資料裡原文就寫死這個
        /// 詞——不是 ICE 加的，也跟這裡的分類無關，見 CosmicHelper.SheetMissionDict 的 Name 來源）
        /// 是兩件事，兩者同時出現不算重複標記。
        /// </summary>
        private static void DrawMissionTypeTag(CosmicHelper.CosmicInfo info)
        {
            var key = CosmicHelper.GetMissionCategoryKey(info);
            if (key == null)
                return;

            var color = key == "Critical" ? ImGuiColors.DalamudOrange : ImGuiColors.DalamudGrey3;
            ImGui.TextColored(color, $"【{key.Loc()}】");
            ImGui.SameLine(0, 4);
        }

        /// <summary>
        /// 「ICE 跑不動這個任務」的標記，畫在任務名稱前面（造型與 <see cref="DrawMissionTypeTag"/>
        /// 的類型標籤一致，但用紅色以示區別）。滑過去有一行說明為什麼跑不動。
        /// </summary>
        /// <remarks>🔑 這是<b>遊戲裡</b>唯一看得到的標記位置——主視窗任務表上的紅色三角形使用者在接任務
        /// 的當下根本沒開。判定來源與挑選流程共用 <see cref="MissionSupport"/>，
        /// 不可能出現「表上說不支援、實際卻去跑」的分岔。</remarks>
        private static void DrawUnsupportedTag(uint missionId)
        {
            if (!MissionSupport.IsUnsupported(missionId, out var reason))
                return;

            ImGui.TextColored(ImGuiColors.DalamudRed, MissionSupport.Marker);
            if (ImGui.IsItemHovered())
            {
                ImGui.BeginTooltip();
                ImGui.TextUnformatted(MissionSupport.ReasonText(reason));
                ImGui.EndTooltip();
            }
            ImGui.SameLine(0, 4);
        }

        /// <summary>限定任務模式在等下一個任務開放：等哪個、何時開放；預測不了也在列上講明。</summary>
        private static void DrawProvisionalWait()
        {
            if (SchedulerMain.State == IceState.Idle)
                return;

            if (Task_FindMission.TryGetProvisionalWait(out var wait))
            {
                var opening = wait.Opening;
                var weather = opening.Kind == ProvisionalWindowPlan.OpeningKind.Weather;
                var left = Task_FindMission.FormatWaitDuration((wait.OpensUtc - DateTime.UtcNow).TotalSeconds);
                ImGui.TextColored(ImGuiColors.DalamudYellow,
                    (weather ? "Next weather mission: [??]" : "Next timed mission: [??]").Loc(opening.SourceId));
                ImGui.TextColored(ImGuiColors.DalamudYellow, GameTextUtil.StripGameIcons(wait.SourceName));
                ImGui.TextUnformatted(weather
                    ? "Opens when the weather turns to ?? (in ??)".Loc(wait.WeatherName, left)
                    : "Opens at ET ?? (in ??)".Loc(Task_FindMission.FormatEtHour(opening.StartHour), left));
            }
            else if (Task_FindMission.TryGetProvisionalPeriodic(out var unknown))
            {
                ImGui.TextColored(ImGuiColors.DalamudGrey, "Next provisional mission: unknown (re-checking every 5 s)".Loc());
                if (unknown.Count > 0 && ImGui.IsItemHovered())
                    TcUi.Tooltip("These checked missions cannot be predicted: ??".Loc(string.Join(", ", unknown.Select(id => $"[{id}]"))));
            }
        }

        /// <summary>
        /// 遊戲的任務板（<c>WKSMission</c>）開著的時候，把板子上「ICE 跑不動」的任務列出來。
        /// </summary>
        /// <remarks>
        /// ⚠️ 每幀現場讀 addon 的 AtkValues，<b>不跨幀保存任何原生指標</b>（跨幀重用的只有受管清單）。
        /// ⚠️ 板子上的任務 ID 不保證在 <c>SheetMissionDict</c> 裡，名字一律走 TryGetValue。
        /// </remarks>
        private static unsafe void DrawUnsupportedOnBoard()
        {
            if (!GenericHelpers.TryGetAddonMaster<WKSMission>("WKSMission", out var board) || !board.IsAddonReady)
                return;

            // 走訪順序與收尾條件照抄 StellerMissions，但不解析任務名（這裡只用 ID，名字查表）：
            // 那個屬性每一列都把名字解析成 SeString，板子開著的每一幀都要付。
            var unsupported = UnsupportedOnBoard;
            unsupported.Clear();
            var addon = board.Base;
            for (var i = 0; i < board.NumEntries; i++)
            {
                var id = GenericHelpers.GetAtkValueUInt(addon, 40 + i * 6);
                if (id == 0)
                    continue;
                if (!IsReadableString(addon, 802 + i * 2))
                    break;
                if (!MissionSupport.IsUnsupported(id, out var reason))
                    continue;

                var name = CosmicHelper.SheetMissionDict.TryGetValue(id, out var info) ? GameTextUtil.StripGameIcons(info.Name) : "???";
                unsupported.Add((id, name, reason));
            }

            if (unsupported.Count == 0)
                return;

            ImGuiHelpers.ScaledDummy(2);
            ImGui.TextColored(ImGuiColors.DalamudRed,
                "?? mission(s) on the board cannot be automated by ICE:".Loc(unsupported.Count));
            foreach (var (id, name, reason) in unsupported)
            {
                ImGui.Text("    ");
                ImGui.SameLine(0, 0);
                ImGui.TextColored(ImGuiColors.DalamudRed, $"{MissionSupport.Marker}[{id}] {name}");
                if (ImGui.IsItemHovered())
                {
                    ImGui.BeginTooltip();
                    ImGui.TextUnformatted(MissionSupport.ReasonText(reason));
                    ImGui.EndTooltip();
                }
            }
        }

        private static readonly List<(uint Id, string Name, MissionSupport.UnsupportedReason Reason)> UnsupportedOnBoard = [];

        /// <summary>
        /// 與 ECommons <c>GenericHelpers.TryGetAtkValueSeString</c> 的三道守衛相同（界內／字串型別／指標非空），
        /// 只是不解析內容。<c>StellerMissions</c> 遇到這格讀不到就收尾，這裡必須跟它在同一格停。
        /// </summary>
        private static unsafe bool IsReadableString(AtkUnitBase* addon, int index)
            => GenericHelpers.TryGetAtkValue(addon, index, out var value)
               && value.Type is AtkValueType.String or AtkValueType.String8 or AtkValueType.ManagedString
               && value.String.Value != null;

        private static readonly PanelValueCache<uint?> PanelCurrentScore = new(2, static m => m.CurrentScore);
        private static readonly PanelValueCache<uint?> PanelSilverScore = new(3, static m => m.SilverScore);
        private static readonly PanelValueCache<uint?> PanelGoldScore = new(4, static m => m.GoldScore);
        private static readonly PanelValueCache<uint?> PanelCriticalScore = new(5, static m => m.CriticalScore);

        /// <summary>
        /// 疊加層版的任務狀態標記——跟主視窗任務清單「✓」欄＋任務名稱後面的旗標圖示同一份資料源
        /// （<see cref="ICE.Utilities.MissionStatusHelper"/>），只是換成疊加層自己慣用的
        /// <c>ImGuiEx.Icon</c> 畫法，不是照抄主視窗那份用材質裁切金牌圖的程式碼。
        /// 金牌＝已完成且已拿金章；綠勾＝已完成但還沒金章；紅叉＝尚未完成。
        /// 另外比照主視窗，有採集座標旗標／緊急任務地點的任務也一併標出來。
        /// </summary>
        private static void DrawMissionStatusIcons(uint missionId)
        {
            var (completed, gold) = MissionStatusHelper.GetStatus(missionId);
            if (completed)
            {
                if (gold)
                    ImGuiEx.Icon(ImGuiColors.ParsedGold, FontAwesomeIcon.Medal);
                else
                    ImGuiEx.Icon(ImGuiColors.HealerGreen, FontAwesomeIcon.Check);
            }
            else
            {
                ImGuiEx.Icon(ImGuiColors.DalamudRed, FontAwesomeIcon.Times);
            }

            if (CosmicHelper.SheetMissionDict.TryGetValue(missionId, out var info))
            {
                if (info.MarkerId != 0)
                {
                    ImGui.SameLine(0, 4);
                    ImGuiEx.Icon(FontAwesomeIcon.Flag);
                }

                if (GatheringUtil.CriticalLocations.ContainsKey(missionId))
                {
                    ImGui.SameLine(0, 4);
                    ImGuiEx.Icon(FontAwesomeIcon.FlagCheckered);
                }
            }

            // 把 ImGuiEx.Icon 留下的待處理 SameLine 收掉（它內部無條件 SameLine）。
            ImGui.NewLine();
        }

        /// <summary>已經為哪個任務印過掃描結果診斷，避免每幀洗記錄檔——同款節流手法見 <see cref="MissionObjectiveReader"/>。</summary>
        private static uint diagnosticsLoggedForMission;

        /// <summary>
        /// 任務切換時把「目標列幾筆／分數面板讀不讀得到／時間限制讀不讀得到」寫一次 Information，
        /// 供日後校準其他任務型別（例如製作型可能真的有目標列）時比對用。
        /// </summary>
        private static void LogScanDiagnosticsOnce(uint missionId, int objectiveCount, bool scoreReadable, bool timeReadable)
        {
            if (diagnosticsLoggedForMission == missionId)
                return;
            // 面板還沒開（接任務後的頭一兩秒）那幾幀什麼都讀不到；那時記下的「不可讀」不是佈局問題。
            if (!MissionObjectiveReader.PanelSettled)
                return;
            diagnosticsLoggedForMission = missionId;

            IceLogging.Info(
                $"任務 {missionId}：目標列 {objectiveCount} 筆／分數面板{(scoreReadable ? "可讀" : "不可讀")}" +
                $"／時間限制{(timeReadable ? "可讀" : "不可讀")}。（供疊加層顯示校準用）",
                "[OverlayWindow]");
        }

        void DrawScore()
        {
            try
            {
                var (classScore, cappedClassScore, totalScores, classId) = CosmicHelper.GetCosmicClassScores();

                ImGui.TextUnformatted(string.Create(CultureInfo.InvariantCulture,
                    $"{Svc.Data.GetExcelSheet<ClassJob>().GetRow(classId).Name}: {(float)cappedClassScore / 500_000:P} ({classScore:N0})"));
                ImGui.SameLine();
                using (ImRaii.Disabled())
                {
                    ImGui.TextUnformatted("--");
                    ImGui.SameLine();
                    ImGui.TextUnformatted(string.Create(CultureInfo.InvariantCulture,
                        $"{"All".Loc()}: {(float)totalScores / 11 / 500_000:P} ({SeIconChar.CrossWorld.ToIconChar()} {11 * 500_000 - totalScores:N0})"));
                }
            }
            catch
            {
                // meh
            }
        }
    }
}