using ECommons.GameHelpers;
using FFXIVClientStructs.FFXIV.Client.Game.WKS;
using ICE.Utilities.Cosmic_Helper;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using static ECommons.UIHelpers.AddonMasterImplementations.AddonMaster;
using Gap = ICE.Utilities.Cosmic_Helper.ProvisionalGapFillPlan;
using Plan = ICE.Utilities.Cosmic_Helper.ProvisionalWindowPlan;

namespace ICE.Scheduler.Tasks
{
    /// <remarks>
    /// 限定任務模式等開放的空檔先接一個任務填空（<c>C.ProvisionalGapFill</c>）。全部只在框架執行緒（任務佇列）跑。
    /// 候選先後：任務板上其他的限定／緊急任務（不限勾選；勾選的限定任務是要等的目標，不在裡面）→ 勾選的一般任務（最後備案）。
    /// 一次只接一個：做完回到找任務時重新判斷，還來得及就再接，來不及就照舊等（含先騎到釣點）。
    /// 換職業每個空檔最多一次；換過去任務板上沒有來得及的就照舊等，開放後由限定任務原本的換職業換回來。
    /// </remarks>
    internal static partial class Task_FindMission
    {
        private const string GapFillHandle = "[ICE: Provisional Gap Fill]";

        private sealed record GapFillContext(Plan.Decision Decision, List<uint> Candidates, DateTime DecidedUtc, DateTime OpensUtc)
        {
            /// <summary>限定、緊急分頁讀到的列：任務、分頁、在該分頁的順序。</summary>
            public List<(uint Id, BoardTab Tab, int Order)> Rows { get; } = [];

            /// <summary>限定／緊急沒接到的原因與候選說明；一般任務備案的那一行一起寫出來。</summary>
            public string? SpecialSkip { get; set; }
            public string SpecialPool { get; set; } = string.Empty;

            /// <summary>用了天氣預報估截止時的說明（接在每一行決定後面）；沒用＝空字串。</summary>
            public string DeadlineNote { get; init; } = string.Empty;
        }

        private static readonly BoardTab[] GapFillSpecialTabs = [BoardTab.Provisional, BoardTab.Critical];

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

        /// <summary>這次空檔不接（或接不到）：Information 每次記，聊天欄每個空檔只提示一次（<paramref name="chatReason"/> 給了就用它，log 才寫細節）。</summary>
        private static void GapFillSkip(string reason, double? secondsUntil, string? chatReason = null)
        {
            var until = secondsUntil is { } s ? $"離開放約 {Math.Max(0, s):F0} 秒，" : string.Empty;
            IceLogging.Info($"限定任務空檔：不接填空任務（{reason}），{until}照舊等。", GapFillHandle);
            if (gapFillChatted)
                return;
            gapFillChatted = true;
            IceLogging.ChatInfo($"限定任務：這次空檔不接任務填空（{chatReason ?? reason}），照舊等開放。", GapFillHandle);
        }

        /// <summary>等待的決策已經是 <see cref="Plan.DecisionKind.Wait"/>；接手（去找填空任務）回 true，否則呼叫端照舊等。</summary>
        private static bool TryBeginGapFill(Plan.Decision decision, IReadOnlyList<uint> candidates, DateTime decidedUtc)
        {
            var next = decision.Next!.Value;
            NoteGap(next.SourceId, decidedUtc.AddSeconds(next.SecondsUntil));

            var blocker = C.OnlyGrabMission ? "開了「只接任務」，接了也要自己做"
                : Gap.GapBlocker(decision, C.ProvisionalGapFillUseWeatherForecast, WeatherOverrideText(decision));
            gapPeerEstimates.Clear();
            var deadline = blocker == null ? Gap.GapWindowDeadline(decision, GapTargetSeconds) : new Gap.Deadline(next.SecondsUntil, next, 0);
            var windowNote = deadline.SecondsUntil > next.SecondsUntil + 1
                ? $"；截止＝[{deadline.Source.CandidateId}] 開放時段還來得及接的最後時刻（本機 {decidedUtc.AddSeconds(deadline.SecondsUntil).ToLocalTime():HH:mm:ss}，"
                  + $"開放後約 {deadline.SecondsUntil - next.SecondsUntil:F0} 秒）"
                : string.Empty;
            var ctx = new GapFillContext(decision, candidates.ToList(), decidedUtc, decidedUtc.AddSeconds(deadline.SecondsUntil))
            {
                DeadlineNote = DescribeForecastDeadline(decision, deadline, decidedUtc) + windowNote,
            };
            if (blocker == null && Gap.Budget(deadline.SecondsUntil, C.ProvisionalGapFillMarginSeconds, Gap.PrepositionSeconds(PrepositionAfterGap(ctx)), switchJob: false) <= 0)
                blocker = "空檔扣掉安全餘裕與固定成本後沒有剩";
            if (blocker != null)
            {
                GapFillSkip(blocker + ctx.DeadlineNote, deadline.SecondsUntil, blocker);
                return false;
            }

            foreach (var tab in GapFillSpecialTabs)
            {
                P.TaskManager.Enqueue(() => OpenGapFillTab(tab), $"Opening the {tab} tab to look for a gap filler");
                P.TaskManager.Enqueue(() => FrameDelay(16), "Delaying 16 frames for the tab");
                P.TaskManager.Enqueue(() => ReadGapFillTab(ctx, tab), $"Reading the {tab} tab for gap fillers");
            }
            P.TaskManager.Enqueue(() => CheckSpecialGapFiller(ctx), "Looking for a provisional or critical mission to fill the wait");
            return true;
        }

        /// <summary>候選裡有天氣限定、目前天氣卻不是這一期排定的天氣（緊急警報中）＝說明文字；否則 null。</summary>
        private static string? WeatherOverrideText(Plan.Decision decision)
        {
            if (!C.ProvisionalGapFillUseWeatherForecast || !decision.Openings.Any(o => o.Kind == Plan.OpeningKind.Weather))
                return null;
            if (WeatherForecastHandler.CurrentAndScheduledWeather() is not { } wx || wx.Current == wx.Scheduled)
                return null;
            static string Name(uint id) => ExcelHelper.WeatherSheet?.GetRowOrDefault(id)?.Name.ExtractText() ?? $"#{id}";
            return $"目前天氣「{Name(wx.Current)}」不是這一期排定的「{Name(wx.Scheduled)}」（緊急警報中）";
        }

        /// <summary>候選裡有天氣限定（用預報估開放）時的說明：最早的天氣預報時間、截止時間與由誰決定；沒有天氣候選＝空字串。</summary>
        private static string DescribeForecastDeadline(Plan.Decision decision, Gap.Deadline deadline, DateTime decidedUtc)
        {
            if (deadline.WeatherCount == 0)
                return string.Empty;
            Plan.Opening? firstWeather = null;
            foreach (var o in decision.Openings)
            {
                if (o.Kind == Plan.OpeningKind.Weather && (firstWeather == null || o.SecondsUntil < firstWeather.Value.SecondsUntil))
                    firstWeather = o;
            }
            var w = firstWeather!.Value;
            var src = deadline.Source;
            var by = src.Kind == Plan.OpeningKind.Weather
                ? $"天氣預報開始扣 {Gap.WeatherForecastSlackSeconds:F0} 秒寬限"
                : $"[{src.SourceId}] {DescribeOpening(src)}開放";
            return $"；天氣預報：{deadline.WeatherCount} 個天氣限定候選，最早 [{w.SourceId}]「{WeatherName(w.WeatherId)}」預報本機 "
                   + $"{decidedUtc.AddSeconds(w.SecondsUntil).ToLocalTime():HH:mm:ss} 開始；填空截止＝本機 {decidedUtc.AddSeconds(deadline.SecondsUntil).ToLocalTime():HH:mm:ss}（{by}）";
        }

        /// <summary>空檔結束後會先就位（釣點／採集點／回基地）＝要多留那段時間；用不截斷的等待判（這輪被單次上限截斷，之後那輪照樣會去）。</summary>
        private static Plan.PrepositionKind PrepositionAfterGap(GapFillContext ctx)
        {
            var d = ctx.Decision;
            var uncapped = d with { WaitSeconds = Math.Max(d.WaitSeconds, d.Next!.Value.SecondsUntil) };
            return PlanPreposition(uncapped, ctx.Candidates).Kind;
        }

        private static bool? OpenGapFillTab(BoardTab tab)
        {
            if (CosmicHelper.CurrentLunarMission != 0)
                return true;
            if (GenericHelpers.TryGetAddonMaster<WKSMission>("WKSMission", out var x) && x.IsAddonReady)
            {
                switch (tab)
                {
                    case BoardTab.Provisional: x.ProvisionalMissions(); break;
                    case BoardTab.Critical: x.CriticalMissions(); break;
                    default: x.BasicMissions(); break;
                }
                return true;
            }
            if (EzThrottler.Throttle("Opening the mission ui") && GenericHelpers.TryGetAddonMaster<WKSHud>("WKSHud", out var hud) && hud.IsAddonReady)
                hud.Mission();
            return false;
        }

        /// <summary>只抄任務 ID；分頁按鈕停用（例如沒有緊急任務）時讀到的是上一個分頁，由 <see cref="BoardTabFilter.Belongs"/> 濾掉。</summary>
        private static bool? ReadGapFillTab(GapFillContext ctx, BoardTab tab)
        {
            if (CosmicHelper.CurrentLunarMission != 0)
                return true;
            if (!GenericHelpers.TryGetAddonMaster<WKSMission>("WKSMission", out var x) || !x.IsAddonReady)
                return false;
            var i = 0;
            foreach (var m in x.StellerMissions)
                ctx.Rows.Add((m.MissionId, tab, i++));
            return true;
        }

        /// <summary>
        /// 這個任務用哪個職業做：目前職業做得了就用它（名次 0）；否則照 JobPrio 找第一個有可直接換過去套裝的（名次＝順位＋1）。
        /// 都沒有回 false。<paramref name="usable"/> 是這一輪的套裝檢查快取（每個職業只問一次）。
        /// </summary>
        private static bool TryPickJobForMission(HashSet<uint> jobs, uint job, Dictionary<uint, bool> usable, out uint useJob, out int jobRank)
        {
            useJob = 0;
            jobRank = 0;
            if (jobs.Contains(job))
            {
                useJob = job;
                return true;
            }
            for (var i = 0; i < C.JobPrio.Count && useJob == 0; i++)
            {
                var j = C.JobPrio[i];
                if (!jobs.Contains(j))
                    continue;
                if (!usable.TryGetValue(j, out var ok))
                    usable[j] = ok = GearsetHandler.HasUsableGearset((Job)j);
                if (ok)
                    (useJob, jobRank) = (j, i + 1);
            }
            return useJob != 0;
        }

        private static string MissionTypeLabel(ProvisionalTypes type) => type switch
        {
            ProvisionalTypes.Critical => "緊急",
            ProvisionalTypes.ProvisionalSequential => "連續",
            ProvisionalTypes.ProvisionalTimed => "時間限定",
            ProvisionalTypes.ProvisionalWeather => "天氣限定",
            _ => type.ToString(),
        };

        /// <summary>
        /// 任務板上其他的限定／緊急任務：不限勾選；排除正在等的目標、手動模式、ICE 跑不動、被拒絕暫停的，
        /// 以及要換職業卻沒有可直接換過去的套裝的。機甲行動不是任務板上的任務，不會出現在這裡。
        /// </summary>
        private static List<Gap.SpecialCandidate> GapFillSpecialPool(GapFillContext ctx, uint job, out string excluded)
        {
            var order = MissionPrioOrder();
            var waiting = ctx.Candidates.ToHashSet();
            var seen = new HashSet<uint>();
            var usable = new Dictionary<uint, bool>();
            int nWaiting = 0, nManual = 0, nUnsupported = 0, nRefused = 0, nNoGear = 0, nOther = 0;
            var rows = new List<(uint Id, CosmicHelper.CosmicInfo Info, global::ICE.Config.MissionSettings Config, ProvisionalTypes Type, uint Job, int JobRank, int Order)>();

            foreach (var (id, tab, boardOrder) in ctx.Rows.OrderBy(r => r.Tab == BoardTab.Provisional ? 0 : 1).ThenBy(r => r.Order))
            {
                if (seen.Contains(id))
                    continue;
                if (!CosmicHelper.SheetMissionDict.TryGetValue(id, out var info) || !BoardTabFilter.Belongs(tab, info.Attributes, info.Jobs, job)
                    || MissionTypeOrder.TypeOf(info.Attributes) is not { } type)
                    continue;
                seen.Add(id);
                if (waiting.Contains(id)) { nWaiting++; continue; }
                if (!C.MissionConfig.TryGetValue(id, out var config) || config.ManualMode) { nManual++; continue; }
                if (info.TerritoryId != Player.Territory) { nOther++; continue; }
                if (MissionSupport.IsUnsupported(id)) { nUnsupported++; continue; }
                if (IsRefusalSkipped(id)) { nRefused++; continue; }

                if (!TryPickJobForMission(info.Jobs, job, usable, out var useJob, out var jobRank)) { nNoGear++; continue; }
                rows.Add((id, info, config, type, useJob, jobRank, tab == BoardTab.Provisional ? boardOrder : 1000 + boardOrder));
            }

            // 讀不到金星狀態＝全部當沒金星（只照類型排），不是「全都金星」。
            var gold = ReadGoldState(rows.Select(r => r.Id));
            var pool = rows.Select(r => new Gap.SpecialCandidate(
                GapCandidate(r.Id, r.Job, r.Info, r.Config, sameJob: r.Job == job),
                MissionTypeOrder.Rank(order, r.Type), gold?.GetValueOrDefault(r.Id) ?? false, r.Job != job, r.JobRank, r.Order,
                C.PrioritizeVoucherMissions ? MissionVoucherValue(r.Id) : 0)).ToList();

            var parts = new List<string>();
            if (nWaiting > 0) parts.Add($"等待中的目標 {nWaiting}");
            if (nManual > 0) parts.Add($"手動模式 {nManual}");
            if (nOther > 0) parts.Add($"其他區域 {nOther}");
            if (nUnsupported > 0) parts.Add($"ICE 跑不動 {nUnsupported}");
            if (nRefused > 0) parts.Add($"被遊戲拒絕暫停中 {nRefused}");
            if (nNoGear > 0) parts.Add($"要換職業但沒有可用套裝 {nNoGear}");
            if (gold == null) parts.Add("讀不到金星狀態（只照類型排）");
            excluded = parts.Count == 0 ? "無" : string.Join("、", parts);
            return pool;
        }

        /// <summary>候選照挑選順序列出（最多 12 個）：[任務]類型 金星與否 預估。</summary>
        private static string DescribeSpecialPool(IReadOnlyList<Gap.SpecialCandidate> pool)
        {
            if (pool.Count == 0)
                return "無";
            var sb = new StringBuilder();
            var shown = 0;
            foreach (var c in Gap.OrderSpecial(pool))
            {
                if (shown == 12)
                {
                    sb.Append($"…共 {pool.Count} 個");
                    break;
                }
                if (shown++ > 0)
                    sb.Append('、');
                var id = c.Timing.MissionId;
                var type = CosmicHelper.SheetMissionDict.TryGetValue(id, out var info) && MissionTypeOrder.TypeOf(info.Attributes) is { } t ? MissionTypeLabel(t) : "?";
                var est = Gap.EstimateWithSource(c.Timing, out var src) is { } e
                    ? $"{e + Math.Max(0, c.Timing.ExtraSeconds):F0} 秒{src switch { Gap.EstimateSource.Limit => "（時限）", Gap.EstimateSource.Fallback => "（推估）", _ => string.Empty }}"
                    : "無預估";
                sb.Append($"[{id}]{type}{(c.Golded ? "已金星" : "沒金星")} {est}");
                if (c.Vouchers > 0)
                    sb.Append($" 票據 {VoucherText(id)}");
                if (c.SwitchJob)
                    sb.Append($" 換 {(Job)c.Timing.JobId}");
            }
            return sb.ToString();
        }

        private static string GapFillCosts(int margin, Plan.PrepositionKind preposition, bool switchJob)
            => $"安全餘裕 {margin}、固定 {Gap.OverheadSeconds:F0}"
               + (preposition == Plan.PrepositionKind.None ? string.Empty
                  : $"、之後{(preposition == Plan.PrepositionKind.Craft ? "回" : "前往")}{PrepositionLabel(preposition)} {Gap.PrepositionSeconds(preposition):F0}")
               + (switchJob ? $"、換職業 {Gap.JobSwitchSeconds:F0}" : string.Empty);

        /// <summary>先挑任務板上其他的限定／緊急任務；沒有來得及的才去一般分頁找勾選的一般任務。</summary>
        private static bool? CheckSpecialGapFiller(GapFillContext ctx)
        {
            if (CosmicHelper.CurrentLunarMission != 0)
                return true;

            var secondsUntil = (ctx.OpensUtc - DateTime.UtcNow).TotalSeconds;
            var margin = Gap.ClampMargin(C.ProvisionalGapFillMarginSeconds);
            var preposition = PrepositionAfterGap(ctx);
            var job = Player.JobId;

            var pool = GapFillSpecialPool(ctx, job, out var excluded);
            var pick = Gap.ChooseSpecial(pool, secondsUntil, margin, Gap.PrepositionSeconds(preposition), allowSwitch: !gapFillSwitchedJob);
            ctx.SpecialPool = $"候選（挑選順序）：{DescribeSpecialPool(pool)}；排除：{excluded}";

            if (pick.Chosen is { } chosen)
            {
                var id = chosen.Timing.MissionId;
                if (chosen.Vouchers > 0)
                {
                    var plain = Gap.ChooseSpecial(pool.Select(c => c with { Vouchers = 0 }).ToList(), secondsUntil, margin,
                                                  Gap.PrepositionSeconds(preposition), allowSwitch: !gapFillSwitchedJob);
                    NoteVoucherPick("限定任務空檔", plain.Chosen?.Timing.MissionId ?? 0, id);
                }
                var info = CosmicHelper.SheetMissionDict[id];
                var type = MissionTypeOrder.TypeOf(info.Attributes) is { } t ? MissionTypeLabel(t) : "?";
                var why = (chosen.Golded ? (pick.AllGolded ? "已金星；可接的全都金星，照任務優先度" : "已金星；沒金星的都來不及") : "沒金星")
                          + $"，預估 {pick.NeedSeconds:F0} 秒{pick.Source switch { Gap.EstimateSource.Limit => "（交件紀錄不足 3 筆，用任務時限）", Gap.EstimateSource.Fallback => "（交件紀錄不足又沒有時限，用推估）", _ => string.Empty }}"
                          + $"、可用 {pick.BudgetSeconds:F0} 秒＝空檔扣掉{GapFillCosts(margin, preposition, chosen.SwitchJob)}";

                if (chosen.SwitchJob)
                {
                    IceLogging.Info($"限定任務空檔：空檔 {secondsUntil:F0} 秒，要接{type}任務 [{id}]{info.Name}（{why}），先換到 {(Job)chosen.Timing.JobId}；"
                                    + $"換過去重新找任務時再接。{ctx.SpecialPool}{ctx.DeadlineNote}。", GapFillHandle);
                    SwitchJobForGapFill(chosen.Timing.JobId);
                    return true;
                }

                var tab = BoardTabFilter.TabOf(info.Attributes);
                P.TaskManager.InsertMulti(
                    new(() => OpenGapFillTab(tab), $"Opening the {tab} tab for the gap filler"),
                    new(() => FrameDelay(16), "Delaying 16 frames for the tab"),
                    new(() => TakeSpecialGapFiller(ctx, id, type, why, secondsUntil), "Taking the gap filler"));
                return true;
            }

            ctx.SpecialSkip = pick.Skip;
            InsertBasicGapFill(ctx);
            return true;
        }

        private static void InsertBasicGapFill(GapFillContext ctx)
            => P.TaskManager.InsertMulti(
                new(() => OpenGapFillTab(BoardTab.Basic), "Opening the standard tab to look for a gap filler"),
                new(() => FrameDelay(16), "Delaying 16 frames for the tab"),
                new(() => CheckGapFiller(ctx), "Looking for a checked regular mission to fill the provisional wait"));

        private static bool? TakeSpecialGapFiller(GapFillContext ctx, uint id, string type, string why, double secondsAtDecision)
        {
            if (CosmicHelper.CurrentLunarMission != 0)
                return true;
            if (!GenericHelpers.TryGetAddonMaster<WKSMission>("WKSMission", out var x) || !x.IsAddonReady)
                return false;
            var row = x.StellerMissions.FirstOrDefault(m => m.MissionId == id);
            if (row == null)
            {
                ctx.SpecialSkip = $"選到的{type}任務 [{id}] 換分頁後不在任務板上";
                InsertBasicGapFill(ctx);
                return true;
            }

            var name = CosmicHelper.SheetMissionDict[id].Name;
            IceLogging.Info($"限定任務空檔：空檔 {secondsAtDecision:F0} 秒，接{type}任務 [{id}]{name} 填空（{why}）。{ctx.SpecialPool}{ctx.DeadlineNote}。", GapFillHandle);
            if (!gapFillChatted)
            {
                gapFillChatted = true;
                IceLogging.ChatInfo($"限定任務：離開放還有約 {FormatWaitDuration(secondsAtDecision)}，先接{type}任務 [{id}]{name} 填空。", GapFillHandle);
            }
            BeginGapFillMission(id);
            row.Select();
            InsertGrabMission(id);
            return true;
        }

        private static void BeginGapFillMission(uint id)
        {
            gapFillMission = id;
            gapFillCompletionsAtTake = C.MissionConfig.TryGetValue(id, out var config) ? config.TotalCompletions : 0;
            gapFillTakenAt = Environment.TickCount64;
        }

        /// <summary>換職業後回到找任務的開頭重新判斷；這個空檔之後不再換。</summary>
        private static void SwitchJobForGapFill(uint switchTo)
        {
            gapFillSwitchedJob = true;
            jobSwitchDeadline = Environment.TickCount64 + JobSwitchTimeoutMs;
            P.TaskManager.Tasks.Clear();
            P.TaskManager.InsertMulti(
                new(() => RefreshMissionUi(), "Closing the mission board before changing job"),
                new(() => SwitchJobStep(switchTo), "Switching job to fill the provisional wait"));
            SchedulerMain.State = IceState.Start;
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
        {
            var times = (config.TurninRecords ?? []).Select(t => t.Time).ToList();
            return new(id, job, times, GapFillExtraSeconds(id, info, config, sameJob), info.TimeLimitSeconds, GapFallbackSeconds(info, times));
        }

        private const MissionAttributes WorkKinds = MissionAttributes.Craft | MissionAttributes.Gather | MissionAttributes.Fish;

        /// <summary>同 LevelGroup、同類（製作／採集／釣魚）任務各自的統計預估；一次空檔判斷內共用，開始判斷時清掉。</summary>
        private static readonly Dictionary<(uint Rank, MissionAttributes Kind), List<double>> gapPeerEstimates = new();

        /// <summary>統計不足又沒有時限時的保守預估（<see cref="Gap.FallbackSeconds"/>）；用不到或算不出＝0。</summary>
        private static double GapFallbackSeconds(CosmicHelper.CosmicInfo info, List<double> times)
        {
            if (info.TimeLimitSeconds > 0 || Gap.EstimateSeconds(times) != null)
                return 0;
            var key = (info.Rank, info.Attributes & WorkKinds);
            if (!gapPeerEstimates.TryGetValue(key, out var peers))
            {
                peers = new List<double>();
                foreach (var (id, cfg) in C.MissionConfig)
                {
                    if (!CosmicHelper.SheetMissionDict.TryGetValue(id, out var other) || other.Rank != key.Rank || (other.Attributes & WorkKinds) != key.Item2)
                        continue;
                    if (Gap.EstimateSeconds((cfg.TurninRecords ?? []).Select(t => t.Time).ToList()) is { } est)
                        peers.Add(est);
                }
                gapPeerEstimates[key] = peers;
            }
            return Gap.FallbackSeconds(times, peers) ?? 0;
        }

        /// <summary>算填空截止用：勾選的候選做完要多久（含前往）；完全估不出來時保守當 10 分鐘。</summary>
        private static double GapTargetSeconds(uint id)
        {
            if (!CosmicHelper.SheetMissionDict.TryGetValue(id, out var info) || !C.MissionConfig.TryGetValue(id, out var config))
                return GapUnknownTargetSeconds;
            var c = GapCandidate(id, Player.JobId, info, config, sameJob: true);
            return Gap.Estimate(c) is { } est ? est + Math.Max(0, c.ExtraSeconds) : GapUnknownTargetSeconds;
        }

        private const double GapUnknownTargetSeconds = 600;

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

        /// <summary>最後備案：勾選的一般任務（目前職業 → 換一次職業）。</summary>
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
            var costs = GapFillCosts(margin, preposition, switchJob: false);
            var special = $"限定／緊急：{ctx.SpecialSkip}（{ctx.SpecialPool}）";

            var pick = Gap.ChooseOnBoard(GapFillOffered(x, job), secondsUntil, margin, Gap.PrepositionSeconds(preposition));
            if (pick.MissionId != 0 && x.StellerMissions.FirstOrDefault(m => m.MissionId == pick.MissionId) is { } row)
            {
                var name = CosmicHelper.SheetMissionDict[pick.MissionId].Name;
                IceLogging.Info($"限定任務空檔：空檔 {secondsUntil:F0} 秒，接勾選的一般任務 [{pick.MissionId}]{name} 填空（預估 {pick.NeedSeconds:F0} 秒、餘裕 {secondsUntil - pick.NeedSeconds:F0} 秒；"
                                + $"可用 {pick.BudgetSeconds:F0} 秒＝空檔扣掉{costs} 秒）。{special}{ctx.DeadlineNote}。", GapFillHandle);
                if (!gapFillChatted)
                {
                    gapFillChatted = true;
                    IceLogging.ChatInfo($"限定任務：離開放還有約 {FormatWaitDuration(secondsUntil)}，先接一般任務 [{pick.MissionId}]{name} 填空（預估 {pick.NeedSeconds:F0} 秒）。", GapFillHandle);
                }
                BeginGapFillMission(pick.MissionId);
                row.Select();
                InsertGrabMission(pick.MissionId);
                return true;
            }

            var reason = "一般任務：" + (pick.Skip ?? "選到的任務不在任務板上");
            if (!gapFillSwitchedJob)
            {
                var tried = new HashSet<uint> { job };
                var (switchTo, jobPick) = Gap.ChooseJob(C.JobPrio, job, tried, GapFillOtherJobs(job), secondsUntil, margin, Gap.PrepositionSeconds(preposition));
                if (switchTo != 0)
                {
                    IceLogging.Info($"限定任務空檔：{special}；目前職業 {(Job)job} 也沒有可接的勾選一般任務（{reason}）；換到 {(Job)switchTo} 找填空任務"
                                    + $"（例：[{jobPick.MissionId}] 預估 {jobPick.NeedSeconds:F0} 秒、可用 {jobPick.BudgetSeconds:F0} 秒＝空檔扣掉{GapFillCosts(margin, preposition, switchJob: true)}）。"
                                    + $"換過去任務板上沒有來得及的就照舊等{ctx.DeadlineNote}。", GapFillHandle);
                    SwitchJobForGapFill(switchTo);
                    return true;
                }
                reason += $"；{jobPick.Skip}";
            }
            else
            {
                reason += "；這個空檔已經換過一次職業";
            }

            GapFillSkip($"{special}；{reason}{ctx.DeadlineNote}", secondsUntil, "任務板上其他的限定／緊急任務與勾選的一般任務都來不及做完或沒有耗時預估，細節在 log");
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
