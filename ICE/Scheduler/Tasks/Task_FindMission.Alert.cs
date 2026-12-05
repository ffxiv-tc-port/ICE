using ECommons.GameHelpers;
using ICE.Utilities.Cosmic_Helper;
using ICE.Utilities.MechaOps;
using System.Collections.Generic;
using System.Text;
using static ECommons.UIHelpers.AddonMasterImplementations.AddonMaster;
using Alert = ICE.Utilities.Cosmic_Helper.CriticalAlertPlan;

namespace ICE.Scheduler.Tasks
{
    /// <remarks>
    /// 緊急警報期間先做緊急任務（<c>C.CriticalFirstDuringAlert</c>）：每一輪找任務在各模式自己的流程之前先看緊急分頁。
    /// 警報＝緊急分頁上有緊急任務（遊戲只在警報期間派緊急任務）；不讀機甲行動那塊未驗證大小的警報資料。
    /// 限定任務模式勾選了緊急任務時，開關關著也照樣看，但只接勾選的。全部只在框架執行緒（任務佇列）跑。
    /// 換職業不改 <c>Mission_Settings.StartJob</c>：交件後照既有流程換回原本的職業（限定任務模式本來就不換回）。
    /// </remarks>
    internal static partial class Task_FindMission
    {
        private const string AlertHandle = "[ICE: Critical Alert]";

        /// <summary>這一場警報：聊天提示過、換職業失敗過的職業、上一次記的 log 指紋；緊急分頁變空就清掉。</summary>
        private static bool alertChatted;
        private static readonly HashSet<uint> alertFailedJobs = [];
        private static string alertLastSignature = string.Empty;
        private static long alertSwitchDeadline;

        /// <summary>看過緊急分頁、沒有可接的時的警報天氣（<see cref="Alert.ExhaustedWeather"/>）；限定任務等待用。</summary>
        private static uint alertExhaustedWeather;

        private sealed class AlertScan
        {
            public List<(uint Id, int Order)> Rows { get; } = [];
        }

        /// <summary>緊急分頁檢查這一輪要做什麼。</summary>
        private enum CriticalScanMode
        {
            /// <summary>「緊急警報期間先做緊急任務」開著：全部可接的都接。</summary>
            Take,
            /// <summary>開關關著、限定任務模式有勾緊急任務：只接勾選的。</summary>
            TakeChecked,
            /// <summary>都不接，只為「警報結束後回基地」判斷還有沒有這個模式會接的緊急任務。</summary>
            DetectOnly,
        }

        /// <summary>這一輪要不要先看緊急分頁。</summary>
        private static bool ShouldScanCritical(out CriticalScanMode mode)
        {
            mode = CriticalScanMode.Take;
            if (C.CriticalFirstDuringAlert)
                return true;
            mode = CriticalScanMode.TakeChecked;
            if (!IsGoldListRound && !C.XPRelicGrind && C.GrindProvisionals)
            {
                var territory = Player.Territory;
                foreach (var (id, config) in C.MissionConfig)
                {
                    if (config.Enabled && CosmicHelper.SheetMissionDict.TryGetValue(id, out var info)
                        && info.Attributes.HasFlag(MissionAttributes.Critical) && info.TerritoryId == territory)
                        return true;
                }
            }
            mode = CriticalScanMode.DetectOnly;
            return Task_CriticalReturn.HasPending;
        }

        /// <summary>這場警報做過緊急任務、現在 ICE 已經接不到下一個：回基地一次（取代各模式這一輪原本的流程）。</summary>
        private static bool TryReturnAfterAlert(string why, string detail)
        {
            if (!Task_CriticalReturn.TakePending(out var lastCritical))
                return false;
            IceLogging.Info($"緊急警報：{why}；這場警報做過緊急任務（最後是 [{lastCritical}]），現在回基地一次。{detail}", AlertHandle);
            P.TaskManager.Tasks.Clear();
            Task_HubActivities.RepairNpc = false;
            Task_HubActivities.RelicTurnin = false;
            Task_HubActivities.CosmoBuy = false;
            Task_HubActivities.CanGamba = false;
            Task_HubActivities.VoucherExchange = false;
            Task_HubActivities.CriticalMissionId = lastCritical;
            SchedulerMain.State = IceState.HubReturn;
            return true;
        }

        private static void EnqueueCriticalAlertCheck(CriticalScanMode mode)
        {
            var scan = new AlertScan();
            P.TaskManager.Enqueue(() => OpenGapFillTab(BoardTab.Critical), "Opening the critical tab to check for a red alert");
            P.TaskManager.Enqueue(() => FrameDelay(16), "Delaying 16 frames for the tab");
            P.TaskManager.Enqueue(() => ReadCriticalTab(scan), "Reading the critical tab");
            P.TaskManager.Enqueue(() => CheckCriticalAlert(scan, mode), "Taking a critical mission first during a red alert");
        }

        private static bool? ReadCriticalTab(AlertScan scan)
        {
            if (CosmicHelper.CurrentLunarMission != 0)
                return true;
            if (!GenericHelpers.TryGetAddonMaster<WKSMission>("WKSMission", out var x) || !x.IsAddonReady)
                return false;
            var i = 0;
            foreach (var m in x.StellerMissions)
                scan.Rows.Add((m.MissionId, i++));
            return true;
        }

        /// <summary>警報類型與剩餘時間：只在機甲行動視窗的緊急事件顯示開著時讀得到（那份快照由它取樣）。</summary>
        private static string DescribeAlert((uint Current, uint Scheduled)? weather)
        {
            static string Name(uint id) => ExcelHelper.WeatherSheet?.GetRowOrDefault(id)?.Name.ExtractText() ?? $"#{id}";
            var sb = new StringBuilder();
            if (weather is { } w)
                sb.Append(w.Current != w.Scheduled ? $"天氣「{Name(w.Current)}」（排定「{Name(w.Scheduled)}」）" : $"天氣「{Name(w.Current)}」＝排定天氣");
            else
                sb.Append("天氣讀不到");
            if (C.ShowMechaEmergency && MechaOpsMonitor.Emergency is { IsRedAlert: true } em)
            {
                var (shortName, _) = MechaEmergencyNames.Lookup(em.InfoRowId, em.InfoSubRowId);
                var now = em.ServerTimeNow;
                var left = em.EndTime > 0 && now > 0 ? em.EndTime - now : -1;
                sb.Append($"、{shortName ?? "?"}{(em.IsIncoming ? "預警中" : "進行中")}、剩餘 {(left >= 0 ? $"{left} 秒" : "?")}");
            }
            else
            {
                sb.Append("、類型／剩餘時間讀不到（機甲行動視窗的緊急事件顯示關著）");
            }
            return sb.ToString();
        }

        private static bool? CheckCriticalAlert(AlertScan scan, CriticalScanMode mode)
        {
            if (CosmicHelper.CurrentLunarMission != 0)
                return true;

            var job = Player.JobId;
            var seen = new HashSet<uint>();
            var usable = new Dictionary<uint, bool>();
            int nManual = 0, nUnsupported = 0, nRefused = 0, nOther = 0, nUnchecked = 0, nNoGear = 0;
            var rows = new List<(uint Id, bool Checked, uint Job, int JobRank, int Order)>();
            foreach (var (rowId, order) in scan.Rows)
            {
                var id = rowId;
                if (seen.Contains(id) || !CosmicHelper.SheetMissionDict.TryGetValue(id, out var info)
                    || !BoardTabFilter.Belongs(BoardTab.Critical, info.Attributes, info.Jobs, job))
                    continue;
                seen.Add(id);
                if (!C.MissionConfig.TryGetValue(id, out var config) || config.ManualMode) { nManual++; continue; }
                if (info.TerritoryId != Player.Territory) { nOther++; continue; }
                if (MissionSupport.IsUnsupported(id)) { nUnsupported++; continue; }
                if (IsRefusalSkipped(id)) { nRefused++; continue; }
                if (mode != CriticalScanMode.Take && !config.Enabled) { nUnchecked++; continue; }
                if (mode == CriticalScanMode.DetectOnly && !info.Jobs.Contains(job)) continue;

                uint useJob = 0;
                var jobRank = 0;
                if (info.Jobs.Contains(job))
                    useJob = job;
                else
                {
                    for (var i = 0; i < C.JobPrio.Count && useJob == 0; i++)
                    {
                        var j = C.JobPrio[i];
                        if (!info.Jobs.Contains(j))
                            continue;
                        if (!usable.TryGetValue(j, out var ok))
                            usable[j] = ok = GearsetHandler.HasUsableGearset((Job)j);
                        if (ok)
                            (useJob, jobRank) = (j, i + 1);
                    }
                    if (useJob == 0) { nNoGear++; continue; }
                }
                rows.Add((id, config.Enabled, useJob, jobRank, order));
            }

            var weather = WeatherForecastHandler.CurrentAndScheduledWeather();
            if (seen.Count == 0)
            {
                if (alertLastSignature.Length > 0)
                    IceLogging.Info($"緊急警報：緊急分頁沒有緊急任務了（{DescribeAlert(weather)}），照各模式原本的方式找任務。", AlertHandle);
                alertChatted = false;
                alertFailedJobs.Clear();
                alertLastSignature = string.Empty;
                alertExhaustedWeather = Alert.ExhaustedWeather(weather);
                TryReturnAfterAlert("緊急分頁沒有緊急任務了", $"（{DescribeAlert(weather)}）");
                return true;
            }

            var gold = ReadGoldState(rows.Select(r => r.Id));
            var pool = rows.Select(r => new Alert.Candidate(r.Id, r.Job, r.Checked, gold?.GetValueOrDefault(r.Id) ?? false, r.Job != job, r.JobRank, r.Order)).ToList();
            var pick = Alert.Choose(pool, alertFailedJobs);

            var excluded = new List<string>();
            if (nManual > 0) excluded.Add($"手動模式 {nManual}");
            if (nOther > 0) excluded.Add($"其他區域 {nOther}");
            if (nUnsupported > 0) excluded.Add($"ICE 跑不動 {nUnsupported}");
            if (nRefused > 0) excluded.Add($"被遊戲拒絕暫停中 {nRefused}");
            if (nUnchecked > 0) excluded.Add($"沒勾選 {nUnchecked}（「緊急警報期間先做緊急任務」關著，只接勾選的）");
            if (mode == CriticalScanMode.DetectOnly)
            {
                // 開關關著：這一輪不接，只看這個模式自己還會不會接（勾選、目前職業），不會就回基地。
                if (rows.Count == 0)
                    TryReturnAfterAlert($"緊急分頁的 {seen.Count} 個緊急任務都不是這個模式會接的（勾選且目前職業）", string.Empty);
                return true;
            }
            if (nNoGear > 0) excluded.Add($"要換職業但沒有可用套裝 {nNoGear}");
            if (gold == null) excluded.Add("讀不到金星狀態");
            var candidates = string.Join("、", Alert.Order(pool).Take(12).Select(c =>
                $"[{c.MissionId}]{(c.Checked ? "勾選" : "未勾選")}{(c.Golded ? "已金星" : "沒金星")}{(c.SwitchJob ? $" 換 {(Job)c.JobId}" : string.Empty)}"));
            var detail = $"{DescribeAlert(weather)}；候選（挑選順序）：{(candidates.Length == 0 ? "無" : candidates)}；排除：{(excluded.Count == 0 ? "無" : string.Join("、", excluded))}";

            if (pick.Chosen is not { } chosen)
            {
                alertExhaustedWeather = Alert.ExhaustedWeather(weather);
                var signature = $"skip|{detail}";
                if (signature != alertLastSignature)
                    IceLogging.Info($"緊急警報：緊急分頁有 {seen.Count} 個緊急任務，但沒有可接的（{pick.Skip}）；照各模式原本的方式找任務。{detail}", AlertHandle);
                alertLastSignature = signature;
                if (TryReturnAfterAlert($"緊急分頁有 {seen.Count} 個緊急任務，但沒有可接的（{pick.Skip}）", detail))
                    return true;
                AlertChatOnce($"緊急警報：緊急分頁上沒有 ICE 能接的緊急任務（{pick.Skip}），照常找任務。");
                return true;
            }

            var pickId = chosen.MissionId;
            var name = CosmicHelper.SheetMissionDict[pickId].Name;
            alertLastSignature = $"take|{pickId}";
            if (chosen.SwitchJob)
            {
                IceLogging.Info($"緊急警報：先做緊急任務 [{pickId}]{name}，要先換到 {(Job)chosen.JobId}，換過去重新找任務時再接。{detail}", AlertHandle);
                AlertChatOnce($"緊急警報：先換到 {(Job)chosen.JobId} 做緊急任務 [{pickId}]{name}。");
                alertSwitchDeadline = Environment.TickCount64 + JobSwitchTimeoutMs;
                P.TaskManager.Tasks.Clear();
                P.TaskManager.InsertMulti(
                    new(() => RefreshMissionUi(), "Closing the mission board before changing job"),
                    new(() => AlertSwitchJobStep(chosen.JobId), "Switching job for a critical mission"));
                SchedulerMain.State = IceState.Start;
                return true;
            }

            if (!GenericHelpers.TryGetAddonMaster<WKSMission>("WKSMission", out var x) || !x.IsAddonReady)
                return false;
            if (x.StellerMissions.FirstOrDefault(m => m.MissionId == pickId) is not { } row)
            {
                IceLogging.Info($"緊急警報：選到的緊急任務 [{pickId}] 不在緊急分頁上了，照各模式原本的方式找任務。{detail}", AlertHandle);
                return true;
            }
            IceLogging.Info($"緊急警報：先做緊急任務 [{pickId}]{name}。{detail}", AlertHandle);
            AlertChatOnce($"緊急警報：先做緊急任務 [{pickId}]{name}。");
            row.Select();
            InsertGrabMission(pickId);
            return true;
        }

        private static void AlertChatOnce(string message)
        {
            if (alertChatted)
                return;
            alertChatted = true;
            IceLogging.ChatInfo(message, AlertHandle);
        }

        /// <summary>和 <see cref="SwitchJobStep"/> 相同但不改 StartJob；逾時就記下這個職業，這場警報不再換過去。</summary>
        private static bool? AlertSwitchJobStep(uint jobId)
        {
            if (Player.JobId == jobId)
            {
                alertSwitchDeadline = 0;
                IceLogging.Info($"緊急警報：已經換到 {(Job)jobId}，重新找任務。", AlertHandle);
                return true;
            }
            if (alertSwitchDeadline != 0 && Environment.TickCount64 > alertSwitchDeadline)
            {
                alertSwitchDeadline = 0;
                alertFailedJobs.Add(jobId);
                IceLogging.Info($"緊急警報：等了 {JobSwitchTimeoutMs / 1000} 秒還是沒能換到 {(Job)jobId}，這場警報不再換過去。", AlertHandle);
                return true;
            }
            GearsetHandler.TaskClassChange((Job)jobId);
            return false;
        }
    }
}
