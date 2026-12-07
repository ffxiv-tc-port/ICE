using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.Gui.Toast;
using ECommons.GameHelpers;
using FFXIVClientStructs.FFXIV.Client.Game;
using ICE.Utilities.Cosmic_Helper;

namespace ICE.Scheduler.Tasks
{
    internal class Task_NavmeshMove
    {
        /// <summary>ICE 導航期間要求 vnavmesh 使用的路徑容許值。刻意＝vnavmesh 自己的預設值。</summary>
        /// <remarks>
        /// ⚠️ 這個值<b>不是</b>多餘的：別的外掛（例：AutoDuty 拿不到租約時）會把 vnavmesh 的同一個全域欄位
        /// 改成別的數字，所以 ICE 開路前重設它是有作用的。
        /// </remarks>
        private const float NavigationTolerance = 0.25f;

        public static bool? Task_NavTo(Vector3 pos, bool waitForBusy = true, float distance = 2.0f, bool stayMounted = false)
        {
            bool usingCosmoliner = Svc.Condition[ConditionFlag.Unknown101];
            bool mounted = Player.Mounted;
            // 🔴 CurrentLunarMission **0 代表沒有任務**（SchedulerMain 與 Task_AbandonMission 都拿 `== 0` 當「任務已被取消」的判準），
            //    所以「任務進行中」是 `!= 0`；寫反的話底下 UseMountInMission／UseMountOutsideMission 兩個設定的行為
            //    會互相對調，而且沒有任何錯誤訊息。
            //    ⚠️ 同一份判定在下面的 NavToDestination 還有一份，兩處必須一起改。
            bool inMission = CosmicHelper.CurrentLunarMission != 0;
            float minMountDistance = C.MountRadius;
            float dismountDistance = C.DismountRadius;

            if (!P.Navmesh.Installed)
            {
                IceLogging.Info("We seem to be missing navmesh... so we're just going to exit here");
                return true;
            }
            else if (P.Navmesh.IsRunning())
            {
                if (HandleStall(pos))
                    return false;

                if (!mounted && Player.DistanceTo(pos) > minMountDistance)
                {
                    if (inMission && C.UseMountInMission)
                    {
                        if (EzThrottler.Throttle("Using mount"))
                            Utils.MountAction();
                    }
                    else if (!inMission && C.UseMountOutsideMission)
                    {
                        if (EzThrottler.Throttle("Using mount"))
                            Utils.MountAction();
                    }
                }

                if (Player.DistanceTo(pos) <= dismountDistance && !stayMounted)
                {
                    if (EzThrottler.Throttle("Dismounting the mount"))
                    {
                        Utils.Dismount();
                    }
                }

                if (Player.IsMoving && waitForBusy)
                {
                    if (EzThrottler.Throttle("Throttle message tehe"))
                        IceLogging.Verbose("We're currently moving, and we were told to wait for us to NOT be moving so... yeah, we waiting");

                    return false;
                }
                else if (!waitForBusy && Player.DistanceTo(pos) <= distance)
                {
                    if (EzThrottler.Throttle("Telling navmesh to stop"))
                    {
                        IceLogging.Debug("We're within stopping distance, so stopping navmesh");
                        P.Navmesh.Stop();
                    }
                }

                if (usingCosmoliner)
                {
                    if (EzThrottler.Throttle("Telling navmesh to stop"))
                        P.Navmesh.Stop();
                }
            }
            else if (!P.Navmesh.IsReady())
            {
                if (EzThrottler.Throttle("Waiting on navmesh", 1000))
                {
                    var navProgress = P.Navmesh.BuildProgress();
                    IceLogging.Debug($"Waiting for navmesh to finish building. Currently at: {navProgress:N2}");
                }
            }
            else if (!P.Navmesh.IsRunning())
            {
                // We're here, which means it's time to start fresh for navmesh
                if (usingCosmoliner)
                {
                    // We don't want navmesh/any checks to be running while using the cosmoliner, so just exiting out
                    return false;
                }

                if (Player.DistanceTo(pos) < distance)
                {
                    if (mounted && !stayMounted)
                    {
                        if (EzThrottler.Throttle("Dismounting the mount"))
                        {
                            Utils.Dismount();
                        }
                        return false;
                    }
                    else if (Player.IsJumping)
                    {
                        return false;
                    }
                    else
                    {
                        IceLogging.Debug("We've met the distance threshold, continuing on");
                        ResetInfo();
                        // 導航結束：把容許值租約還回去，vnavmesh 立刻恢復使用者自己的設定。
                        // 📌 沒持有租約時是無操作；就算這一步沒被走到，租約也會自己逾時還原。
                        P.Navmesh.ReleaseToleranceLease("已抵達目的地");
                        return true;
                    }
                }
                else
                {
                    if (EzThrottler.Throttle("Telling navmesh to start"))
                    {
                        // 🔴 走租約（ApplyTolerance）而不是直接 SetTolerance：後者是對 vnavmesh **全域**欄位的單向寫入，
                        //    沒有任何人會還原。租約在 ICE 結束導航、被卸載或當掉時由 vnavmesh 自己還原成使用者的值；
                        //    舊版 vnavmesh 沒有租約端點時會自動退回直接寫入。
                        P.Navmesh.ApplyTolerance(NavigationTolerance);
                        IceLogging.Debug($"We're setting the tolerance to {NavigationTolerance}f here");
                        IceLogging.DestinationLogs.Log(pos);
                        P.Navmesh.PathfindAndMoveTo(pos, false);
                    }
                }
            }

            return false;
        }

        public static bool NavToDestination(Vector3 pos, bool waitForBusy = true, float distance = 2.0f, bool stayMounted = false)
        {
            bool usingCosmoliner = Svc.Condition[ConditionFlag.Unknown101];
            bool mounted = Player.Mounted;
            // 與 Task_NavTo 同一份判定（`!= 0` 才是任務進行中），兩處必須一起改。
            bool inMission = CosmicHelper.CurrentLunarMission != 0;
            float minMountDistance = C.MountRadius;
            float dismountDistance = C.DismountRadius;

            if (!P.Navmesh.Installed)
            {
                IceLogging.Info("We seem to be missing navmesh... so we're just going to exit here");
                return true;
            }
            else if (P.Navmesh.IsRunning())
            {
                if (HandleStall(pos))
                    return false;

                if (!mounted && Player.DistanceTo(pos) > minMountDistance)
                {
                    if (inMission && C.UseMountInMission)
                    {
                        if (EzThrottler.Throttle("Using mount"))
                            Utils.MountAction();
                    }
                    else if (!inMission && C.UseMountOutsideMission)
                    {
                        if (EzThrottler.Throttle("Using mount"))
                            Utils.MountAction();
                    }
                }

                if (Player.DistanceTo(pos) <= dismountDistance && !stayMounted)
                {
                    if (EzThrottler.Throttle("Dismounting the mount"))
                    {
                        Utils.Dismount();
                    }
                }

                if (Player.IsMoving && waitForBusy)
                {
                    if (EzThrottler.Throttle("Throttle message tehe", 2000))
                        IceLogging.Verbose("We're currently moving, and we were told to wait for us to NOT be moving so... yeah, we waiting");

                    return false;
                }
                else if (!waitForBusy && Player.DistanceTo(pos) <= distance)
                {
                    if (EzThrottler.Throttle("Telling navmesh to stop"))
                    {
                        IceLogging.Debug("We're within stopping distance, so stopping navmesh");
                        P.Navmesh.Stop();
                    }
                }

                if (usingCosmoliner)
                {
                    if (EzThrottler.Throttle("Telling navmesh to stop"))
                        P.Navmesh.Stop();
                }
            }
            else if (!P.Navmesh.IsReady())
            {
                if (EzThrottler.Throttle("Waiting on navmesh", 1000))
                {
                    var navProgress = P.Navmesh.BuildProgress();
                    IceLogging.Debug($"Waiting for navmesh to finish building. Currently at: {navProgress:N2}");
                }
            }
            else if (!P.Navmesh.IsRunning())
            {
                // We're here, which means it's time to start fresh for navmesh
                if (usingCosmoliner || Player.IsJumping)
                {
                    // We don't want navmesh/any checks to be running while using the cosmoliner, so just exiting out
                    return false;
                }

                if (Player.DistanceTo(pos) < distance)
                {
                    if (mounted && !stayMounted)
                    {
                        if (EzThrottler.Throttle("Dismounting the mount"))
                        {
                            Utils.Dismount();
                        }
                        return false;
                    }
                    else
                    {
                        IceLogging.Debug("We've met the distance threshold, continuing on");
                        ResetInfo();
                        return true;
                    }
                }
                else
                {
                    if (EzThrottler.Throttle("Telling navmesh to start"))
                    {
                        IceLogging.DestinationLogs.Log(pos);
                        P.Navmesh.PathfindAndMoveTo(pos, false);
                    }
                }
            }

            return false;
        }

        /// <summary>
        /// 卡住偵測，兩道共用同一份「停掉重算」額度（<see cref="NavStallBudget.MaxRecomputes"/> 次，換目的地或抵達才歸零）：
        /// ① 使用者開了 <c>JumpIfStuck</c>：ICE 自己的錨點，停在原地超過 <see cref="StuckMs"/> 先跳一次，仍沒動就停掉重算；
        ///    中間有一段沒在走（算路中、宇宙航線）就重設錨點。
        /// ② 不論設定：vnavmesh 回報 ICE 自己的路超過門檻沒有進展就停掉重算；額度用完再卡住就停下 ICE 並在聊天欄說明。
        /// 只在框架執行緒讀寫。
        /// </summary>
        private static Vector3 _target;
        private static long _lastCheckMs;
        private static Vector3 _anchorPos;
        private static bool _anchorValid;
        private static long _anchorMs;
        private static bool _jumped;
        private static bool _gaveUpLogged;
        private static long _lastStallCallMs;
        private const long NewTripGapMs = 60_000;
        private static readonly NavStallBudget _budget = new();
        private const float StuckDistance = 1.0f;
        private const long StuckMs = 3000;
        private const string StallHandle = "[導航卡住]";

        /// <summary>導航中每幀呼叫。回 true＝這一幀已經處理卡住（跳躍、停掉重算或停下 ICE），呼叫端回 false。</summary>
        private static bool HandleStall(Vector3 target)
        {
            // 隔很久才又進來＝另一趟導航（中途被停下或換流程），額度不沿用上一趟的。
            var nowMs = Environment.TickCount64;
            var newTrip = nowMs - _lastStallCallMs > NewTripGapMs;
            _lastStallCallMs = nowMs;
            if (newTrip || Vector3.Distance(target, _target) > StuckDistance)
            {
                ResetInfo();
                _target = target;
            }

            if (C.JumpIfStuck && CheckAndHandleStuck())
                return true;
            return CheckVnavNoProgress(target);
        }

        private static unsafe bool CheckAndHandleStuck()
        {
            var currentPos = Player.Position;
            var nowMs = Environment.TickCount64;

            var gap = nowMs - _lastCheckMs > 500;
            _lastCheckMs = nowMs;
            if (gap || !_anchorValid || Vector3.Distance(currentPos, _anchorPos) > StuckDistance)
            {
                _anchorPos = currentPos;
                _anchorValid = true;
                _anchorMs = nowMs;
                _jumped = false;
                return false;
            }

            if (nowMs - _anchorMs <= StuckMs)
                return false;

            if (_budget.Exhausted)
            {
                if (!_gaveUpLogged)
                {
                    _gaveUpLogged = true;
                    IceLogging.Info($"卡住自動脫困已試 {NavStallBudget.MaxRecomputes} 次仍沒離開原地（{currentPos.X:F1}, {currentPos.Y:F1}, {currentPos.Z:F1}），這段導航不再跳躍或重算路；vnavmesh 再回報超過 {NavStallBudget.GroundThresholdMs / 1000} 秒沒有進展就停下 ICE（舊版 vnavmesh 沒有這項回報＝照舊等）。", "[Nav Stuck]");
                }
                return false;
            }

            _anchorMs = nowMs;
            if (!_jumped)
            {
                _jumped = true;
                IceLogging.Warning($"Player appears stuck, attempting to jump（{StuckMs / 1000} 秒內移動不到 {StuckDistance} 米）");
                ActionManager.Instance()->UseAction(ActionType.GeneralAction, 2);
            }
            else
            {
                _jumped = false;
                _budget.TryUse(nowMs);
                IceLogging.Warning($"Player still stuck after jump attempt, stopping navmesh（第 {_budget.Used}/{NavStallBudget.MaxRecomputes} 次，停掉讓 vnavmesh 重算路）");
                P.Navmesh.Stop();
            }
            return true;
        }

        private static bool CheckVnavNoProgress(Vector3 target)
        {
            var noProgressMs = P.Navmesh.OwnNoProgressMs();
            var action = _budget.Evaluate(noProgressMs, NavStallBudget.GroundThresholdMs, Environment.TickCount64);
            if (action == NavStallAction.None)
                return false;

            var cur = Player.Position;
            IceLogging.Info($"vnavmesh 回報往（{target.X:F1}, {target.Y:F1}, {target.Z:F1}）的路已 {noProgressMs / 1000.0:F1} 秒沒有進展（門檻 {NavStallBudget.GroundThresholdMs / 1000} 秒），目前位置（{cur.X:F1}, {cur.Y:F1}, {cur.Z:F1}），距目的地 {Vector3.Distance(cur, target):F1} 米。", StallHandle);
            if (action == NavStallAction.Recompute)
            {
                var r = P.Navmesh.StopOwn();
                IceLogging.Info($"停掉重算第 {_budget.Used}/{NavStallBudget.MaxRecomputes} 次：{r.Why}（{r.Kind}），下一幀重新送路。", StallHandle);
                return true;
            }

            StopIceForStall("ICE 的導航", target, cur);
            ResetInfo();
            return true;
        }

        /// <summary>重算額度用完仍卡住：停下 ICE（只停 ICE 自己的移動），聊天欄提示一次並記一行 Information。</summary>
        internal static void StopIceForStall(string what, Vector3 target, Vector3 cur)
        {
            IceLogging.Info($"{what}往（{target.X:F1}, {target.Y:F1}, {target.Z:F1}）已停掉重算 {NavStallBudget.MaxRecomputes} 次仍卡在（{cur.X:F1}, {cur.Y:F1}, {cur.Z:F1}），停止 ICE。", StallHandle);
            IceLogging.ChatError($"{what}卡在（{cur.X:F0}, {cur.Y:F0}, {cur.Z:F0}）：往（{target.X:F0}, {target.Y:F0}, {target.Z:F0}）的路超過 {NavStallBudget.GroundThresholdMs / 1000} 秒沒有前進，已重新算路 {NavStallBudget.MaxRecomputes} 次仍卡住，已停止 ICE。請把角色移出卡住的位置後再按開始。", "[ICE]");
            SchedulerMain.DisablePlugin(StopReasons.Error);
        }

        public static void ResetInfo()
        {
            _anchorValid = false;
            _jumped = false;
            _gaveUpLogged = false;
            _budget.Reset();
        }
    }
}
