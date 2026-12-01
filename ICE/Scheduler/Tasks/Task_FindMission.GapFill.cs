using ECommons.GameHelpers;
using FFXIVClientStructs.FFXIV.Client.Game.WKS;
using ICE.Utilities.Cosmic_Helper;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using static ECommons.UIHelpers.AddonMasterImplementations.AddonMaster;
using Gap = ICE.Utilities.Cosmic_Helper.ProvisionalGapFillPlan;
using Plan = ICE.Utilities.Cosmic_Helper.ProvisionalWindowPlan;

namespace ICE.Scheduler.Tasks
{
    /// <remarks>
    /// 限定任務模式等開放的空檔先接一個勾選的一般任務（<c>C.ProvisionalGapFill</c>）。全部只在框架執行緒（任務佇列）跑。
    /// 一次只接一個：做完回到找任務時重新判斷，還來得及就再接，來不及就照舊等（含先騎到釣點）。
    /// 換職業每個空檔最多一次；換過去任務板上沒有來得及的就照舊等，開放後由限定任務原本的換職業換回來。
    /// </remarks>
    internal static partial class Task_FindMission
    {
        private const string GapFillHandle = "[ICE: Provisional Gap Fill]";

        private sealed record GapFillContext(Plan.Decision Decision, List<uint> Candidates, DateTime DecidedUtc, DateTime OpensUtc);

        /// <summary>目前這個空檔＝哪個任務在什麼時候開放；換了空檔就清掉「已換過職業」與聊天提示。</summary>
        private static uint gapFillSource;
        private static DateTime gapFillOpens;
        private static bool gapFillSwitchedJob;
        private static bool gapFillChatted;

        /// <summary>正在做的填空任務；回到找任務時寫一行結果後清掉。</summary>
        private static uint gapFillMission;
        private static int gapFillCompletionsAtTake;
        private static long gapFillTakenAt;

        private static void ResetGapFill()
        {
            gapFillSource = 0;
            gapFillOpens = default;
            gapFillSwitchedJob = false;
            gapFillChatted = false;
            gapFillMission = 0;
        }

        private static void NoteGap(uint source, DateTime opensUtc)
        {
            if (source == gapFillSource && Math.Abs((opensUtc - gapFillOpens).TotalSeconds) <= 60)
                return;
            gapFillSource = source;
            gapFillOpens = opensUtc;
            gapFillSwitchedJob = false;
            gapFillChatted = false;
        }

        /// <summary>這次空檔不接（或接不到）：Information 每次記，聊天欄每個空檔只提示一次。</summary>
        private static void GapFillSkip(string reason, double? secondsUntil)
        {
            var until = secondsUntil is { } s ? $"離開放約 {Math.Max(0, s):F0} 秒，" : string.Empty;
            IceLogging.Info($"限定任務空檔：不接填空任務（{reason}），{until}照舊等。", GapFillHandle);
            if (gapFillChatted)
                return;
            gapFillChatted = true;
            IceLogging.ChatInfo($"限定任務：這次空檔不接一般任務填空（{reason}），照舊等開放。", GapFillHandle);
        }

        /// <summary>等待的決策已經是 <see cref="Plan.DecisionKind.Wait"/>；接手（去找填空任務）回 true，否則呼叫端照舊等。</summary>
        private static bool TryBeginGapFill(Plan.Decision decision, IReadOnlyList<uint> candidates, DateTime decidedUtc)
        {
            var next = decision.Next!.Value;
            var opensUtc = decidedUtc.AddSeconds(next.SecondsUntil);
            NoteGap(next.SourceId, opensUtc);

            var ctx = new GapFillContext(decision, candidates.ToList(), decidedUtc, opensUtc);
            var blocker = C.OnlyGrabMission ? "開了「只接任務」，接了也要自己做" : Gap.GapBlocker(decision);
            if (blocker == null && Gap.Budget(next.SecondsUntil, C.ProvisionalGapFillMarginSeconds, PrepositionAfterGap(ctx), switchJob: false) <= 0)
                blocker = "空檔扣掉安全餘裕與固定成本後沒有剩";
            if (blocker != null)
            {
                GapFillSkip(blocker, next.SecondsUntil);
                return false;
            }

            P.TaskManager.Enqueue(OpenBasicTabForGapFill, "Opening the standard tab to look for a gap filler");
            P.TaskManager.Enqueue(() => FrameDelay(16), "Delaying 16 frames for the tab");
            P.TaskManager.Enqueue(() => CheckGapFiller(ctx), "Looking for a mission to fill the provisional wait");
            return true;
        }

        /// <summary>空檔結束後會先騎到釣點＝要多留騎過去的時間；用不截斷的等待判（這輪被單次上限截斷，之後那輪照樣會去）。</summary>
        private static bool PrepositionAfterGap(GapFillContext ctx)
        {
            if (!C.ProvisionalPrepositionFishing)
                return false;
            var d = ctx.Decision;
            var uncapped = d with { WaitSeconds = Math.Max(d.WaitSeconds, d.Next!.Value.SecondsUntil) };
            return Plan.PrepositionTarget(uncapped, ctx.Candidates.ToHashSet(), IsFishingNavMission).Skip == null;
        }

        private static bool? OpenBasicTabForGapFill()
        {
            if (CosmicHelper.CurrentLunarMission != 0)
                return true;
            if (GenericHelpers.TryGetAddonMaster<WKSMission>("WKSMission", out var x) && x.IsAddonReady)
            {
                x.BasicMissions();
                return true;
            }
            if (EzThrottler.Throttle("Opening the mission ui") && GenericHelpers.TryGetAddonMaster<WKSHud>("WKSHud", out var hud) && hud.IsAddonReady)
                hud.Mission();
            return false;
        }

        /// <summary>和一般任務分頁建池（<see cref="RefreshSelectedMissions"/>）同一套排除，外加手動模式、多職業與被拒絕暫停的任務。</summary>
        private static bool GapFillEligible(uint id, [NotNullWhen(true)] out CosmicHelper.CosmicInfo? info,
                                            [NotNullWhen(true)] out global::ICE.Config.MissionSettings? config)
        {
            config = null;
            if (!CosmicHelper.SheetMissionDict.TryGetValue(id, out info))
                return false;
            if (BoardTabFilter.TabOf(info.Attributes) != BoardTab.Basic || info.Rank is < 1 or > 5)
                return false;
            if (!C.MissionConfig.TryGetValue(id, out config) || !config.Enabled || config.ManualMode)
                return false;
            return info.TerritoryId == Player.Territory && !MissionSupport.IsUnsupported(id) && !IsRefusalSkipped(id);
        }

        /// <summary>接任務之前統計沒算到的時間：採集／釣魚要先前往；採集配置要求的開始 GP 不夠就再加等 GP 的上限。</summary>
        private static double GapFillExtraSeconds(uint id, CosmicHelper.CosmicInfo info, global::ICE.Config.MissionSettings config, bool sameJob)
        {
            var extra = 0.0;
            if (info.Attributes.HasFlag(MissionAttributes.Gather) || info.Attributes.HasFlag(MissionAttributes.Fish))
                extra += Gap.MoveToMissionSeconds;
            if (info.Attributes.HasFlag(MissionAttributes.Gather)
                && (C.GatherProfiles.TryGetValue(config.GProfileId, out var profile) || C.GatherProfiles.TryGetValue(0, out profile))
                && profile.MinimumGp > 0
                && (!sameJob || PlayerHelper.GetGp() < Math.Min(profile.MinimumGp, PlayerHelper.MaxGp())))
                extra += MinimumGpWaitLimitMs / 1000.0;
            return extra;
        }

        private static Gap.Candidate GapCandidate(uint id, uint job, CosmicHelper.CosmicInfo info, global::ICE.Config.MissionSettings config, bool sameJob)
            => new(id, job, (config.TurninRecords ?? []).Select(t => t.Time).ToList(), GapFillExtraSeconds(id, info, config, sameJob));

        /// <summary>任務板一般分頁上、目前職業可接的勾選任務，照「任務優先度」的階級順序；開了「沒金星的優先」再把未金星排前面。</summary>
        private static unsafe List<Gap.Candidate> GapFillOffered(WKSMission board, uint job)
        {
            var rankOrder = RankOrder().ToList();
            int RankIndex(uint rank) => rankOrder.IndexOf(rank switch { 5 => "ExA", 4 => "A", 3 => "B", 2 => "C", _ => "D" });

            var rows = new List<(Gap.Candidate C, int Rank, int Gold)>();
            var manager = C.PrioritizeUngoldedMissions ? WKSManager.Instance() : null;
            foreach (var m in board.StellerMissions)
            {
                var id = m.MissionId;
                if (!GapFillEligible(id, out var info, out var config) || !BoardTabFilter.Belongs(BoardTab.Basic, info.Attributes, info.Jobs, job))
                    continue;
                var gold = manager != null && manager->IsMissionGolded(id) ? 1 : 0;
                rows.Add((GapCandidate(id, job, info, config, sameJob: true), RankIndex(info.Rank), gold));
            }
            return rows.OrderBy(r => r.Rank).ThenBy(r => r.Gold).Select(r => r.C).ToList();
        }

        /// <summary>其他職業（有可直接換過去的套裝）勾選的單一職業一般任務；建置階段還沒開放的不算。</summary>
        private static List<Gap.Candidate> GapFillOtherJobs(uint currentJob)
        {
            var usable = new Dictionary<uint, bool>();
            var list = new List<Gap.Candidate>();
            foreach (var (id, _) in C.MissionConfig)
            {
                if (!GapFillEligible(id, out var info, out var config) || info.Jobs.Count != 1)
                    continue;
                var job = info.Jobs.First();
                if (job == currentJob || MissionStage.Check(id).State == MissionStage.State.Locked)
                    continue;
                if (!usable.TryGetValue(job, out var ok))
                    usable[job] = ok = GearsetHandler.HasUsableGearset((Job)job);
                if (ok)
                    list.Add(GapCandidate(id, job, info, config, sameJob: false));
            }
            return list;
        }

        private static bool? CheckGapFiller(GapFillContext ctx)
        {
            if (CosmicHelper.CurrentLunarMission != 0)
                return true;
            if (!GenericHelpers.TryGetAddonMaster<WKSMission>("WKSMission", out var x) || !x.IsAddonReady)
                return false;

            var secondsUntil = (ctx.OpensUtc - DateTime.UtcNow).TotalSeconds;
            var margin = Gap.ClampMargin(C.ProvisionalGapFillMarginSeconds);
            var preposition = PrepositionAfterGap(ctx);
            var job = Player.JobId;
            var costs = $"安全餘裕 {margin}、固定 {Gap.OverheadSeconds:F0}" + (preposition ? $"、之後騎到釣點 {Gap.PrepositionTravelSeconds:F0}" : string.Empty);

            var pick = Gap.ChooseOnBoard(GapFillOffered(x, job), secondsUntil, margin, preposition);
            if (pick.MissionId != 0 && x.StellerMissions.FirstOrDefault(m => m.MissionId == pick.MissionId) is { } row)
            {
                var name = CosmicHelper.SheetMissionDict[pick.MissionId].Name;
                IceLogging.Info($"限定任務空檔：空檔 {secondsUntil:F0} 秒，接填空任務 [{pick.MissionId}]{name}（預估 {pick.NeedSeconds:F0} 秒、餘裕 {secondsUntil - pick.NeedSeconds:F0} 秒；"
                                + $"可用 {pick.BudgetSeconds:F0} 秒＝空檔扣掉{costs} 秒）。", GapFillHandle);
                if (!gapFillChatted)
                {
                    gapFillChatted = true;
                    IceLogging.ChatInfo($"限定任務：離開放還有約 {FormatWaitDuration(secondsUntil)}，先接一般任務 [{pick.MissionId}]{name} 填空（預估 {pick.NeedSeconds:F0} 秒）。", GapFillHandle);
                }
                gapFillMission = pick.MissionId;
                gapFillCompletionsAtTake = C.MissionConfig[pick.MissionId].TotalCompletions;
                gapFillTakenAt = Environment.TickCount64;
                row.Select();
                InsertGrabMission(pick.MissionId);
                return true;
            }

            var reason = pick.Skip ?? "選到的任務不在任務板上";
            if (!gapFillSwitchedJob)
            {
                var tried = new HashSet<uint> { job };
                var (switchTo, jobPick) = Gap.ChooseJob(C.JobPrio, job, tried, GapFillOtherJobs(job), secondsUntil, margin, preposition);
                if (switchTo != 0)
                {
                    gapFillSwitchedJob = true;
                    IceLogging.Info($"限定任務空檔：目前職業 {(Job)job} 沒有可接的（{reason}）；換到 {(Job)switchTo} 找填空任務"
                                    + $"（例：[{jobPick.MissionId}] 預估 {jobPick.NeedSeconds:F0} 秒、可用 {jobPick.BudgetSeconds:F0} 秒＝空檔扣掉{costs}、換職業 {Gap.JobSwitchSeconds:F0} 秒）。"
                                    + "換過去任務板上沒有來得及的就照舊等。", GapFillHandle);
                    jobSwitchDeadline = Environment.TickCount64 + JobSwitchTimeoutMs;
                    P.TaskManager.Tasks.Clear();
                    P.TaskManager.InsertMulti(
                        new(() => RefreshMissionUi(), "Closing the mission board before changing job"),
                        new(() => SwitchJobStep(switchTo), "Switching job to fill the provisional wait"));
                    SchedulerMain.State = IceState.Start;
                    return true;
                }
                reason += $"；{jobPick.Skip}";
            }
            else
            {
                reason += "；這個空檔已經換過一次職業";
            }

            GapFillSkip(reason, secondsUntil);
            x.ProvisionalMissions();
            StartProvisionalWait(ctx.Decision, ctx.Candidates, ctx.DecidedUtc);
            return true;
        }

        /// <summary>限定任務模式回到找任務時呼叫：上一個是填空任務就記結果，超過開放時間再在聊天欄提示一次。</summary>
        private static void NoteGapFillReturned()
        {
            if (gapFillMission == 0 || CosmicHelper.CurrentLunarMission != 0)
                return;
            var id = gapFillMission;
            gapFillMission = 0;
            var done = C.MissionConfig.TryGetValue(id, out var config) && config.TotalCompletions > gapFillCompletionsAtTake;
            var elapsed = (Environment.TickCount64 - gapFillTakenAt) / 1000.0;
            var left = (gapFillOpens - DateTime.UtcNow).TotalSeconds;
            var leftText = left >= 0 ? $"離開放還有 {left:F0} 秒" : $"已經開放 {-left:F0} 秒";
            IceLogging.Info(done
                ? $"限定任務空檔：填空任務 [{id}] 做完（從決定接到回來 {elapsed:F0} 秒），{leftText}。"
                : $"限定任務空檔：填空任務 [{id}] 結束但沒有新的交件紀錄（沒接成或放棄；經過 {elapsed:F0} 秒），{leftText}。", GapFillHandle);
            if (left < 0)
                IceLogging.ChatInfo($"限定任務：填空任務 [{id}] 超出預估，等的任務已經開放 {FormatWaitDuration(-left)}。", GapFillHandle);
        }
    }
}
