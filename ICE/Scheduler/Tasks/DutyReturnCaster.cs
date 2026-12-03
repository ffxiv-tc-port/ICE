using ECommons.GameHelpers;
using FFXIVClientStructs.FFXIV.Client.Game;
using ICE.Utilities.MechaOps;

namespace ICE.Scheduler.Tasks
{
    /// <summary>
    /// 用「任務指令1」（宇宙探索區的宇宙返回）回到據點範圍，有時間上限。
    /// 緊急任務後回基地與換任務先回基地共用這一份施放迴圈。
    /// 契約：只在框架執行緒呼叫；每次 <see cref="Step"/> 都重查遊戲狀態，不跨幀保存任何原生指標。
    /// </summary>
    internal sealed class DutyReturnCaster
    {
        internal enum Outcome { Pending, Arrived, GaveUp }

        /// <summary>任務指令1：在宇宙探索區是「宇宙返回」（傳送到中控水晶）。</summary>
        private const uint DutyActionSlot1 = 26;

        // 交件事件收尾、讀條 3 秒、冷卻 5 秒都算進去，最多約可施放三次。
        internal const long GiveUpMs = 30_000;

        // 兩次施放的最短間隔：讀條＋傳送轉場還沒結束前不重送。
        private const long CastGapMs = 8_000;

        private long startedAt;
        private long lastCastAt;

        internal int Casts { get; private set; }
        internal string LastWait { get; private set; } = "";
        internal double ElapsedSec => (Environment.TickCount64 - startedAt) / 1000.0;

        internal void Start()
        {
            startedAt = Environment.TickCount64;
            lastCastAt = 0;
            Casts = 0;
            LastWait = "";
        }

        /// <param name="giveUpReason">只在回傳 <see cref="Outcome.GaveUp"/> 時有內容。</param>
        internal unsafe Outcome Step(out string giveUpReason)
        {
            giveUpReason = "";
            var now = Environment.TickCount64;

            if (!Task_Repair.TryGetHubCenter(out var center))
            {
                giveUpReason = $"目前區域 {Player.Territory} 沒有登記據點座標（可能已經不在宇宙探索區）";
                return Outcome.GaveUp;
            }

            if (Player.DistanceTo(new Vector2(center.X, center.Z)) < Task_Repair.HubRadius)
                return Outcome.Arrived;

            if (now - startedAt > GiveUpMs)
            {
                giveUpReason = Casts == 0 ? $"一直沒有機會施放：{LastWait}" : $"施放後仍未回到據點範圍；最後狀態：{LastWait}";
                return Outcome.GaveUp;
            }

            // 機甲行動零自動化：判斷不出是否在事件中也當成在事件中。
            if (MechaOpsMonitor.GetParticipation(out var mechaReason) != MechaParticipation.NotParticipating)
            {
                LastWait = $"機甲事件（{mechaReason}）";
                return Outcome.Pending;
            }

            if (Player.IsBusy)
            {
                LastWait = "角色忙碌中（讀條、移動、動畫、事件或戰鬥）";
                return Outcome.Pending;
            }

            var am = ActionManager.Instance();
            if (am == null)
            {
                LastWait = "讀不到技能管理器";
                return Outcome.Pending;
            }

            var status = am->GetActionStatus(ActionType.GeneralAction, DutyActionSlot1);
            if (status != 0)
            {
                LastWait = $"任務指令1 不可用（狀態碼 {status}，騎乘中 {Player.Mounted}）";
                return Outcome.Pending;
            }

            if (lastCastAt != 0 && now - lastCastAt < CastGapMs)
                return Outcome.Pending;

            lastCastAt = now;
            Casts++;
            LastWait = am->UseAction(ActionType.GeneralAction, DutyActionSlot1) ? "已施放，等待傳送" : "施放被遊戲拒絕";
            return Outcome.Pending;
        }
    }
}
