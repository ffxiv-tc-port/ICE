using System.Collections.Generic;
using ECommons.GameHelpers;
using ICE.Utilities.Cosmic_Helper;
using ICE.Utilities.MechaOps;
using static ICE.Utilities.Cosmic_Helper.HubShortcutRules;

namespace ICE.Scheduler.Tasks
{
    /// <summary>
    /// 換任務時，預測先用宇宙返回回基地比直飛快，就先回基地再飛（設定 <c>C.TravelViaHubWhenFaster</c>，預設關）。
    /// 契約：設定關時 <see cref="Hold"/>／<see cref="NoteArrived"/> 第一行就返回，不讀不寫任何狀態。
    /// 每個任務只判一次（以任務 ID 鎖住）；回基地失敗或逾時改直飛並在聊天欄提示一次。
    /// 全部只在框架執行緒呼叫；不保存原生指標，只存座標與時間。
    /// </summary>
    internal static class Task_HubShortcut
    {
        private const string Tag = "[換任務先回基地]";

        // 呼叫端每幀都會進來；隔這麼久沒進來＝那個導航步驟已經結束或被清掉，同一個任務 ID 要重新判斷。
        private const long StaleGapMs = 5_000;

        // 單趟超過這個秒數多半是卡住或中途停過，不當速度樣本。
        private const double MaxTripSec = 300;

        // 落地後等傳送轉場結束（Player.IsBusy 含 BetweenAreas）再開始導航，最多等這麼久。
        private const long SettleMaxMs = 10_000;

        private static readonly Queue<float> speedSamples = new();
        private static readonly DutyReturnCaster caster = new();

        private static uint decidedMission;
        private static long lastHoldAt;
        private static bool returning;
        private static bool settling;
        private static long settleStartedAt;

        private static uint tripMission;
        private static string tripRoute = "";
        private static bool tripSampled;
        private static float tripPredictedSec;
        private static long tripDecidedAt;
        private static long legStartedAt;
        private static Vector3 legStart;
        private static double hubLegSec;

        /// <summary>ICE 每次開始時呼叫；速度樣本保留（同一個 session 內的移動速度不會因重新開始而改變）。</summary>
        internal static void Reset()
        {
            decidedMission = 0;
            returning = false;
            settling = false;
            tripMission = 0;
        }

        /// <returns>true＝這一幀由回基地流程接手，呼叫端回 false 等下一幀（回到據點後下一幀會依新位置重選目的地）；false＝照原本流程導航。</returns>
        internal static bool Hold(uint missionId, Vector3 destination)
        {
            if (!C.TravelViaHubWhenFaster)
                return false;

            var now = Environment.TickCount64;
            var fresh = decidedMission != missionId || now - lastHoldAt > StaleGapMs;
            lastHoldAt = now;
            if (fresh)
                Decide(missionId, destination, now);

            if (settling)
            {
                if (Player.IsBusy && now - settleStartedAt < SettleMaxMs)
                    return true;
                settling = false;
                hubLegSec = (now - tripDecidedAt) / 1000.0;
                StartLeg("回基地", now);
                return false;
            }

            if (!returning)
                return false;

            switch (caster.Step(out var reason))
            {
                case DutyReturnCaster.Outcome.Arrived:
                    returning = false;
                    settling = true;
                    settleStartedAt = now;
                    IceLogging.Info($"任務 {missionId}：已回到基地（{caster.ElapsedSec:F1} 秒，施放 {caster.Casts} 次），等轉場結束後從基地出發。", Tag);
                    return true;
                case DutyReturnCaster.Outcome.GaveUp:
                    returning = false;
                    hubLegSec = caster.ElapsedSec;
                    IceLogging.Info($"任務 {missionId}：回基地放棄（{hubLegSec:F1} 秒，施放 {caster.Casts} 次）：{reason}。改為直飛。", Tag);
                    IceLogging.ChatInfo($"換任務先回基地：宇宙返回沒有成功（{reason}），任務 {missionId} 改為直接飛過去。", "[ICE]");
                    StartLeg("直飛（回基地失敗退回）", now);
                    return true;
                default:
                    return true;
            }
        }

        /// <summary>導航步驟判定「已抵達任務地點」時呼叫：寫一行抵達紀錄並更新速度樣本。</summary>
        internal static void NoteArrived(uint missionId)
        {
            if (!C.TravelViaHubWhenFaster)
                return;
            if (tripMission != missionId || returning || settling)
                return;
            tripMission = 0;
            decidedMission = 0;

            var now = Environment.TickCount64;
            var totalSec = (now - tripDecidedAt) / 1000.0;
            var legSec = (now - legStartedAt) / 1000.0;
            var legDist = Vector3.Distance(legStart, Player.Position);
            var speed = 0f;
            var sampled = tripSampled && legSec <= MaxTripSec && TryMakeSample(legDist, (float)legSec, out speed);
            if (sampled)
                PushSample(speedSamples, speed);

            var split = tripRoute == "直飛" ? "" : $"，其中回基地 {hubLegSec:F1} 秒、之後飛行 {legSec:F1} 秒";
            IceLogging.Info($"任務 {missionId} 抵達（{tripRoute}）：從決定起 {totalSec:F1} 秒{split}；預測 {tripPredictedSec:F1} 秒；" +
                            $"最後一段直線 {legDist:F0} 米，{(sampled ? "記為速度樣本" : "不記速度樣本")}（目前 {CurrentSpeed(speedSamples):F1} m/s，樣本 {speedSamples.Count}）。", Tag);
        }

        private static void Decide(uint missionId, Vector3 destination, long now)
        {
            decidedMission = missionId;
            returning = false;
            settling = false;

            var hubKnown = Task_Repair.TryGetHubCenter(out var center);
            var notInMecha = MechaOpsMonitor.GetParticipation(out _) == MechaParticipation.NotParticipating;
            var headingToBase = SchedulerMain.State == IceState.HubReturn
                                || Task_HubActivities.CriticalMissionId != 0 || Task_HubActivities.RepairNpc
                                || Task_HubActivities.RelicTurnin || Task_HubActivities.CosmoBuy || Task_HubActivities.CanGamba
                                || Task_HubActivities.VoucherExchange;
            var d = HubShortcutRules.Decide(new Inputs(
                Player.Position, destination,
                hubKnown, center, LandingPoint(center), Task_Repair.HubRadius,
                notInMecha, headingToBase, Player.Mounted, Player.IsMoving || P.Navmesh.IsRunning(),
                CurrentSpeed(speedSamples)));

            var viaHub = d.Route == Route.ViaHub;
            var why = d.Skip != Skip.None ? SkipText(d.Skip) : viaHub ? "回基地比較快" : "直飛預測沒超過回基地的 1.2 倍";
            var hubPart = hubKnown ? $"基地→目的地 {d.HubDistance:F0} 米，回基地預測 {d.ViaHubSec:F1} 秒" : "回基地無法估計";
            IceLogging.Info($"任務 {missionId}：{(viaHub ? "先回基地" : "直飛")}（{why}）。直飛 {d.DirectDistance:F0} 米，預測 {d.DirectSec:F1} 秒；" +
                            $"{hubPart}；速度 {d.Speed:F1} m/s（樣本 {speedSamples.Count}）。", Tag);

            tripMission = missionId;
            tripDecidedAt = now;
            tripPredictedSec = viaHub ? d.ViaHubSec : d.DirectSec;
            hubLegSec = 0;
            // 已在騎乘或移動中的那一趟少了上坐騎與起步，拿來估速度會偏快。
            tripSampled = d.Skip is Skip.None or Skip.InHub;
            if (viaHub)
            {
                returning = true;
                caster.Start();
            }
            else
            {
                StartLeg("直飛", now);
            }
        }

        private static void StartLeg(string route, long now)
        {
            tripRoute = route;
            legStartedAt = now;
            legStart = Player.Position;
        }

        /// <summary>實測的宇宙返回落點；不認得的區域用據點中心。</summary>
        private static Vector3 LandingPoint(Vector3 hubCenter) => Player.Territory switch
        {
            CosmicZones.SinusArdorum => new Vector3(-7.9f, 1.25f, -0.2f),
            CosmicZones.Phaenna => new Vector3(323.5f, 52.7f, -403.0f),
            _ => hubCenter,
        };

        private static string SkipText(Skip skip) => skip switch
        {
            Skip.UnknownZone => "這一區沒有登記據點座標",
            Skip.Mecha => "機甲事件中或判斷不出來",
            Skip.HeadingToBase => "這一輪本來就要回基地",
            Skip.Mounted => "已在騎乘中",
            Skip.Moving => "已在移動中",
            Skip.InHub => "已在據點範圍內",
            _ => skip.ToString(),
        };
    }
}
