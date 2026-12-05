using ECommons.GameHelpers;
using ICE.Utilities.Cosmic_Helper;
using ICE.Utilities.GatheringHelper;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using static ECommons.UIHelpers.AddonMasterImplementations.AddonMaster;
using Plan = ICE.Utilities.Cosmic_Helper.ProvisionalWindowPlan;

namespace ICE.Scheduler.Tasks
{
    /// <remarks>
    /// 限定任務模式找不到可接的任務時的等待：預測得到下一個開放時間就排一個等待任務等到那時，
    /// 預測不了才照舊每 5 秒重查。全部只在框架執行緒（任務佇列、疊加層）讀寫。
    /// 停止：DisablePlugin 中止佇列並呼叫 <see cref="EndProvisionalWait"/>；其他停止路徑由等待任務自己看到 Idle 結束。
    /// </remarks>
    internal static partial class Task_FindMission
    {
        private const string ProvisionalHandle = "[ICE: Provisional Grind]";

        /// <param name="SourceName">決定開放時間的任務名稱（原字串，含遊戲圖示字元）。</param>
        /// <param name="WeatherName">天氣限定時要等的天氣名稱；時間限定為空字串。</param>
        /// <param name="Capped">這次等待被上限截斷（到點時還沒開放，只是重查一次）。</param>
        /// <param name="Candidates">開始等待時的候選；任務板開著時看到其中任何一個就提早結束。</param>
        internal sealed record ProvisionalWaitInfo(Plan.Opening Opening, string SourceName, string WeatherName,
                                                   DateTime OpensUtc, DateTime UntilUtc, bool Capped, long Signature,
                                                   HashSet<uint> Candidates);

        private static ProvisionalWaitInfo? provisionalWait;
        private static long provisionalWaitTickedAt;
        private static long provisionalWaitNextSignatureCheck;
        private static long provisionalWaitNextChainCheck;

        /// <summary>最近一次「預測不了、定期重查」的時間（TickCount64）與預測不了的任務。</summary>
        private static long provisionalPeriodicAt;
        private static List<uint> provisionalPeriodicUnknown = [];

        /// <summary>這一段「找不到任務」已經在聊天視窗講過的內容；接到任務或重新開始時清掉。</summary>
        private static string provisionalAnnouncedKind = string.Empty;
        private static uint provisionalAnnouncedSource;
        private static DateTime provisionalAnnouncedOpens;

        /// <summary>這次等待中先就位的任務與方式；0＝不先就位（等開放後照舊前往）。</summary>
        private static uint provisionalPreposition;
        private static Plan.PrepositionKind provisionalPrepositionKind;
        private static bool provisionalPrepositionArrived;
        private static Vector3 provisionalPrepositionLoc;
        private static readonly DutyReturnCaster prepositionCaster = new();

        internal static void ResetProvisionalWait()
        {
            provisionalWait = null;
            provisionalPeriodicAt = 0;
            provisionalAnnouncedKind = string.Empty;
            provisionalAnnouncedSource = 0;
            provisionalPreposition = 0;
            provisionalPrepositionArrived = false;
            ResetGapFill();
        }

        /// <summary>中止佇列的停止路徑用：等待中就記一行結束並清掉。</summary>
        internal static void EndProvisionalWait(string reason)
        {
            if (provisionalWait != null)
                IceLogging.Info($"限定任務：結束等待（{reason}）。", ProvisionalHandle);
            ResetProvisionalWait();
        }

        /// <summary>疊加層用：等待任務還在跑（最近一秒內有輪到）才回 true。</summary>
        internal static bool TryGetProvisionalWait([MaybeNullWhen(false)] out ProvisionalWaitInfo info)
        {
            info = provisionalWait;
            return info != null && Environment.TickCount64 - provisionalWaitTickedAt < 1000;
        }

        /// <summary>疊加層用：最近 15 秒內走過「預測不了、定期重查」。</summary>
        internal static bool TryGetProvisionalPeriodic(out List<uint> unknown)
        {
            unknown = provisionalPeriodicUnknown;
            return provisionalPeriodicAt != 0 && Environment.TickCount64 - provisionalPeriodicAt < 15000;
        }

        private static void ProvisionalMissionTaken() => ResetProvisionalWait();

        private static Plan.MissionCondition? ProvisionalCondition(uint id)
        {
            if (!CosmicHelper.SheetMissionDict.TryGetValue(id, out var info))
                return null;
            uint previous = 0;
            foreach (var p in info.PreviousMissions)
            {
                if (p != 0)
                {
                    previous = p;
                    break;
                }
            }
            var weatherId = info.Attributes.HasFlag(MissionAttributes.ProvisionalWeather) ? info.RequiredWeatherId : 0;
            return new(info.StartTime, info.EndTime, weatherId, previous);
        }

        private static List<(double SecondsFromNow, uint WeatherId)> CurrentForecast()
        {
            var now = DateTime.UtcNow;
            var list = new List<(double, uint)>(WeatherForecastHandler.weathers.Count);
            foreach (var w in WeatherForecastHandler.weathers)
                list.Add(((w.Time - now).TotalSeconds, w.WeatherId));
            return list;
        }

        private static string WeatherName(uint weatherId)
        {
            foreach (var w in WeatherForecastHandler.weathers)
            {
                if (w.WeatherId == weatherId)
                    return w.Name;
            }
            return $"#{weatherId}";
        }

        /// <summary>勾選與模式的指紋：等待中使用者改了勾選就提早結束、重新查。</summary>
        private static long ProvisionalSelectionSignature()
        {
            long h = (C.GrindProvisionals ? 1 : 0) | (C.XPRelicGrind ? 2 : 0) | (C.ProvisionalOnlyUngolded ? 4 : 0);
            foreach (var (id, mission) in C.MissionConfig)
            {
                if (mission.Enabled)
                    h += (id + 1L) * 2654435761L;
            }
            return h;
        }

        internal static string FormatEtHour(uint hour) => $"{hour % 24:D2}:00";

        internal static string FormatWaitDuration(double seconds)
        {
            var s = (long)Math.Max(0, Math.Ceiling(seconds));
            return s >= 60 ? "?? min ?? s".Loc(s / 60, s % 60) : "?? s".Loc(s);
        }

        private static string DescribeOpening(Plan.Opening o)
            => o.Kind == Plan.OpeningKind.Time
                ? $"時間限定 ET {FormatEtHour(o.StartHour)}～{FormatEtHour(o.EndHour)}"
                : $"天氣限定「{WeatherName(o.WeatherId)}」";

        /// <summary>勾選的限定任務都不在任務板上：決定等多久再查。只在框架執行緒呼叫。</summary>
        private static void HandleNoProvisionalMission(IReadOnlyList<uint> candidates)
        {
            var decision = Plan.Plan(candidates, ProvisionalCondition, PlayerHandlers.EorzeaSecondsNow(), CurrentForecast());

            switch (decision.Kind)
            {
                case Plan.DecisionKind.Periodic:
                    if (TryVoucherFill(VoucherPriority.RoundOutcome.Unpredictable))
                        return;
                    provisionalPeriodicAt = Environment.TickCount64;
                    provisionalPeriodicUnknown = decision.Unknown;
                    if (provisionalAnnouncedKind != "periodic")
                    {
                        provisionalAnnouncedKind = "periodic";
                        IceLogging.ChatInfo("Provisional Grind has found no missions.".Loc(), ProvisionalHandle);
                        IceLogging.ChatInfo("Going to wait ~5s before checking again".Loc(), ProvisionalHandle);
                        IceLogging.Info($"限定任務：勾選的 {candidates.Count} 個候選都不在任務板上，其中預測不了開放時間的："
                                        + (decision.Unknown.Count == 0 ? "（沒有候選或讀不到艾奧傑亞時間）" : string.Join("、", decision.Unknown.Select(id => $"[{id}]")))
                                        + "；維持每 5 秒重查，之後重查不再重複這段訊息。", ProvisionalHandle);
                        if (C.ProvisionalGapFill)
                        {
                            NoteGap(0, DateTime.MinValue);
                            GapFillSkip("有預測不了開放時間的候選", null);
                        }
                    }
                    P.TaskManager.EnqueueDelay(5000);
                    return;

                case Plan.DecisionKind.Retry:
                    IceLogging.Debug($"限定任務：[{decision.Next!.Value.SourceId}] 剛開放、任務板上還沒有，5 秒後再查。", ProvisionalHandle);
                    P.TaskManager.EnqueueDelay(5000);
                    return;
            }

            var decidedUtc = DateTime.UtcNow;
            if (C.ProvisionalGapFill && TryBeginGapFill(decision, candidates, decidedUtc))
                return;
            StartProvisionalWait(decision, candidates, decidedUtc);
        }

        /// <summary>預測得到下一個開放：排等待任務等到那時（期間視設定先騎到釣點）。<paramref name="now"/>＝做決策的時刻。</summary>
        private static void StartProvisionalWait(Plan.Decision decision, IReadOnlyList<uint> candidates, DateTime now)
        {
            var next = decision.Next!.Value;
            var opens = now.AddSeconds(next.SecondsUntil);
            var until = now.AddSeconds(decision.WaitSeconds);
            var capped = decision.WaitSeconds < next.SecondsUntil;
            var sourceName = CosmicHelper.SheetMissionDict.TryGetValue(next.SourceId, out var src) ? src.Name : "?";
            var weatherName = next.Kind == Plan.OpeningKind.Weather ? WeatherName(next.WeatherId) : string.Empty;

            provisionalWait = new(next, sourceName, weatherName, opens, until, capped, ProvisionalSelectionSignature(), candidates.ToHashSet());
            provisionalWaitTickedAt = Environment.TickCount64;
            provisionalWaitNextSignatureCheck = Environment.TickCount64 + 5000;
            provisionalPeriodicAt = 0;

            var announce = provisionalAnnouncedKind != "wait" || provisionalAnnouncedSource != next.SourceId
                           || Math.Abs((opens - provisionalAnnouncedOpens).TotalSeconds) > 60;
            if (announce)
            {
                provisionalAnnouncedKind = "wait";
                provisionalAnnouncedSource = next.SourceId;
                provisionalAnnouncedOpens = opens;
                var inAbout = FormatWaitDuration(next.SecondsUntil);
                IceLogging.ChatInfo(next.Kind == Plan.OpeningKind.Time
                    ? "Provisional Grind: none of the checked missions are on the board. Next to open: [??] ?? at ET ??, in about ??. Waiting until then."
                        .Loc(next.SourceId, sourceName, FormatEtHour(next.StartHour), inAbout)
                    : "Provisional Grind: none of the checked missions are on the board. Next to open: [??] ?? when the weather turns to ??, in about ??. Waiting until then."
                        .Loc(next.SourceId, sourceName, weatherName, inAbout),
                    ProvisionalHandle);
            }

            var detail = new StringBuilder();
            foreach (var o in decision.Openings)
            {
                if (detail.Length > 0)
                    detail.Append('、');
                detail.Append($"[{o.CandidateId}]");
                if (o.SourceId != o.CandidateId)
                    detail.Append($"←[{o.SourceId}]");
                detail.Append($" {(long)o.SecondsUntil} 秒");
            }
            IceLogging.Info($"限定任務：開始等待。勾選的 {candidates.Count} 個候選都不在任務板上；最早開放＝[{next.SourceId}]{sourceName}（{DescribeOpening(next)}），"
                            + $"約 {(long)next.SecondsUntil} 秒後（本機 {opens.ToLocalTime():HH:mm:ss}）；"
                            + (capped ? $"先等上限 {(long)decision.WaitSeconds} 秒重查一次" : $"等 {(long)decision.WaitSeconds} 秒後重查")
                            + $"。各候選（←＝依連續任務前置）：{detail}", ProvisionalHandle);

            BeginProvisionalPreposition(decision, candidates);

            P.TaskManager.Enqueue(WaitForProvisionalOpening, "Waiting for the next provisional mission to open",
                new ECommons.Automation.NeoTaskManager.TaskManagerConfiguration(
                    timeLimitMS: (int)(Plan.MaxWaitRealSeconds + 120) * 1000, abortOnTimeout: false));
        }

        /// <summary>
        /// 等開放最長 20 分鐘、手上沒有任務：整串要求暫停時這裡也是安全點（每秒判一次）。
        /// 回 true＝ICE 已在這裡暫停（排程已 Idle），等待工作要立刻結束。
        /// </summary>
        private static bool ChainPausedDuringWait()
        {
            if (!Utilities.MechaOps.MechaJoinIcePause.Requested || Environment.TickCount64 < provisionalWaitNextChainCheck)
                return false;
            provisionalWaitNextChainCheck = Environment.TickCount64 + 1000;
            return Utilities.MechaOps.MechaJoinIcePause.TryPauseHere("限定任務等待");
        }

        private static bool? WaitForProvisionalOpening()
        {
            var wait = provisionalWait;
            if (wait == null)
                return true;
            provisionalWaitTickedAt = Environment.TickCount64;

            string? reason = null;
            var keepMoving = false;
            if (SchedulerMain.State == IceState.Idle)
                reason = "已停止";
            else if (CosmicHelper.CurrentLunarMission != 0)
                reason = "已有進行中的任務";
            else if (ChainPausedDuringWait())
                reason = "機甲行動要 ICE 暫停";
            else if (DateTime.UtcNow >= wait.UntilUtc)
            {
                reason = wait.Capped ? "到了單次等待上限，重查一次" : "到點";
                keepMoving = true;
            }
            else if (Environment.TickCount64 >= provisionalWaitNextSignatureCheck)
            {
                provisionalWaitNextSignatureCheck = Environment.TickCount64 + 5000;
                if (ProvisionalSelectionSignature() != wait.Signature)
                    reason = "勾選或模式有變";
                else if (GenericHelpers.TryGetAddonMaster<WKSMission>("WKSMission", out var board) && board.IsAddonReady
                         && board.StellerMissions.Any(m => wait.Candidates.Contains(m.MissionId)))
                {
                    reason = "任務板上出現勾選的任務";
                    keepMoving = true;
                }
                else if (CriticalAlertPlan.ShouldEndWait(C.CriticalFirstDuringAlert, WeatherForecastHandler.CurrentAndScheduledWeather(), alertExhaustedWeather))
                {
                    reason = "緊急警報中（目前天氣不是這一期排定的），先去看緊急任務";
                }
            }

            if (reason == null)
            {
                TickProvisionalPreposition();
                return false;
            }

            provisionalWait = null;
            IceLogging.Info($"限定任務：結束等待（{reason}），重新查任務板。", ProvisionalHandle);
            // 到點或任務板上出現時讓移動繼續：接下來前往同一個任務時沿用同一個釣點，不重騎。
            if (!keepMoving)
                StopProvisionalPreposition(reason);
            return true;
        }

        /// <summary>任務開工前要去哪裡；分支順序與 <see cref="Navmesh_MoveToMission"/> 一致（先判採集、再判釣魚，其餘不移動＝製作）。</summary>
        private static Plan.PrepositionKind PrepositionKindOf(uint missionId)
        {
            if (!CosmicHelper.SheetMissionDict.TryGetValue(missionId, out var m))
                return Plan.PrepositionKind.None;
            if (m.Attributes.HasFlag(MissionAttributes.Gather))
                return Plan.PrepositionKind.Gather;
            if (m.Attributes.HasFlag(MissionAttributes.Fish))
                return Plan.PrepositionKind.Fish;
            return m.Attributes.HasFlag(MissionAttributes.Craft) ? Plan.PrepositionKind.Craft : Plan.PrepositionKind.None;
        }

        private static string PrepositionLabel(Plan.PrepositionKind kind) => kind switch
        {
            Plan.PrepositionKind.Fish => "釣點",
            Plan.PrepositionKind.Gather => "採集點",
            Plan.PrepositionKind.Craft => "基地",
            _ => "?",
        };

        /// <summary>這次等待要怎麼就位（含設定與緊急警報判斷）；不就位時回 None 與原因。</summary>
        private static (uint MissionId, Plan.PrepositionKind Kind, string? Skip) PlanPreposition(Plan.Decision decision, IReadOnlyList<uint> candidates)
            => C.ProvisionalPrepositionFishing
                ? Plan.PrepositionPlan(decision, candidates, PrepositionKindOf, C.ProvisionalGapFillUseWeatherForecast, WeatherOverrideText(decision))
                : (0, Plan.PrepositionKind.None, "設定已關閉");

        /// <summary>等待開始時決定要不要先就位（釣點／採集點／基地）；釣點的選點與開放後前往共用同一套。</summary>
        private static void BeginProvisionalPreposition(Plan.Decision decision, IReadOnlyList<uint> candidates)
        {
            var previous = provisionalPreposition;
            var previousKind = provisionalPrepositionKind;
            provisionalPreposition = 0;
            provisionalPrepositionKind = Plan.PrepositionKind.None;
            provisionalPrepositionArrived = false;

            var (target, kind, skip) = PlanPreposition(decision, candidates);
            List<GatheringUtil.FisherSpotInfo>? holes = null;
            var gatherLoc = Vector3.Zero;
            if (skip == null)
                skip = PrepositionBlocker(target, kind, out holes, out gatherLoc);

            if (skip != null)
            {
                // 上一段等待替別的任務先騎出去、這次不去了：只停 ICE 自己的移動並丟掉那個點。
                if (previous != 0 && (previousKind == Plan.PrepositionKind.Gather || fishingHoleMission == previous))
                {
                    if (P.Navmesh.Installed)
                        P.Navmesh.StopOwn();
                    if (fishingHoleMission == previous)
                        ResetNavigationSelection();
                }
                IceLogging.Info($"限定任務：這次等待不先就位（{skip}），開放後照舊前往。", ProvisionalHandle);
                return;
            }

            switch (kind)
            {
                case Plan.PrepositionKind.Fish:
                    if (fishingHoleMission != target || fishingHoleLoc == Vector3.Zero || !holes!.Any(s => s.FishingSpot == fishingHoleLoc))
                    {
                        if (fishingHoleLoc != Vector3.Zero)
                            P.Navmesh.StopOwn();
                        SelectFishingHole(target, holes!);
                    }
                    prepositionedMission = target;
                    IceLogging.Info($"限定任務：等待中先前往任務 [{target}] 的釣點 {fishingHoleLoc}（目前距離 {Player.DistanceTo(fishingHoleLoc):N1}），開放後在那裡直接接任務。", ProvisionalHandle);
                    break;
                case Plan.PrepositionKind.Gather:
                    if (previous != 0 && previous != target && previousKind == Plan.PrepositionKind.Gather)
                        P.Navmesh.StopOwn();
                    provisionalPrepositionLoc = gatherLoc;
                    IceLogging.Info($"限定任務：等待中先前往任務 [{target}] 的採集點 {gatherLoc}（離玩家最近的路線點，目前距離 {Player.DistanceTo(gatherLoc):N1}），開放後從那裡開始。", ProvisionalHandle);
                    break;
                case Plan.PrepositionKind.Craft:
                    prepositionCaster.Start();
                    IceLogging.Info($"限定任務：下一個開放的 [{target}] 是製作任務，等待中先用宇宙返回回基地（最多 {DutyReturnCaster.GiveUpMs / 1000} 秒）。", ProvisionalHandle);
                    break;
            }
            provisionalPreposition = target;
            provisionalPrepositionKind = kind;
        }

        /// <summary>與 <see cref="Navmesh_MoveToMission"/> 不移動就放行的那幾種情況一致；可以就位回 null。</summary>
        private static string? PrepositionBlocker(uint missionId, Plan.PrepositionKind kind, out List<GatheringUtil.FisherSpotInfo>? holes, out Vector3 gatherLoc)
        {
            holes = null;
            gatherLoc = Vector3.Zero;
            if (!CosmicHelper.SheetMissionDict.TryGetValue(missionId, out var entry))
                return $"[{missionId}] 不在任務表裡";
            if (!C.MissionConfig.TryGetValue(missionId, out var config))
                return $"[{missionId}] 沒有任務設定";
            if (config.ManualMode)
                return $"[{missionId}] 設成手動模式";
            if (MissionSupport.IsUnsupported(missionId))
                return $"[{missionId}] 未支援";
            if (entry.TerritoryId != Player.Territory)
                return $"[{missionId}] 不在目前區域";
            switch (kind)
            {
                case Plan.PrepositionKind.Fish:
                    if (!P.Navmesh.Installed)
                        return "沒有安裝 vnavmesh";
                    if (!TryGetFishingHoles(entry.TerritoryId, entry.MapPosition, out holes))
                        return $"[{missionId}] 沒有釣點資料";
                    return null;
                case Plan.PrepositionKind.Gather:
                    if (!P.Navmesh.Installed)
                        return "沒有安裝 vnavmesh";
                    var route = GatheringRouteLoader.GetRoute(entry.TerritoryId, entry.MapPosition);
                    if (route == null || route.Count == 0)
                        return $"[{missionId}] 沒有採集路線資料";
                    gatherLoc = route.OrderBy(x => Player.DistanceTo(x.LandZone)).First().LandZone;
                    return null;
                case Plan.PrepositionKind.Craft:
                    if (!Task_Repair.TryGetHubCenter(out var center))
                        return $"目前區域 {Player.Territory} 沒有登記據點座標";
                    if (Player.DistanceTo(new Vector2(center.X, center.Z)) < Task_Repair.HubRadius)
                        return $"[{missionId}] 是製作任務，已經在基地範圍內";
                    return null;
                default:
                    return $"[{missionId}] 開工前不用移動";
            }
        }

        /// <summary>等待任務每幀呼叫：往選好的點走（或施放宇宙返回），到了就停手等開放。</summary>
        private static void TickProvisionalPreposition()
        {
            var target = provisionalPreposition;
            if (target == 0 || provisionalPrepositionArrived)
                return;

            switch (provisionalPrepositionKind)
            {
                case Plan.PrepositionKind.Fish:
                    if (fishingHoleMission != target || fishingHoleLoc == Vector3.Zero)
                    {
                        provisionalPreposition = 0;
                        IceLogging.ChatInfo($"限定任務：等待中先前往任務 [{target}] 釣點的選擇被清掉，改成開放後再前往。", ProvisionalHandle);
                        return;
                    }
                    if (!Task_NavmeshMove.NavToDestination(fishingHoleLoc))
                        return;
                    provisionalPrepositionArrived = true;
                    IceLogging.Info($"限定任務：等待中已抵達任務 [{target}] 的釣點 {fishingHoleLoc}，開放後直接接任務。", ProvisionalHandle);
                    return;
                case Plan.PrepositionKind.Gather:
                    if (!Task_NavmeshMove.NavToDestination(provisionalPrepositionLoc))
                        return;
                    provisionalPrepositionArrived = true;
                    IceLogging.Info($"限定任務：等待中已抵達任務 [{target}] 的採集點 {provisionalPrepositionLoc}，開放後從這裡開始。", ProvisionalHandle);
                    return;
                case Plan.PrepositionKind.Craft:
                    var outcome = prepositionCaster.Step(out var why);
                    if (outcome == DutyReturnCaster.Outcome.Pending)
                        return;
                    provisionalPrepositionArrived = true;
                    IceLogging.Info(outcome == DutyReturnCaster.Outcome.Arrived
                        ? $"限定任務：等待中已回到基地（{prepositionCaster.ElapsedSec:F1} 秒），開放後在基地接製作任務 [{target}]。"
                        : $"限定任務：等待中回基地放棄（{prepositionCaster.ElapsedSec:F1} 秒）：{why}；照舊在原地等。", ProvisionalHandle);
                    return;
            }
        }

        /// <summary>等待因停止、已有任務或勾選改變而結束：還在往釣點／採集點走就只停 ICE 自己的移動（宇宙返回施放中的不中斷）。</summary>
        private static void StopProvisionalPreposition(string reason)
        {
            if (provisionalPreposition == 0 || provisionalPrepositionArrived)
                return;
            var kind = provisionalPrepositionKind;
            provisionalPreposition = 0;
            if (kind == Plan.PrepositionKind.Craft || !P.Navmesh.Installed)
                return;
            // StopOwn 連算路中的那一筆也停，沒送過就不動作。
            var r = P.Navmesh.StopOwn();
            if (r.HadIssued)
                IceLogging.Info($"限定任務：等待結束（{reason}），停下前往{PrepositionLabel(kind)}的移動：{r.Why}（{r.Kind}）", ProvisionalHandle);
        }
    }
}
