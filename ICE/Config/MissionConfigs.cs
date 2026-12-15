using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using YamlDotNet.Serialization;

namespace ICE.Config
{
    public class MissionConfigs : IYamlConfig
    {
        // 新檔從 9 起算，不是最新的 12：載入時 ConfigMigrator 會照跑 9→12 的步驟
        // （補採集增益、任務 1000 改用內建預設、11→12 只推版號）。改成 12＝新使用者少跑這幾步。
        public int ConfigVersion { get; set; } = 9;

        #region Safety Settings
        public bool StopOnAbort { get; set; } = true;
        public bool RejectUnknownYesno { get; set; } = true;
        public bool DelayGrabMission { get; set; } = true;
        public int DelayIncrease { get; set; } = 500;
        public bool DelayCraft { get; set; } = true;
        public int DelayCraftIncrease { get; set; } = 2500;

        /// <summary>
        /// <see cref="DelayCraft"/> 開著時，同一任務實例第二次起的製作指令改等 <see cref="CraftMidMissionDelayMs"/>。
        /// 短等待之後出現失敗訊號就本場退回 <see cref="DelayCraftIncrease"/>（見 CraftSendPacing）。
        /// </summary>
        public bool CraftShortDelayMidMission { get; set; } = true;
        public int CraftMidMissionDelayMs { get; set; } = 25;
        public bool AnimationLockAbandon { get; set; } = true;
        public bool JumpIfStuck { get; set; } = false;

        /// <summary>
        /// 遇到「文字對不上預期」的確認框時要怎麼處理。預設 <c>Decline</c>＝比對文字、認不出來就按取消。
        /// </summary>
        /// <remarks>
        /// 🔴 這是<b>另一個</b>旗標，不是把新地方掛到 <see cref="RejectUnknownYesno"/> 上：
        /// 那個旗標預設就是 <c>true</c>（既有使用者都開著），把新的檢查掛上去等於未經同意
        /// 改了所有人的行為。<br/>
        /// 預設只對新安裝（或設定檔沒有這個鍵）生效；存過 <c>AlwaysConfirm</c> 的人刻意不遷移，要自己切。
        /// </remarks>
        public UnexpectedYesnoAction UnexpectedYesno { get; set; } = UnexpectedYesnoAction.Decline;

        // 任務優先度：同一階級之內優先挑「還沒拿到金星」的任務（補完成度用）。
        // 判定來源是 WKSManager.IsMissionGolded；全部拿完之後這個選項自然失去作用，
        // 排序會回到原本的順序。
        public bool PrioritizeUngoldedMissions { get; set; } = false;

        // 任務板上現在可接的候選裡，法恩娜探索計畫票據多的先挑；同數量照其他規則。使用者要求預設開。
        // 不跨分頁（緊急分頁、一般分頁的階級順序照舊），也不把降級的（多次沒金星、金星率不足）拉回前面。
        public bool PrioritizeVoucherMissions { get; set; } = true;

        // 限定任務模式：勾選、沒金星的都沒得做時（含勾選的全金星），改接任務板上已開放的票據任務（不限勾選與金星）。
        // 使用者裁「金星優先、票據補位」並要求預設開；只在 PrioritizeVoucherMissions 開著時生效。
        public bool ProvisionalVoucherFill { get; set; } = true;

        // 同一階級之內改用「表格設定 → 排序方式」的順序來挑任務（預設關閉＝維持遊戲清單順序）。
        // 與 PrioritizeUngoldedMissions 可以並用：先套表格排序，再把未金星的穩定排到前面。
        public bool UseTableSortForMissionOrder { get; set; } = false;

        // 挑任務時要求的最低金星率（百分比；0 = 關閉）。金星率＝MissionGrading.GoldRatePercent（不分級的緊急任務交件即算金星）。
        // ⚠️ 只在 UseTableSortForMissionOrder 開啟的挑任務路徑上生效，而且只是把不達標的任務排到同階級隊尾，
        //    不是把它從候選池移除（移除會把候選池掏空，觸發 CheckReroll 連續重骰）。
        // ⚠️ 嘗試次數 < MinGoldRateSampleSize 的任務一律視為達標；表格顯示不受這個門檻影響。
        public int MinGoldRatePercentForPicking { get; set; } = 0;

        // 上面那個門檻開始生效所需的最少嘗試次數。刻意不做成 UI 選項（避免再多一顆旋鈕），
        // 但留成具名常數而不是散在程式碼裡的魔術數字。
        public const int MinGoldRateSampleSize = 3;

        // 連續重骰幾次都找不到可接任務就停下來（0 = 不限制，維持舊行為）。
        // 沒有這個上限時，只要候選池空了（例如開了「取得金星後自動停用」而目前
        // 可接的全都拿過金星），CheckReroll 就會無限重骰、卡在原地不會有任何提示。
        public int MaxConsecutiveRerolls { get; set; } = 10;

        // 重骰達到上限（＝目前職業的候選池空了）時，先照「職業優先度」JobPrio 找下一個
        // 還有未金星任務的職業換過去再試，全部都試過才停止。預設關閉＝維持現行行為（直接停止）。
        // ⚠️ 自動換職業會真的動到裝備（EquipGearset），是明顯的行為改變，所以不預設開啟。
        // ⚠️ 只在標準任務流程生效：宇宙工具經驗模式與臨時任務連刷各自有獨立的候選池，
        //    根本走不到重骰上限這個判斷點（臨時任務連刷本來就自己會照 JobPrio 換職業）。
        public bool AutoSwitchJobWhenPoolEmpty { get; set; } = false;

        /// <summary>
        /// 距離優先：既有規則認定差不多的候選裡，改接離目前位置近的（標準模式與宇宙工具經驗模式；限定任務模式不套用）。
        /// 預設關＝維持現行挑法。只是同級裡的次序：不越過階級、沒金星優先、金星率門檻、拿不到金星的冷卻排序。
        /// </summary>
        public bool PickNearbyMission { get; set; } = false;

        /// <summary>宇宙工具經驗模式：分數不低於最高分的 (100 − 這個值)% 就算差不多；0＝只認同分。</summary>
        public int PickNearbyMissionScoreTolerancePercent { get; set; } = 10;

        #endregion

        #region Main Window

        public bool ShowInfoButton { get; set; } = true;
        public float MiddleColumnWidth { get; set; } = 1000f;
        public uint SelectedJob { get; set; } = 8;
        public bool XPRelicGrind { get; set; } = false;
        public bool XPRelicIgnoreManual { get; set; } = false;
        public bool XPRelicOnlyEnabled { get; set; } = false;

        /// <summary>
        /// 宇宙工具經驗模式是否也把「臨時任務」分頁（連續／時間限定／天氣限定）納入挑選。
        /// 預設關閉＝維持上游行為。資料面沒有障礙，限制純粹是
        /// 上游的挑選流程只開一般任務分頁。
        /// </summary>
        public bool XPRelicIncludeProvisional { get; set; } = false;

        /// <summary>宇宙工具經驗模式是否也把「緊急任務」分頁納入挑選。預設關閉＝維持上游行為。</summary>
        public bool XPRelicIncludeCritical { get; set; } = false;

        /// <summary>
        /// 宇宙工具經驗模式：本職業工具這一階滿了（原本以 tool_xp_full 停下的那一刻），照 <see cref="JobPrio"/> 換到下一個
        /// 這一階還沒滿、有可接任務的職業繼續。預設關＝維持「滿了就停」；找不到任務（no_mission）不觸發。
        /// </summary>
        public bool XPRelicAutoSwitchJob { get; set; } = false;

        /// <summary>
        /// 宇宙工具經驗模式：最近記過「已經不可能拿到金星」的製作任務，在
        /// <see cref="XPRelicAvoidGoldUnreachableMinutes"/> 分鐘內排到候選最後（不移除）。
        /// 記錄只在記憶體（GoldUnreachableCooldown），插件重載就清空。
        /// </summary>
        public bool XPRelicAvoidGoldUnreachable { get; set; } = true;

        /// <summary>上面那個「排到最後」維持幾分鐘。0 ＝ 等同關閉。</summary>
        public int XPRelicAvoidGoldUnreachableMinutes { get; set; } = 30;

        /// <summary>
        /// 宇宙工具經驗模式：候選改依「經驗分數 ÷ 每次成功交件的期望分鐘」挑（<see cref="ICE.Utilities.Cosmic_Helper.RelicXpRate"/>）。
        /// 預設關＝只看經驗分數（上游行為）。只換挑選用的分數，冷卻排後與距離優先照常套在這個分數上。
        /// </summary>
        public bool XPRelicRankByXpPerMinute { get; set; } = false;

        public bool ShowCritical { get; set; } = true;
        public bool ShowSequential { get; set; } = true;
        public bool ShowWeather { get; set; } = true;
        public bool ShowTimeRestricted { get; set; } = true;
        public bool ShowClassA { get; set; } = true;
        public bool ShowClassB { get; set; } = true;
        public bool ShowClassC { get; set; } = true;
        public bool ShowClassD { get; set; } = true;

        #endregion

        #region Overlay Settings

        public bool ShowOverlay { get; set; } = false;
        public bool ShowSeconds { get; set; } = false;
        public bool ShowTotalScore { get; set; } = true;
        public bool ShowExpBars { get; set; } = true;

        // 🔑 三個**全部預設開**＝現行版面零改變。這一組要解決的是「我不想看這一塊」，
        //    不是要改預設長相；預設值一改就變成「未經同意動了所有人的畫面」。
        // ⚠️ 關掉的是**畫**，不是算：資料本來就是每幀現查的，不存在「關掉省了什麼」的副作用；
        //    反過來說也不會因為關掉而讓別的功能少拿到東西。

        /// <summary>疊加層的「天氣預報」那一列（目前天氣 → 下一個天氣 → 還有多久）。</summary>
        public bool ShowOverlayWeather { get; set; } = true;

        /// <summary>疊加層的「時間限定任務」那一列（這個小時／下個小時的職業圖示）。</summary>
        public bool ShowOverlayTimedMissions { get; set; } = true;

        /// <summary>
        /// 疊加層的職業成果進度條（目前任務對應職業的宇宙工具經驗條）。
        /// ⚠️ 跟 <see cref="ShowTotalScore"/>（總成果那一條）是兩件事，各自有開關。
        /// </summary>
        public bool ShowOverlayJobScore { get; set; } = true;

        // 機甲行動技能範圍標示（Utilities/MechaOps）。預設關閉。
        public bool ShowMechaAoeOverlay { get; set; } = false;

        // 🔑 關掉就回到舊的獨立視窗。兩者不會同時出現：獨立視窗的顯示條件會問
        //    「主視窗是不是真的會畫到它」（見 MechaOpsWindow.MergedIntoOverlay）。
        // ⚠️ 主視窗自己的開關 ShowOverlay 預設是**關**的——所以沒開主視窗的人
        //    仍然會拿到獨立視窗，這個合併不會讓任何人的功能憑空消失。
        public bool ShowMechaInOverlay { get; set; } = true;

        // ---- per-skill 形狀覆蓋（Utilities/MechaOps/MechaActionShapes.cs）----
        // 技能 id → 各維度的覆蓋值。**預設空字典＝完全沿用現行有效值**
        // （內建校準值或 Lumina 原值），所以升級不會改變任何行為。
        // 🔑 讀取優先序：per-skill 覆蓋 > 內建校準值（MechaActionShapes 的常數）> Lumina 原值。
        // ⚠️ null ＝「這個維度不覆蓋」，不是 0（理由見 MechaShapeOverride）。
        public Dictionary<uint, MechaShapeOverride> MechaShapeOverrides { get; set; } = new();

        // 個別技能顯示開關；沒有紀錄的 ActionId ＝ 開。
        public Dictionary<uint, bool> MechaAoeSkillToggles { get; set; } = new();

        // ---- 目標點位標示（Utilities/MechaOps/MechaTargets.cs）----
        // 形狀畫對了、卻看不到目標在哪，還是會對不準；這一組就是補這個缺口。
        // 預設開：這個功能的失敗形式是「該顯示的沒顯示」，比「多顯示」糟得多。
        public bool ShowMechaTargets { get; set; } = true;

        // 是否把每個目標的 hitbox 圈畫出來（命中判定用的是 hitbox，不是中心點）。
        public bool ShowMechaTargetHitbox { get; set; } = true;

        // 是否在目標旁邊標名字。目標一多會很吵，所以獨立開關，預設關。
        public bool ShowMechaTargetNames { get; set; } = false;

        // 涵蓋判定要不要把目標的 hitbox 半徑算進去。
        // 預設開（比照 BossmodReborn 的做法，理由寫在 MechaCoverage 的註解裡）；
        // 關掉＝退回中心點判定，也就是比較嚴格的那一邊。
        public bool MechaCoverageUseHitbox { get; set; } = true;

        // 列舉半徑（公尺）。60 是目前最長的機甲技能射程（42037 強力胡蘿蔔加農砲），
        // 所以預設值一定涵蓋得到任何打得到的東西。
        public float MechaTargetRadius { get; set; } = 60f;

        // 只列可選取（IsTargetable）的物件。關掉會連不可選取的一起畫出來——
        // 實機發現「該畫的沒畫」時的第一個排查開關。
        // ⚠️ 有的目標（例：有害菌床）既沒有名字也不可選取，會被這個旗標整批擋掉；關掉之後的雜訊由下一項過濾。
        public bool MechaTargetsTargetableOnly { get; set; } = true;

        // 上面那項關掉之後，是否仍然排除**已知的**雜訊（NPC、以太之光、採集點、房屋、
        // 區域、過場、卡牌台，以及不可選取又沒有名字的場景裝飾）。
        // 🔑 判準是「已知是雜訊」而不是「不像目標」——漏掉的照樣顯示，失敗方向是安全的。
        // ⚠️ 預設 true：這一項是為了修「關掉可選取過濾就整片灌進來」而加的，
        //    預設不生效等於沒修。要看到**全部**物件（舊行為）把它關掉即可。
        public bool MechaTargetsHideSceneryAndNpcs { get; set; } = true;

        // 把其他玩家也畫出來。預設關（隊友不是攻擊目標，只會擋住畫面）。
        public bool MechaTargetsIncludePlayers { get; set; } = false;

        // ---- 身份分流（Utilities/MechaOps/MechaObjectives.cs 的 HiddenByRoleGate）----
        // 顯示「另一個身份」的目標。**預設 false ＝分流生效**（協助員不會看到駕駛員的巨型目標、反之亦然）。
        // 🔑 分流**只影響畫不畫**：分級、標記學習、錄製器全部照舊看得到全家族。
        // ⚠️ 判不出身份或判不出歸屬時一律不分流（全部顯示）——失敗方向必須是「多顯示」。
        public bool MechaShowOtherRoleTargets { get; set; } = false;

        // 機甲行動狀態視窗（Ui/MechaOpsWindow）的三個子區塊。
        // 全部掛在 ShowMechaAoeOverlay 底下，總開關關著時整個視窗都不出現；
        // 子開關預設開啟，比照 MechaAoeSkillToggles「沒紀錄＝開」的風格。
        public bool ShowMechaCooldowns { get; set; } = true;
        public bool ShowMechaProcAlert { get; set; } = true;
        public bool ShowMechaEventStatus { get; set; } = true;

        // 事件進度（進度條／個人進度／貢獻／時間）。資料來自 WKSMechaEvent 的純量欄位，
        // 取樣端會先做指標範圍驗證，驗證不過就什麼都不顯示。
        public bool ShowMechaEventProgress { get; set; } = true;

        // 🔑 全部預設開＝現行版面零改變。ShowMechaEventProgress 是整組的總開關，關著時這幾個細項一律不生效。
        // ⚠️ 「目的指示那一列」（ShowMechaRowObjectives）與世界疊加層上的目的指示圈（ShowMechaObjectives）是**兩件事**，
        //    刻意不綁在一起：想關掉視窗那一行的人不該連地上的圈一起弄不見。
        public bool ShowMechaRowEventProgress { get; set; } = true;
        public bool ShowMechaRowPersonalProgress { get; set; } = true;
        public bool ShowMechaRowContribution { get; set; } = true;
        public bool ShowMechaRowEventEnd { get; set; } = true;
        public bool ShowMechaRowSignupEnd { get; set; } = true;
        public bool ShowMechaRowTeleportEnd { get; set; } = true;
        public bool ShowMechaRowObjectives { get; set; } = true;

        // ---- 事件排程（Utilities/MechaOps/MechaSchedule.cs）----
        // 「下次機甲事件：<名稱> HH:mm（N 分後）」。
        // 資料來自 WKSMechaEventModule._events 這個**內嵌**陣列的純量欄位，
        // 一個指標都不用解（比既有的 CurrentEvent 路徑更安全），所以比照其他子開關預設開。
        public bool ShowMechaSchedule { get; set; } = true;

        // ---- 駕駛申請書持有狀態 ----
        // 「駕駛申請書：持有／無／?」一列。
        // ⚠️ 這一列會讓機甲區塊在「現在沒有任何事件」時也有東西可畫，因此在宇宙區域裡
        //    區塊幾乎總是看得見。那是刻意的：這一列的價值就在事件開始之前。
        //    整組仍然掛在 ShowMechaAoeOverlay 底下（該項預設關），沒開機甲功能的人不受影響。
        public bool ShowMechaPilotTicket { get; set; } = true;

        // ---- 報名視窗開啟通知（Utilities/MechaOps/MechaSignupNotifier.cs）----
        // 報名視窗一開就在聊天視窗講一次「報名已開放：<事件名> — 報名截止 HH:mm」。
        // 🔴🔴 純通知：不按任何視窗、不送任何指令，也刻意沒有「一鍵報名」的入口——機甲行動零自動化是紅線。
        // ⚠️ 預設 false：這是會主動在聊天視窗發言的功能，沒開口要的人不該被它打擾。
        //    設定是 YamlDotNet（缺鍵就吃這裡的初始值），所以既有使用者升級之後這一項同樣是關著的。
        public bool NotifyMechaSignupOpen { get; set; } = false;

        // 🔴🔴 部署閘門：預設 false。開啟＝顯示緊急事件（紅色警報：磁暴／流星雨／孢子霧）的類型與剩餘時間。
        // 資料源 AgentWKSAnnounce.Data 是一塊**我們沒有辦法驗證大小**的堆積配置（CS 宣告 Size = 0xA8 是照國際服的佈局）；
        // 台服的配置若比較小，讀 +0xA0 的 State 就是越界，而 AccessViolationException 攔不到。
        // ⚠️ 要改成預設開，必須先有實機證據（開著跑過一輪磁暴而沒有崩潰）。處置與 MechaObjectiveUseMarkerVector 相同。
        public bool ShowMechaEmergency { get; set; } = false;

        // ---- 目的指示標示（Utilities/MechaOps/MechaObjectives.cs）----
        // 把機甲事件自己的 map marker 畫成世界疊加層（有方向、有外框、不疊顏色）。
        // 比照其他子開關預設開，但整組仍然掛在 ShowMechaAoeOverlay 底下（該項預設關）。
        public bool ShowMechaObjectives { get; set; } = true;

        // 🔴 使用者裁決的前置：「先確認目標在不在 ObjectTable」。
        // 開著（預設）＝只畫在 ObjectTable 裡真的對上實體物件的標記，位置也跟著物件走。
        // 關掉＝連對不上的標記也畫在它自己的座標上（會用灰色「未確認」樣式）。
        // ⚠️ 預設不要改成 false：這個閘門同時也是「欄位偏移萬一失準」時的自動停用機制。
        public bool MechaObjectiveRequireObjectTable { get; set; } = true;

        // 標記座標要多近才算對上同一個東西（公尺，XZ 平面）。
        // 沒有官方資料，5 是猜的合理預設；做成滑桿讓實機自己調。
        public float MechaObjectiveMatchRadius { get; set; } = 5f;

        // 從玩家往目的指示畫一條方向線（NecroLens 風格：有方向、有外框、不疊顏色）。
        public bool ShowMechaObjectiveDirection { get; set; } = true;

        // 在目的指示旁邊標名稱與距離。
        public bool ShowMechaObjectiveNames { get; set; } = true;

        // 🔴🔴 部署閘門：預設 false。開啟＝改用 WKSMechaEvent.MapMarkerPtrs（一個 std::vector）來決定「哪些標記
        // 現在真的有效」，不會畫到上一階段留下的舊標記。
        // 形狀檢查（null 對稱／差值是 8 的倍數／筆數 ≤ 30／對齊）是啟發式，不是範圍驗證；
        // 假設不成立的失敗形式是 AccessViolationException（攔不到，會直接把遊戲帶走）。
        // 關著時走「掃 30 格純量」的路徑：一個指標都不解，最壞只是多畫到過期的標記（畫面上會標示）。
        public bool MechaObjectiveUseMarkerVector { get; set; } = false;

        // ---- 右鍵選單（Utilities/MechaOps/MechaContextMenu.cs）----
        // 只在宇宙區域出現，且全部是純顯示項目（釘選標示／複製診斷）。
        public bool ShowMechaContextMenu { get; set; } = true;

        // ---- 隱私（Utilities/MechaOps/MechaPrivacy.cs）----
        // 其他玩家的角色名預設縮寫成「F. L.」，避免疊加層截圖與「複製記錄到剪貼簿」
        // 把別人的角色名帶出去。開啟＝顯示完整名稱。
        // ⚠️ 預設保守的那一邊是刻意的，改預設要由使用者裁決。
        public bool MechaShowFullPlayerNames { get; set; } = false;

        // ---- 協助員自動施放（Utilities/MechaOps/MechaAutoCast.cs）----
        // 🔴 紅線例外的總開關，預設關。開著也只是讓「開始」鈕出現：每場仍要手動按開始。
        public bool MechaHelperAutoCast { get; set; } = false;
        // 移動中窄形狀內至少幾個目標才放（1～3；1＝移動中也 1 個就放）。
        public int MechaHelperMovingMinTargets { get; set; } = 2;
        // 自動移動（巡區域、湊到門檻才放、自動繳交；Utilities/MechaOps/MechaMoveController.cs）。預設關；
        // 只在自動施放按開始那一刻開著時才接手移動，每場仍要手動按開始。
        public bool MechaHelperAutoMove { get; set; } = false;
        // 自動移動的轉向用遊戲的自動面向：只在使用者遊戲設定「發動技能時轉身面向目標」本來就開著時，不改遊戲設定。關＝只走路帶出。
        public bool MechaHelperGameFace { get; set; } = true;
        // 自動移動只在開始時離自己最近的幾個區域巡邏（2～3）。
        public int MechaHelperPatrolZones { get; set; } = global::ICE.Utilities.MechaOps.MechaMovePlanner.DefaultPatrolZones;
        // 換區門檻：目的地區域看得到至少幾個目標才去（0＝跟「移動中至少幾個目標」相同）。
        public int MechaHelperZoneMinTargets { get; set; } = global::ICE.Utilities.MechaOps.MechaMovePlanner.DefaultZoneTargets;
        // 換區差距：別區看得到的目標比目前區多這麼多個以上也換（與換區門檻任一成立；0＝關）。
        public int MechaHelperZoneLead { get; set; } = global::ICE.Utilities.MechaOps.MechaMovePlanner.DefaultZoneLead;
        // 換區途中順路繳交：往別的巡邏區的路上，經過野外探測器只多走這麼多公尺以內就順便交（0＝關；預設開，使用者要求）。
        public int MechaHelperDetourHandIn { get; set; } = global::ICE.Utilities.MechaOps.MechaMovePlanner.DefaultDetourMeters;
        // 協助員自動參加（整串：回據點→找 NPC 傳送→等開始→加入→開自動施放；Utilities/MechaOps/MechaJoinChain.cs）。
        // 🔴 紅線例外的總開關，預設關；開著也只是讓「開始」鈕出現，載入／進區／登入都不會自己開始。
        public bool MechaHelperAutoJoin { get; set; } = false;
        // 開始後最晚幾秒還去（0～300；事件結束前 NPC 都能傳送）。
        public int MechaJoinLateLimitSec { get; set; } = 60;
        // ICE 在跑時：true＝做完目前任務就暫停去參加；false＝只在 ICE 閒置時參加。
        public bool MechaJoinPauseIce { get; set; } = true;
        // 暫停前的等待期多解一個任務：預估來得及（落地不晚於開始＋容許晚到）就讓 ICE 再解一個。預設開（使用者要求）；關＝照舊做完目前任務就停。
        public bool MechaJoinExtraMission { get; set; } = true;
        // 多解任務的容許晚到（秒，0～300，實際不超過遲到上限）。
        public int MechaJoinExtraLateSec { get; set; } = global::ICE.Utilities.MechaOps.MechaJoinDecision.DefaultExtraLateSec;
        // 打完自動接回 ICE（只在暫停是整串造成時）。
        public bool MechaJoinResumeIce { get; set; } = true;
        // 打完先用宇宙返回回基地，回到（或放棄）才接回 ICE；只對整串傳送過去的那幾場。預設開（使用者要求）。
        public bool MechaJoinReturnToBase { get; set; } = true;
        // 到場後自動按任務情報的「加入行動」（呼叫按鈕最後走到的遊戲加入函式，Utilities/MechaOps/MechaJoinPress.cs）。
        // 整串本身預設關，這個子開關預設開（使用者明說要自動加入）；關＝照舊提示你自己按。
        public bool MechaJoinAutoPress { get; set; } = true;

        #endregion

        #region MissionSettings

        public bool OnlyGrabMission { get; set; } = false;
        public int TargetLevel { get; set; } = 10;
        public bool StopWhenLevel { get; set; } = false;
        public bool StopOnceHitCosmoCredits { get; set; } = false;
        public int CosmoCreditsCap { get; set; } = 30000;
        public bool StopOnceHitLunarCredits { get; set; } = false;
        public int LunarCreditsCap { get; set; } = 10000;
        public bool StopOnceHitCosmicScore { get; set; } = false;
        public int CosmicScoreCap { get; set; } = 500000;
        public bool StopOnceRelicFinished { get; set; } = false;

        // 「本區、目前所選職業的普通任務全部拿到金評就停」。判別「普通任務」＝排除 Critical
        // 與三種 Provisional（限時／天候／連續）；金評旗標一律走 MissionStatusHelper 原生讀取
        // （CustomCs.cs），不重新引入已移除的 WKSManagerCustom。預設 false＝維持現行行為。
        public bool StopOnceStandardMissionsGolded { get; set; } = false;

        public byte SequenceMissionPriority { get; set; } = 1;
        public byte WeatherMissionPriority { get; set; } = 2;
        public byte TimedMissionPriority { get; set; } = 3;
        // 緊急在最前面＝原本寫死的「緊急最先」；舊設定沒有它，啟動時由 ConfigMigrator.NormalizeMissionPrio 補在最前面。
        public List<ProvisionalTypes> MissionPrio { get; set; } = new()
        {
            ProvisionalTypes.Critical,
            ProvisionalTypes.ProvisionalWeather,
            ProvisionalTypes.ProvisionalSequential,
            ProvisionalTypes.ProvisionalTimed
        };
        public bool GrindProvisionals { get; set; } = false;

        // 限定任務模式只挑勾選中「還沒金星」的任務，勾選的都金星了就停止（刷全任務金星用）。
        // 預設 false＝維持現行行為（勾選的照挑、拿過金星也照挑，沒任務就每 5 秒重找）。
        public bool ProvisionalOnlyUngolded { get; set; } = false;

        /// <summary>
        /// 「只刷未金星」時，同一任務本場連續 <see cref="ProvisionalDemoteAfterMisses"/> 次沒拿到金星就排到候選最後（不移除）。
        /// 計數只在記憶體（ProvisionalMissStreak），插件重載、拿到金星或 Artisan 換版就清零。
        /// </summary>
        public bool ProvisionalDemoteRepeatedMisses { get; set; } = true;

        /// <summary>上面那個「連續幾次」。小於 1 一律當 1。</summary>
        public int ProvisionalDemoteAfterMisses { get; set; } = 2;

        /// <summary>限定任務模式等開放時，先替開放後第一個要接的任務就位：釣魚到釣點、採集到採集點、製作回基地（鍵名沿用舊的只釣魚版，舊設定照讀）。預設開。</summary>
        public bool ProvisionalPrepositionFishing { get; set; } = true;

        /// <summary>限定任務模式等開放的空檔夠長時，先接任務板上其他的限定／緊急任務填空，都不行才接勾選的一般任務（見 ProvisionalGapFillPlan）。預設關。</summary>
        public bool ProvisionalGapFill { get; set; } = false;

        /// <summary>填空任務預估做完後，離開放至少還要留這麼多秒；讀取端夾在 30～600。</summary>
        public int ProvisionalGapFillMarginSeconds { get; set; } = 60;

        /// <summary>空檔填補：等待的候選有天氣限定任務時，用天氣預報的開始時間（扣寬限）當截止；false＝有天氣限定就不填空（原本的守門）。預設開。</summary>
        public bool ProvisionalGapFillUseWeatherForecast { get; set; } = true;

        // 標準任務的階級挑選順序（使用者可以拖曳調整，例如想先刷低階把任務數衝上去）。
        // ⚠️ 讀取端一定要補上這裡缺少的階級，否則舊設定檔或手動編輯少了某一階，
        //    那一階的任務會永遠不被挑到 —— 靜默失效。見 Task_FindMission.RankOrder。
        public List<string> RankPrio { get; set; } = new() { "ExA", "A", "B", "C", "D" };
        public List<uint> JobPrio { get; set; } = new()
        {
            8, 9, 10, 11, 12, 13, 14, 15,  // Crafters: CRP, BSM, ARM, GSM, LTW, WVR, ALC, CUL
            16, 17, 18                     // Gatherers: MIN, BTN, FSH
        };
        public bool AutoSelectMoon { get; set; } = true;
        public bool ShowSinusMissions { get; set; } = true;
        public bool ShowPhaennaMissions { get; set; } = true;
        public bool RemoveAfterGold { get; set; } = false;

        // 「取得金星後排除任務」對緊急任務網開一面。
        // 🔑 預設 false ＝ 現行行為完全不變；要例外的人自己去勾。
        // 判別碼是 MissionAttributes.Critical（源自 WKSMissionUnit.IsSpecialQuest）。
        public bool RemoveAfterGoldKeepCritical { get; set; } = false;

        /// <summary>
        /// 製作任務算出「剩下的材料已經不可能拿到金星」之後要怎麼處置。預設 <c>Off</c>＝維持現行行為。
        /// </summary>
        /// <remarks>🔴 這是<b>破壞性</b>動作，所以預設關閉，而且只有在「這一輪除了金星以外不會交件」
        /// （<c>AutoTurnin</c> 或 <c>TurninGold</c>）時才會生效 —— 使用者本來就接受銀／銅星的話，
        /// 「拿不到金星」根本不是放棄的理由。判定本身見
        /// <see cref="ICE.Utilities.Cosmic_Helper.CraftGoldFeasibility"/>。</remarks>
        public GoldUnreachableAction CraftGoldUnreachable { get; set; } = GoldUnreachableAction.Off;

        /// <summary>
        /// 宇宙製作時要不要透過 Artisan 的「臨時求解器」IPC 指定求解器。
        /// </summary>
        /// <remarks>
        /// 🔴 覆寫是<b>臨時的</b>：不寫進使用者的 Artisan 設定檔，而且任務結束／ICE 停止／
        /// 外掛卸載時都會還原。實作見 <see cref="ICE.Utilities.CosmicSolverOverride"/>。
        /// </remarks>
        public CosmicCraftSolver CraftSolverOverride { get; set; } = CosmicCraftSolver.Expert;

        public bool ShowExtraMissionInfo { get; set; } = true;
        public Dictionary<uint, uint> ScoreKeeper { get; set; } = new();

        #endregion

        #region Table Settings

        public int TableSortOption { get; set; } = 0;
        public bool HideUnsupportedMissions { get; set; } = false;
        public bool AutoPickCurrentJob { get; set; } = false;
        public bool ShowCompletionWindow { get; set; } = false;
        public bool ShowCompletionOnlyJob { get; set; } = false;
        public bool ShowSelectedJobOnly { get; set; } = false;
        public bool ShowCompletion_MissingGold { get; set; } = false;
        public bool ShowManualMode { get; set; } = false;
        public bool Auto_ShowTokens { get; set; } = true;

        #endregion

        #region Repair Settings

        public bool SelfRepairGather { get; set; } = true;
        public bool SelfRepairCrafter { get; set; } = false;
        public bool RepairAtVendor { get; set; } = false;
        public int RepairPercent { get; set; } = 50;
        public bool SelfSpiritbondGather { get; set; } = true;

        #endregion

        #region Gathering Settings
        public int SelectedGatherIndex { get; set; } = 0;
        public bool UseGatheringFood { get; set; } = false;
        public uint GatheringFood { get; set; } = 0;

        /// <summary>
        /// 採集時是否每次都重新挑「離玩家最近而且還採得到」的採集點。
        /// 關掉就退回舊行為：照路線檔裡的先後順序一個接一個走。
        /// </summary>
        /// <remarks>
        /// 留這個開關是因為選點順序改變會連帶改變走位，實機萬一出現非預期的來回移動，
        /// 使用者可以自己關掉退回舊行為，不必等我們出新版。
        /// </remarks>
        public bool GatherPickClosestNode { get; set; } = true;

        /// <summary>
        /// 數量型任務（限量採集點／限時計分／採集指定數量，緊急任務除外）在高產II 加成算得出 +3 時，
        /// 不放莫非王土II（與莫非王土），改以高產II 為主。算不出加成時照原本的技能順序。
        /// </summary>
        public bool GatherPreferBountifulOnPlus3 { get; set; } = true;

        #region Cordial Settings

        public bool AutoCordial { get; set; } = false;
        public bool inverseCordialPrio { get; set; } = false;
        public int CordialMinGp { get; set; } = 0;
        public bool UseOnFisher { get; set; } = false;
        public bool PreventOvercap { get; set; } = false;
        public bool UseOnlyInMission { get; set; } = false;

        #endregion

        public List<GatherProfile> GatherSettings { get; set; } = new()
        {
            new GatherProfile { Id = 0, Name = "Defualt"},
        };

        public Dictionary<int, GatherProfile> GatherProfiles { get; set; } = new()
        {
            [0] = new GatherProfile() 
            { 
                Name = "Default",
            },
        };

        #endregion

        #region Gamba Settings

        // Gamba settings
        public List<Gamba> GambaItemWeights { get; set; } = new();
        public bool GambaEnabled { get; set; } = false;
        public bool GambaPreferSmallerWheel { get; set; } = false;
        public int GambaCreditsMinimum { get; set; } = 0;
        public int GambaDelay { get; set; } = 250;
        public bool GambaBetweenRuns = false;
        public int GambaAtAmount { get; set; } = 1000;

        /// <summary>轉盤權重來源改用市價（經 TCToolbox 查價）：每轉一次的期望 Gil 高的那一邊。手動權重保留不覆寫。</summary>
        /// <remarks>沒市價的道具（不能交易、沒資料、還在查）照手動權重 × <see cref="GambaGilPerWeight"/> 折算；TCToolbox 不在就整個退回手動。</remarks>
        public bool GambaUseMarketPrice { get; set; } = true;

        /// <summary>市價模式下，沒市價的道具手動權重 1 點折合多少 Gil。</summary>
        public int GambaGilPerWeight { get; set; } = 1000;

        /// <summary>轉盤與點數購物共用：市價要這麼多天內有成交才算（0＝不限制）；不符合的道具當成沒市價。</summary>
        public int MarketRecentSaleDays { get; set; } = 3;

        #endregion

        #region Misc

        public bool MoonSprint { get; set; } = true;
        public uint MountId { get; set; } = 0;
        public string MountName { get; set; } = "Mount Roulette";
        public float MountRadius { get; set; } = 15.0f;
        public float DismountRadius { get; set; } = 7.0f;
        public bool UseMountOutsideMission { get; set; } = true;
        public bool UseMountInMission { get; set; } = true;
        public float LeftColumnWidth { get; set; } = 300f;
        public bool PlaySoundAlert { get; set; } = false;
        public float SoundVolume { get; set; } = 0.5f;
        public int TimeHistoryLimit { get; set; } = 100;
        public bool RemoveStellarStatus { get; set; } = false;
        public bool ShowSPM { get; set; } = false;

        /// <summary>
        /// 宇宙探索任務交件拿到金評時，請 TataruPraise 念一句誇獎。
        /// </summary>
        /// <remarks>
        /// ⚠️ 預設開著，但實際會不會出聲還要看 TataruPraise 自己的總開關、冷卻，
        /// 以及它的誇獎池裡「宇宙」這個情境有沒有已合成的語音。
        /// </remarks>
        public bool PraiseOnGoldTurnin { get; set; } = true;

        /// <summary>
        /// 宇宙探索的自動化<b>達成停止條件收工</b>時，請 TataruPraise 念一句。
        /// </summary>
        /// <remarks>
        /// 🔴 一輪自動化<b>最多念一句</b>——ICE 的停止路徑有十幾條，去重靠
        /// <c>ICE.IPC.TataruPraiseIPC</c> 的 <c>stopNoticeArmed</c>（每幀重舉、送出即放下）。
        /// </remarks>
        public bool PraiseOnAutomationStopped { get; set; } = true;

        /// <summary>
        /// 宇宙探索的自動化<b>卡住被迫停下</b>時，請 TataruPraise 念一句「需要幫忙」。
        /// </summary>
        /// <remarks>
        /// ⚠️ 走 TataruPraise <b>既有</b>的「需要幫忙」情境，既有使用者本來就有那個情境的語音。
        /// </remarks>
        public bool PraiseOnAutomationStuck { get; set; } = true;

        /// <summary>自動化停下來時請 NotificationMaster 跳 Windows 通知（沒安裝就靜默）。</summary>
        public bool NotifyToastOnStop { get; set; } = false;

        /// <summary>自動化停下來時請 NotificationMaster 閃工作列圖示（沒安裝就靜默）。</summary>
        public bool NotifyFlashTaskbarOnStop { get; set; } = false;

        #endregion

        #region Relic Settings
        
        public bool TurninRelic { get; set; } = false;
        public Dictionary<uint, bool> ClassesUnlocked { get; set; } = new()
        {
            [8] = true,
            [9] = true,
            [10] = true,
            [11] = true,
            [12] = true,
            [13] = true,
            [14] = true,
            [15] = true,
            [16] = true,
            [17] = true,
            [18] = true
        };

        #endregion

        #region Shopping List

        public Dictionary<uint, CosmoShoppingList> CosmoShopping { get; set; } = new();
        public List<uint> CosmoShoppingOrder { get; set; } = new();
        public bool BuyItems { get; set; } = false;
        public int CosmoBuyAtAmount { get; set; } = 10000;

        /// <summary>點數購物依「每點信用點換到的市價」排序（經 TCToolbox 查價）；清單、數量與手動順序都保留。</summary>
        /// <remarks>沒市價的道具留在手動排的原位；TCToolbox 不在就照手動順序。</remarks>
        public bool CosmoShoppingSortByMarket { get; set; } = true;

        /// <summary>
        /// 遇到遊戲自己的「目前已經學會了該道具對應的內容」確認框時要不要放棄該件。
        /// 預設關閉＝維持上游行為（對任何 SelectYesno 一律按下確定）。
        /// </summary>
        /// <remarks>🔴 刻意不預設開啟：兌換商店賣的樂譜／演技教材是可交易的，有人就是要買已經學會的來賣。
        /// 要只擋特定幾件請改用逐項的 <see cref="CosmoShoppingList.SkipIfUnlocked"/>。</remarks>
        public bool HeedAlreadyLearnedPrompt { get; set; } = false;

        /// <summary>回基地時用探索計畫票據換證書（NPC 選單「探索計畫票據」）。預設關。</summary>
        public bool VoucherExchangeEnabled { get; set; } = false;

        /// <summary>票據到這個數量才去換；一換就換到不足 100 為止。</summary>
        public int VoucherExchangeAtAmount { get; set; } = 900;

        #endregion

        public Dictionary<uint, MissionSettings> MissionConfig { get; set; } = new();

        // 任務預設組（playlist）。名稱→啟用的任務 id 清單。
        // 載入時只切各任務的 Enabled，不動優先順序或個別任務設定。
        public Dictionary<string, List<uint>> MissionPlaylists { get; set; } = new();

        /// <summary>補金星清單：要重跑拿金星的任務 id。和任務表的勾選（<see cref="MissionSettings.Enabled"/>）互不影響。</summary>
        public List<uint> GoldListMissions { get; set; } = new();

        /// <summary>只接補金星清單上的任務（不看勾選、不看目前模式，走標準模式的挑法）。預設關。</summary>
        public bool GoldListOnly { get; set; } = false;

        public GoldListNoneAction GoldListWhenNone { get; set; } = GoldListNoneAction.Wait;

        /// <summary>清單上的任務拿到金星後自動移出清單。預設不移：重跑幾場是常態。</summary>
        public bool GoldListRemoveOnGold { get; set; } = false;

        public List<MissionCommand> PostMissionCommands { get; set; } = new();

        #region Tab Hider

        // 📌 舊側欄的五個開關（Show_StopWhen／_GatheringProfile／_MissionPriority／_MiscSettings／_HubActivities）已不在這裡，
        //    刻意不遷移到下面的新鍵：新鍵一個管一整頁，舊鍵管的是其中一個子分頁，照搬會把沒藏過的頁一起藏掉。
        //    舊設定檔裡留著的那幾行讀取時直接略過（YamlConfig 的 IgnoreUnmatchedProperties）。

        // 一個一級項一個開關，全部預設顯示＝現行版面零改變。
        // 🔴 「設定」頁**刻意沒有**開關：這幾個開關本身就住在它的「介面與導覽」節裡，
        //    它自己也能被藏的話，使用者就沒有任何辦法把藏掉的東西叫回來。
        //    改側欄那段碼之前先想清楚這件事（SelectableSidebar.Draw 有同樣的註記）。
        public bool Show_Page_Missions { get; set; } = true;
        public bool Show_Page_Gathering { get; set; } = true;
        public bool Show_Page_HubActivities { get; set; } = true;
        public bool Show_Page_MechaOps { get; set; } = true;
        public bool Show_Page_Help { get; set; } = true;

        // 側欄下半三組**直接畫在側欄裡**的控件（月球選擇／職業選擇／宇宙工具經驗值）的顯示開關。
        // ⚠️ 前綴刻意用 Show_Side_ 而不是 Show_Page_：這三組**沒有對應的頁**，
        //    MainWindow.MainBody() 的 switch 裡找不到它們的 case。
        // 📌 預設全部 true＝現行版面零改變（舊設定檔沒有這三個鍵，反序列化時吃到欄位初始值）。
        public bool Show_Side_MoonSelection { get; set; } = true;
        public bool Show_Side_ClassSelection { get; set; } = true;
        public bool Show_Side_ToolRelicXp { get; set; } = true;

        #endregion

        #region Debug

        public bool FailsafeRecipeSelect { get; set; } = false;
        public bool UseDummyXp { get; set; } = false;
        public Dictionary<int, CosmicHelper.XPType> DummyXP { get; set; } = new()
        {
            { 1, new CosmicHelper.XPType { CurrentXP = 0, NeededXP = 100} },
            { 2, new CosmicHelper.XPType { CurrentXP = 50, NeededXP = 200} },
            { 3, new CosmicHelper.XPType { CurrentXP = 100, NeededXP = 300} },
            { 4, new CosmicHelper.XPType { CurrentXP = 150, NeededXP = 400} },
            { 5, new CosmicHelper.XPType { CurrentXP = 200, NeededXP = 500} },
        };
        public uint PictoColor_Circle { get; set; } = 2616716297;
        public uint PictoColor_Dot { get; set; } = 2616716297;
        public uint PictoColor_Cone { get; set; } = 0;
        public bool UseDummyRanks { get; set; } = false;
        public bool ShowDummyA { get; set; } = false;
        public bool ShowDummyB { get; set; } = false;
        public bool ShowDummyC { get; set; } = false;
        public bool ShowDummyD { get; set; } = false;

        public bool DisablePathfindingToRedAlert { get; set; } = false;
        /// <summary>緊急警報期間做過緊急任務、ICE 再也接不到下一個時回基地一次（Task_CriticalReturn）。舊設定檔缺這個鍵時讀回預設值 true。</summary>
        public bool ReturnToBaseAfterCritical { get; set; } = true;
        /// <summary>緊急警報期間（緊急分頁有緊急任務）每個模式都先接緊急任務（Task_FindMission.Alert）。使用者要求，預設開。</summary>
        public bool CriticalFirstDuringAlert { get; set; } = true;
        /// <summary>前往下一個採集／釣魚任務前，預測先用宇宙返回回基地比直飛快才先回基地（Task_HubShortcut）。預設關。</summary>
        public bool TravelViaHubWhenFaster { get; set; } = false;
        /// <summary>ICE 跑的時候 AutoRetainer 探險逾期超過門檻就在聊天欄提醒一次（AutoRetainerOverdue）。預設關。</summary>
        public bool ArOverdueReminder { get; set; } = false;
        /// <summary>提醒門檻：逾期最久的僱員已逾期幾分鐘（夾在 10～180）。</summary>
        public int ArOverdueReminderMinutes { get; set; } = 30;
        public bool ShowDebugGatherInfo { get; set; } = false;

        /// <summary>
        /// 日誌<b>寫入端</b>門檻：低於這個等級的 log 完全不進緩衝區、不組字串、不呼叫 PluginLog。
        /// </summary>
        /// <remarks>
        /// 🔴 <c>IceLogging.MinimumLevel</c> 的 setter 會把值夾在 <c>Info</c> 以下 ——
        /// Information 是請使用者回報診斷的既定管道，關不掉。
        /// </remarks>
        public Utilities.Cosmic_Helper.IceLogging.LogLevel LogMinimumLevel { get; set; }
            = Utilities.Cosmic_Helper.IceLogging.LogLevel.Verbose;
        public string AuthorName { get; set; } = "Puni.sh Community";
        public string CustomRoutePath { get; set; } = string.Empty;


        #endregion

        #region Yaml Save Stuff

        public static string ConfigPath => Path.Combine(Svc.PluginInterface.ConfigDirectory.FullName, "Mission Config.yaml");
        private static CancellationTokenSource? _saveCts;
        private static readonly object _saveLock = new();

        // 這份設定自己的存檔閘門。⚠️ 它**不是**用來擋 IOException 的（那一層是 YamlConfig 的 per-path SemaphoreSlim）；
        //    它擋的是兩個存檔先各自拍好快照、再排隊寫檔時，先拍的那份反而**後**寫，磁碟上留下比較舊的快照。
        //    背景序列化也在這個閘門裡做 ⇒ 同一時間最多一份在序列化，排在後面的舊快照直接放棄、不白做。
        // ⚠️ 兩層閘門的取得順序永遠是「先 _saveGate 再 YamlConfig」（SaveAsync 與 SaveSync 都是），順序一致所以不會死結。
        private static readonly SemaphoreSlim _saveGate = new(1, 1);

        // 快照序號。🔑 遞增這個動作與「拍快照」在**同一個主執行緒的動作裡**完成，
        // 所以序號的大小關係就是快照的新舊關係。_writtenSeq 是已經真的寫進磁碟的最大序號。
        private static long _snapshotSeq;
        private static long _writtenSeq;

        // 存檔請求計數：_writtenRequest＝已寫進磁碟的快照涵蓋到第幾個請求。兩者不等＝還有沒落地的改動（卸載時要補寫）。
        private static long _requestSeq;
        private static long _writtenRequest;
        private static volatile bool _shutDown;

        // 背景序列化是否可用：null＝還沒稽核（第一次拍快照時在主執行緒上稽核一次）；false＝快照與本體共用了實例，
        // 改回在主執行緒上序列化（舊做法，慢但安全）。
        private static bool? _cloneSnapshotSafe;

        // Standard save. Deliberately routed through the debounced path: this config
        // is several hundred KB, so a burst of saves is collapsed into one write. No caller can
        // observe the difference - Save() was already asynchronous. Anything that
        // genuinely needs the bytes on disk before continuing already has SaveSync().
        void IYamlConfig.Save() => SaveDebounced();

        public void Save([CallerMemberName] string caller = "", [CallerFilePath] string file = "", [CallerLineNumber] int line = 0)
            => RequestSave(500, false, caller, file, line);

        /// <summary>重開後會不會重複花費／購買取決於這次改動時用這支（例：購買數量扣減）：照舊 500 ms 防抖，不受 <see cref="MinSnapshotIntervalMs"/> 限制。</summary>
        public void SaveUrgent([CallerMemberName] string caller = "", [CallerFilePath] string file = "", [CallerLineNumber] int line = 0)
            => RequestSave(500, true, caller, file, line);

        // 兩次存檔快照之間至少隔這麼久：每次存檔都是整份設定重新序列化（數十 ms、十幾 MiB 配置），
        // 連續改設定時原本每隔 0.5 秒就整份重寫一次。最後一次改動照樣會寫到，卸載時另有補寫（FlushPendingSave）。
        internal const int MinSnapshotIntervalMs = 5000;
        private static long _lastSnapshotTick; // 0＝還沒拍過快照
        private static long _pendingUrgentDeadline; // 0＝沒有待寫的急件；拍快照時清掉

        /// <summary>這次存檔請求要等多久才拍快照：至少 <paramref name="delayMs"/>（防抖）；一般請求另外離上一次快照至少 <see cref="MinSnapshotIntervalMs"/>。</summary>
        /// <remarks>還有急件在等時，後來的一般請求取消並取代它，但不能把它的期限往後推。</remarks>
        internal static int SaveDelayMs(int delayMs, long nowTick, long lastSnapshotTick, bool urgent, long pendingUrgentDeadline)
        {
            long wait = urgent || lastSnapshotTick == 0
                ? delayMs
                : Math.Max(delayMs, Math.Min(MinSnapshotIntervalMs - (nowTick - lastSnapshotTick), MinSnapshotIntervalMs));
            if (pendingUrgentDeadline != 0)
                wait = Math.Min(wait, Math.Max(0, pendingUrgentDeadline - nowTick));
            return (int)wait;
        }

        // 存檔來源統計，只給診斷記錄用：滿一小時後的下一次存檔請求寫一行 Information（請求數、實際寫入數、請求最多的呼叫點）。
        private const long SaveTallyWindowMs = 60 * 60 * 1000;
        private static readonly Dictionary<(string File, int Line, string Member), int> _saveRequestTally = new();
        private static long _saveTallyStartTick;
        private static long _snapshotsTaken;

        // 只在 _saveLock 內呼叫；回 null＝這次不用寫統計。
        private static string? TallySaveRequest(string file, int line, string member)
        {
            var now = Environment.TickCount64;
            if (_saveTallyStartTick == 0)
                _saveTallyStartTick = now;
            var key = (file, line, member);
            _saveRequestTally[key] = _saveRequestTally.GetValueOrDefault(key) + 1;
            if (now - _saveTallyStartTick < SaveTallyWindowMs)
                return null;

            var requests = _saveRequestTally.Values.Sum();
            var top = string.Join("、", _saveRequestTally.OrderByDescending(x => x.Value).Take(5)
                .Select(x => $"{Path.GetFileNameWithoutExtension(x.Key.File)}.{x.Key.Member}:{x.Key.Line}×{x.Value}"));
            var report = $"[MissionConfigs] 過去 {(now - _saveTallyStartTick) / 60000} 分鐘：存檔請求 {requests} 次、實際整份寫入 "
                       + $"{Interlocked.Exchange(ref _snapshotsTaken, 0)} 次；請求最多的呼叫點：{top}";
            _saveRequestTally.Clear();
            _saveTallyStartTick = now;
            return report;
        }

        // Debounced save for rapid operations
        public void SaveDebounced(int delayMs = 500, [CallerMemberName] string caller = "", [CallerFilePath] string file = "", [CallerLineNumber] int line = 0)
            => RequestSave(delayMs, false, caller, file, line);

        private void RequestSave(int delayMs, bool urgent, string caller, string file, int line)
        {
            string? tallyReport;
            lock (_saveLock)
            {
                if (_shutDown)
                    return;
                Interlocked.Increment(ref _requestSeq);
                tallyReport = TallySaveRequest(file, line, caller);
                _saveCts?.Cancel();
                _saveCts = new CancellationTokenSource();
                var cts = _saveCts;
                var now = Environment.TickCount64;
                var wait = SaveDelayMs(delayMs, now, Interlocked.Read(ref _lastSnapshotTick), urgent, Interlocked.Read(ref _pendingUrgentDeadline));
                if (urgent || Interlocked.Read(ref _pendingUrgentDeadline) != 0)
                    Interlocked.Exchange(ref _pendingUrgentDeadline, now + wait);

                _ = Task.Run(async () =>
                {
                    try
                    {
                        await Task.Delay(wait, cts.Token);
                        await SaveAsync().ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        // Newer save cancelled this one
                    }
                    catch (Exception ex)
                    {
                        PluginLog.Error($"Failed to save MissionConfigs: {ex}");
                    }
                });
            }
            if (tallyReport != null)
                PluginLog.Information(tallyReport);
        }

        private readonly record struct SaveSnapshotData(MissionConfigs? Copy, string? Yaml, long Seq, long Request);

        // Core async implementation
        // 🔴🔴 快照必須在**遊戲主執行緒**上拍：MissionConfig 是裸 Dictionary、GambaItemWeights 之類是裸 List，改動它們的是主執行緒。
        // 📌 主執行緒上只做深拷貝（CloneForSave，不到 1 ms）；序列化（數十 ms、十幾 MiB 配置）與寫檔都在執行緒池上。
        // 🔴 一定要經 Task.Run 換到執行緒池：RunOnFrameworkThread 的工作在主執行緒完成，await 的接續會直接內聯在主執行緒上跑。
        public async Task SaveAsync()
        {
            if (_shutDown)
                return;

            var snapshot = await Svc.Framework.RunOnFrameworkThread(TakeSnapshot).ConfigureAwait(false);
            if (snapshot.Copy == null && snapshot.Yaml == null)
                return;

            await Task.Run(() => WriteSnapshotAsync(snapshot)).ConfigureAwait(false);
        }

        private SaveSnapshotData TakeSnapshot()
        {
            if (_shutDown)
                return default;

            var request = Interlocked.Read(ref _requestSeq);
            var seq = Interlocked.Increment(ref _snapshotSeq);
            Interlocked.Exchange(ref _pendingUrgentDeadline, 0);
            Interlocked.Exchange(ref _lastSnapshotTick, Environment.TickCount64);
            Interlocked.Increment(ref _snapshotsTaken);
            if (_cloneSnapshotSafe != false)
            {
                var clone = CloneForSave();
                if (_cloneSnapshotSafe == null)
                    _cloneSnapshotSafe = AuditSnapshot(clone);
                if (_cloneSnapshotSafe == true)
                    return new SaveSnapshotData(clone, null, seq, request);
            }
            return new SaveSnapshotData(null, YamlConfig.Serialize(this), seq, request);
        }

        private bool AuditSnapshot(MissionConfigs clone)
        {
            try
            {
                var shared = SaveSnapshot.FindShared(this, clone);
                if (shared.Count == 0)
                    return true;
                PluginLog.Warning($"[MissionConfigs] 存檔快照與設定共用了實例，改回在主執行緒序列化（存檔時畫面會頓一下）：{string.Join("、", shared)}");
                return false;
            }
            catch (Exception ex)
            {
                PluginLog.Warning($"[MissionConfigs] 存檔快照稽核失敗，改回在主執行緒序列化：{ex}");
                return false;
            }
        }

        private static async Task WriteSnapshotAsync(SaveSnapshotData snapshot)
        {
            await _saveGate.WaitAsync().ConfigureAwait(false);
            try
            {
                // 已經有更新的快照寫下去了 ⇒ 放棄這一份，不要用舊的蓋掉新的。
                if (snapshot.Seq < Interlocked.Read(ref _writtenSeq))
                    return;

                var yaml = snapshot.Yaml ?? YamlConfig.Serialize(snapshot.Copy!);
                await YamlConfig.WriteAsync(yaml, ConfigPath).ConfigureAwait(false);
                MarkWritten(snapshot.Seq, snapshot.Request);
            }
            finally
            {
                _saveGate.Release();
            }
        }

        // 只在 _saveGate 裡呼叫。
        private static void MarkWritten(long seq, long request)
        {
            Interlocked.Exchange(ref _writtenSeq, seq);
            if (request > Interlocked.Read(ref _writtenRequest))
                Interlocked.Exchange(ref _writtenRequest, request);
        }

        // Synchronous for migrations/critical paths
        public void SaveSync()
        {
            _saveGate.Wait();
            try
            {
                var request = Interlocked.Read(ref _requestSeq);
                var seq = Interlocked.Increment(ref _snapshotSeq);
                YamlConfig.SaveSync(this, ConfigPath);
                MarkWritten(seq, request);
            }
            finally
            {
                _saveGate.Release();
            }
        }

        /// <summary>卸載時呼叫：取消還在等防抖的存檔；有還沒寫進磁碟的存檔請求就在呼叫端執行緒同步寫一次。之後的存檔請求一律忽略。</summary>
        /// <remarks>⚠️ 會等正在背景寫的那一份寫完（_saveGate），最多一次序列化＋寫檔的時間；只在卸載時呼叫。</remarks>
        internal void FlushPendingSave()
        {
            lock (_saveLock)
            {
                _shutDown = true;
                _saveCts?.Cancel();
            }
            if (Interlocked.Read(ref _requestSeq) > Interlocked.Read(ref _writtenRequest))
                SaveSync();
        }

        /// <summary>
        /// 讀檔當下補齊：設定檔寫成空值的集合與設定物件換回預設，空的任務／形狀／紀錄條目補新的或拿掉。
        /// </summary>
        /// <remarks>契約：<see cref="ICE.C"/> 拿到的設定裡，這些集合與條目一律非 null，使用端不再各自判。</remarks>
        internal MissionConfigs FillNulls()
        {
            var defaults = new MissionConfigs();
            foreach (var p in typeof(MissionConfigs).GetProperties(BindingFlags.Instance | BindingFlags.Public))
            {
                if (p.CanWrite && !p.PropertyType.IsValueType && p.GetValue(this) == null)
                    p.SetValue(this, p.GetValue(defaults));
            }
            foreach (var id in MechaShapeOverrides.Keys.Where(k => MechaShapeOverrides[k] == null).ToList())
                MechaShapeOverrides.Remove(id);
            foreach (var id in MissionConfig.Keys.Where(k => MissionConfig[k] == null).ToList())
                MissionConfig[id] = new();
            foreach (var m in MissionConfig.Values)
            {
                (m.TurninRecords ??= new()).RemoveAll(r => r == null);
                (m.AbandonRecords ??= new()).RemoveAll(r => r == null);
            }
            return this;
        }

        /// <summary>存檔用的深拷貝：只在主執行緒上呼叫。回傳的物件圖不與本體共用任何集合或設定物件實例。</summary>
        /// <remarks>🔴 新增集合或設定物件型別的成員時要在這裡補一行；漏了會被第一次存檔的 <see cref="SaveSnapshot.FindShared"/> 抓到並退回主執行緒序列化。</remarks>
        internal MissionConfigs CloneForSave()
        {
            var c = SaveSnapshot.Shallow(this)!;
            c.MechaShapeOverrides = SaveSnapshot.CopyDict(MechaShapeOverrides, SaveSnapshot.Shallow)!;
            c.MechaAoeSkillToggles = SaveSnapshot.CopyDict(MechaAoeSkillToggles)!;
            c.MissionPrio = SaveSnapshot.CopyList(MissionPrio)!;
            c.RankPrio = SaveSnapshot.CopyList(RankPrio)!;
            c.JobPrio = SaveSnapshot.CopyList(JobPrio)!;
            c.ScoreKeeper = SaveSnapshot.CopyDict(ScoreKeeper)!;
            c.GatherSettings = SaveSnapshot.CopyList(GatherSettings, CloneGatherProfile)!;
            c.GatherProfiles = SaveSnapshot.CopyDict(GatherProfiles, CloneGatherProfile)!;
            c.GambaItemWeights = SaveSnapshot.CopyList(GambaItemWeights, SaveSnapshot.Shallow)!;
            c.ClassesUnlocked = SaveSnapshot.CopyDict(ClassesUnlocked)!;
            c.CosmoShopping = SaveSnapshot.CopyDict(CosmoShopping, SaveSnapshot.Shallow)!;
            c.CosmoShoppingOrder = SaveSnapshot.CopyList(CosmoShoppingOrder)!;
            c.MissionConfig = SaveSnapshot.CopyDict(MissionConfig, CloneMissionSettings)!;
            c.MissionPlaylists = SaveSnapshot.CopyDict(MissionPlaylists, l => SaveSnapshot.CopyList(l)!)!;
            c.GoldListMissions = SaveSnapshot.CopyList(GoldListMissions)!;
            c.PostMissionCommands = SaveSnapshot.CopyList(PostMissionCommands, SaveSnapshot.Shallow)!;
            c.DummyXP = SaveSnapshot.CopyDict(DummyXP, SaveSnapshot.Shallow)!;
            return c;
        }

        private static MissionSettings CloneMissionSettings(MissionSettings s)
        {
            if (s == null)
                return null!;
            var c = SaveSnapshot.Shallow(s)!;
            c.TurninRecords = SaveSnapshot.CopyList(s.TurninRecords, SaveSnapshot.Shallow)!;
            c.AbandonRecords = SaveSnapshot.CopyList(s.AbandonRecords, SaveSnapshot.Shallow)!;
            c.Times = SaveSnapshot.CopyList(s.Times)!;
            return c;
        }

        private static GatherProfile CloneGatherProfile(GatherProfile p)
        {
            if (p == null)
                return null!;
            var c = SaveSnapshot.Shallow(p)!;
            if (p.GatherBuffs != null)
            {
                c.GatherBuffs = SaveSnapshot.Shallow(p.GatherBuffs)!;
                c.GatherBuffs.Buffs = SaveSnapshot.CopyDict(p.GatherBuffs.Buffs, SaveSnapshot.Shallow)!;
            }
            return c;
        }

        #endregion
    }

    public class MissionSettings
    {
        public bool Enabled { get; set; } = false;
        public bool ManualMode { get; set; } = false;
        public int GatherProfileId { get; set; } = 0;
        public int GProfileId { get; set; } = 0;
        public bool AutoTurnin { get; set; } = true;
        public bool TurninGold { get; set; } = false;
        public bool TurninSilver { get; set; } = false;
        public bool TurninBronze { get; set; } = false;
        public bool Use_BuildinPreset { get; set; } = false;
        public string AutoHookPresetName { get; set; } = string.Empty;
        public double BestTime { get; set; } = double.MaxValue;
        public double AverageTime { get; set; } = 0;
        public double AverageBronzeTime { get; set; } = 0;
        public double AverageSilverTime { get; set; } = 0;
        public double AverageGoldTime { get; set; } = 0;
        public double AverageCriticalTime { get; set; } = 0;
        public int TotalCompletions { get; set; } = 0;
        public int BronzeCompletion { get; set; } = 0;
        public int SilverCompletions { get; set; } = 0;
        public int GoldCompletions { get; set; } = 0;
        public int CriticalCompletions { get; set; } = 0;
        public int FailedCounters { get; set; } = 0;
        // 放棄任務累積耗時（秒）。刷職業成果時「金星不可達就放棄」（craftGoldUnreachable: Abandon）
        // 是迴圈裡的真實成本，但既有的每分成果只除以「交件耗時」，會系統性高估不穩金星的任務。
        // ⚠️ 舊設定檔沒有這個鍵，反序列化時吃初始值 0。
        public double AbandonedTimeSeconds { get; set; } = 0;
        public List<TurninData> TurninRecords { get; set; } = new();
        // 與 FailedCounters 同步追加；有它之前的放棄只留在計數裡，這裡查不到。
        public List<AbandonData> AbandonRecords { get; set; } = new();
        // Old References to time below for migration
        [YamlIgnore]
        public List<double> Times { get; set; } = new();
    }

    public class TurninData
    {
        public double Time { get; set; }
        public TurninState State { get; set; }
        /// <summary>交件時間（Unix 秒）；0＝有這個欄位之前的舊紀錄，時間不明。</summary>
        public long At { get; set; }
    }

    public class AbandonData
    {
        /// <summary>放棄時間（Unix 秒）。</summary>
        public long At { get; set; }
        /// <summary>從開始計時到放棄的秒數。</summary>
        public double Seconds { get; set; }
        /// <summary><see cref="MissionTimer.AbandonMission"/> 的 how（「放棄」或「未達銅星回報」）。</summary>
        public string How { get; set; } = string.Empty;
    }

    public class GatherProfile
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
        public int MinimumGp { get; set; } = -1;
        public int DualClassCraftAmount { get; set; } = 1;
        public GatherBuffs GatherBuffs { get; set; } = new();
    }

    public class GatherBuff
    {
        public bool Enabled { get; set; } = false;
        public int MinGp { get; set; }
        public int MaxUse { get; set; } = -1;
    }

    public class GatherBuffs
    {
        public Dictionary<string, GatherBuff> Buffs { get; set; } = new()
        {
            ["BoonIncrease2"] = new() { MinGp = 100 },
            ["BoonIncrease1"] = new() { MinGp = 50 },
            ["Tidings"] = new() { MinGp = 200 },
            ["YieldII"] = new() { MinGp = 500 },
            ["YieldI"] = new() { MinGp = 400 },
            ["BountifulYieldII"] = new() { MinGp = 100 },
            ["BonusIntegrity"] = new() { MinGp = 300 },
            ["BonusIntegrityChance"] = new() { Enabled = true, MinGp = 0 },
            ["FieldMasteryIII"] = new() { MinGp = 250 },
            ["FieldMasteryII"] = new() { MinGp = 100 },
            ["FieldMasteryI"] = new() { MinGp = 50 },
            ["FieldMasteryTemp"] = new() { MinGp = 50},
        };

        public int BountifulMinItem { get; set; } = 4;
    }

    public class Gamba
    {
        public uint ItemId { get; set; }
        public int Weight { get; set; } = 0;
        public GambaType Type { get; set; }
    }

    /// <summary>
    /// 單一機甲技能的範圍形狀覆蓋值。每個維度都是 <c>float?</c>：
    /// <c>null</c> ＝這個維度不覆蓋，走預設（舊鍵或 Lumina 原值）。
    /// 🔴 <b>用 <c>float?</c> 而不是拿 0 當哨兵</b>：0 是一個合法的角度／距離輸入，
    /// 拿它當「沒設定」的話，使用者把滑桿拉到底就會變成「重設」——那是靜默的行為錯誤。
    /// </summary>
    public class MechaShapeOverride
    {
        public float? Primary { get; set; }
        public float? HalfWidth { get; set; }
        public float? AngleDeg { get; set; }

        /// <summary>三個維度都沒設＝這筆等於不存在，可以從字典裡移掉。</summary>
        public bool IsEmpty => Primary == null && HalfWidth == null && AngleDeg == null;
    }

    public class CosmoShoppingList
    {
        public int KeepAmount { get; set; } = 0;
        public int BuyAmount { get; set; } = 0;
        public bool KeepBuying { get; set; } = false;

        /// <summary>
        /// 這件道具「已經學會／已經登錄」之後就不要再買。預設關閉＝維持上游行為。
        /// </summary>
        /// <remarks>
        /// ⚠️ 刻意不做成「已學會就一律不買」：這些道具是可交易的，
        /// 有人買來就是要賣掉。所以做成逐項開關而不是全域行為。
        /// </remarks>
        public bool SkipIfUnlocked { get; set; } = false;
    }

    public class MissionCommand
    {
        public required string command { get; set; }
        public int Delay { get; set; } = 0;
    }
}
