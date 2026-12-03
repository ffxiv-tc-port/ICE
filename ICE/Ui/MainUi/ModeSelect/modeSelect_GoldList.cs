using Dalamud.Interface;
using Dalamud.Interface.Colors;
using Dalamud.Interface.Utility.Raii;
using FFXIVClientStructs.FFXIV.Client.Game.WKS;
using ICE.Utilities.Cosmic_Helper;
using ICE.Utilities.ImGuiTools;
using System.Collections.Generic;

namespace ICE.Ui.MainUi.ModeSelect
{
    /// <summary>任務頁的「補金星清單」分節，與頂列的「只接補金星清單」提示。只在框架執行緒（繪製）呼叫。</summary>
    internal static class modeSelect_GoldList
    {
        private static int addId;
        private static string status = string.Empty;

        private const string Intro =
            "把想重跑拿金星的任務放進這份清單。開啟「只接補金星清單上的任務」後，ICE 只接清單上的任務："
            + "不看任務表的勾選（被「取得金星後停用」關掉的任務也會接），也不管目前選的模式，一律照標準模式的順序挑"
            + "（緊急 → 限定 → 一般，一般任務會重骰）。只接目前職業、目前星球的任務；清單跨職業時，"
            + "要開「候選池空了自動換職業」才會換過去。";

        /// <summary>頂列：清單模式開著時，在開始／停止旁邊標出來。</summary>
        internal static void DrawHeaderBadge()
        {
            if (!C.GoldListOnly)
                return;
            ImGui.SameLine(0, UiScale.Px(10));
            ImGui.TextColored(ImGuiColors.DalamudYellow, $"只接補金星清單（{(C.GoldListMissions ?? []).Count}）");
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("開著時一律照標準模式的順序挑清單上的任務，目前選的模式暫時不用。到下面的「補金星清單」分節關掉。");
        }

        internal static void Draw()
        {
            if (!ImGui_Tools.PageSection($"補金星清單（{(C.GoldListMissions ?? []).Count}）", "ICESecGoldList"))
                return;

            C.GoldListMissions ??= new();
            ImGui_Tools.FoldedHelp(Intro);

            var listOnly = C.GoldListOnly;
            if (ImGui.Checkbox("只接補金星清單上的任務###ICEGoldListOnly", ref listOnly))
            {
                C.GoldListOnly = listOnly;
                C.Save();
            }

            ImGui.SetNextItemWidth(UiScale.Px(260));
            var whenNone = C.GoldListWhenNone;
            if (ImGui.BeginCombo("清單上的任務都接不到時###ICEGoldListWhenNone", WhenNoneText(whenNone)))
            {
                foreach (var option in Enum.GetValues<GoldListNoneAction>())
                {
                    if (ImGui.Selectable(WhenNoneText(option), option == whenNone))
                    {
                        C.GoldListWhenNone = option;
                        C.Save();
                    }
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip(WhenNoneHelp(option));
                }
                ImGui.EndCombo();
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(WhenNoneHelp(whenNone));

            var removeOnGold = C.GoldListRemoveOnGold;
            if (ImGui.Checkbox("拿到金星後移出清單###ICEGoldListRemoveOnGold", ref removeOnGold))
            {
                C.GoldListRemoveOnGold = removeOnGold;
                C.Save();
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("關著（預設）＝拿到金星也留在清單上，可以再跑幾場。");

            DrawAddRow();
            DrawTable();
        }

        private static string WhenNoneText(GoldListNoneAction action) => action switch
        {
            GoldListNoneAction.FallBackToNormal => "退回平常的選任務方式",
            _ => "等待清單上的任務",
        };

        private static string WhenNoneHelp(GoldListNoneAction action) => action switch
        {
            GoldListNoneAction.FallBackToNormal =>
                "清單上的任務這一輪接不到，就照目前的模式與勾選接一個任務（聊天欄提示一次），接完再回到清單。\n一般任務不會為了清單重骰。",
            _ => "只接清單上的任務：一般任務照常重骰（到「連續重骰上限」就停），清單只剩限定／緊急任務時每 10 秒重查。\n"
                 + "目前職業在這顆星球清單上一個都沒有就停止。",
        };

        private static void DrawAddRow()
        {
            ImGui.SetNextItemWidth(UiScale.Px(90));
            ImGui.InputInt("###ICEGoldListAddId", ref addId, 0);
            ImGui.SameLine();
            if (ImGui.Button("加入任務編號###ICEGoldListAdd"))
                status = TryAdd((uint)Math.Max(addId, 0));

            var selected = modeSelect_TableInfo.selectedMission;
            if (selected != 0)
            {
                ImGui.SameLine();
                if (ImGui.Button($"加入任務表選取的 [{selected}]###ICEGoldListAddSelected"))
                    status = TryAdd(selected);
            }

            ImGui.SameLine();
            var goldReadable = GoldReadable();
            using (ImRaii.Disabled(!goldReadable))
            {
                if (ImGui.Button("帶入從沒金過的任務###ICEGoldListSuggest"))
                    status = AddNeverGolded();
            }
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip(goldReadable
                    ? "加入跑過至少一次、遊戲說還沒拿到金星的任務（緊急任務沒有金星，不列）。已在清單上的不重複加。"
                    : "要在宇宙探索的區域裡才讀得到金星狀態。");

            if (status.Length > 0)
            {
                ImGui.SameLine();
                ImGui.TextDisabled(status);
            }
        }

        private static string TryAdd(uint id)
        {
            if (!CosmicHelper.SheetMissionDict.ContainsKey(id))
                return $"找不到任務 {id}";
            if (C.GoldListMissions.Contains(id))
                return $"任務 {id} 已經在清單上";
            C.GoldListMissions.Add(id);
            C.Save();
            return $"已加入 {MissionChain.DescribeMission(id)}";
        }

        private static unsafe bool GoldReadable() => WKSManager.Instance() != null;

        private static unsafe string AddNeverGolded()
        {
            var manager = WKSManager.Instance();
            if (manager == null)
                return "讀不到金星狀態";

            var candidates = new List<GoldListRules.Candidate>();
            foreach (var (id, cfg) in C.MissionConfig)
            {
                if (!CosmicHelper.SheetMissionDict.TryGetValue(id, out var info))
                    continue;
                candidates.Add(new(id, cfg.TotalCompletions + cfg.FailedCounters, !info.Attributes.HasFlag(MissionAttributes.Critical)));
            }

            var golded = new Dictionary<uint, bool>();
            foreach (var c in candidates)
                golded[c.Id] = manager->IsMissionGolded(c.Id);

            var added = GoldListRules.SuggestNeverGolded(candidates, id => golded.GetValueOrDefault(id), C.GoldListMissions);
            if (added.Count == 0)
                return "沒有符合的任務";
            C.GoldListMissions.AddRange(added);
            C.Save();
            return $"加入了 {added.Count} 個";
        }

        private static unsafe void DrawTable()
        {
            var list = C.GoldListMissions;
            if (list.Count == 0)
            {
                ImGui.TextDisabled("清單是空的。");
                return;
            }

            var manager = WKSManager.Instance();
            uint? remove = null;
            var maxHeight = TableMaxHeight(list.Count, out var scroll);
            var flags = ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.SizingFixedFit;
            if (scroll)
                flags |= ImGuiTableFlags.ScrollY;
            if (!ImGui.BeginTable("###ICEGoldListTable", 8, flags, scroll ? new Vector2(0, maxHeight) : Vector2.Zero))
                return;

            if (scroll)
                ImGui.TableSetupScrollFreeze(0, 1);
            ImGui.TableSetupColumn("任務", ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableSetupColumn("職業");
            ImGui.TableSetupColumn("交件");
            ImGui.TableSetupColumn("金");
            ImGui.TableSetupColumn("失敗");
            ImGui.TableSetupColumn("金星");
            ImGui.TableSetupColumn("勾選");
            ImGui.TableSetupColumn("###remove");
            ImGui.TableHeadersRow();

            foreach (var id in list)
            {
                ImGui.TableNextRow();
                var known = CosmicHelper.SheetMissionDict.TryGetValue(id, out var info);
                C.MissionConfig.TryGetValue(id, out var cfg);

                ImGui.TableNextColumn();
                ImGui.TextUnformatted(known ? $"[{id}] {GameTextUtil.StripGameIcons(info!.Name)}" : $"[{id}] ?");

                ImGui.TableNextColumn();
                ImGui.TextUnformatted(known ? string.Join("、", info!.Jobs.Select(ToolXpRelay.JobName)) : "?");

                ImGui.TableNextColumn();
                CountCell(cfg?.TotalCompletions);
                ImGui.TableNextColumn();
                CountCell(cfg == null ? null : MissionGrading.GoldCompletions(cfg.GoldCompletions, cfg.TotalCompletions, known && info!.IsUngraded));
                ImGui.TableNextColumn();
                CountCell(cfg?.FailedCounters);

                ImGui.TableNextColumn();
                if (manager == null || !known)
                {
                    ImGui.TextDisabled("?");
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip(known ? "要在宇宙探索的區域裡才讀得到金星狀態。" : "這個版本的任務表裡沒有這個任務。");
                }
                else if (manager->IsMissionGolded(id))
                    ImGui.TextColored(ImGuiColors.DalamudYellow, "已金");
                else
                    ImGui.TextUnformatted("未金");

                ImGui.TableNextColumn();
                if (cfg == null)
                    ImGui.TextDisabled("?");
                else if (cfg.Enabled)
                    ImGui.TextUnformatted("是");
                else
                    ImGui.TextDisabled("否");
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("任務表的勾選。清單模式不看這一欄，平常的模式才看。");

                ImGui.TableNextColumn();
                if (ImGuiEx.IconButton(FontAwesomeIcon.Trash, $"###ICEGoldListRemove{id}"))
                    remove = id;
            }
            ImGui.EndTable();

            if (remove is uint r)
            {
                list.Remove(r);
                C.Save();
            }
        }

        private const int MaxVisibleRows = 12;
        private const int MinVisibleRows = 3;
        private const float MaxHeightFraction = 0.4f;

        /// <summary>
        /// 清單估高超過上限（12 列與所在視窗高的 40% 取小、至少 3 列）才回 <paramref name="scroll"/>=true，
        /// 表格改用自己的捲動區、高度定在回傳值；沒超過就照內容高度畫，不留空白。
        /// 不限高的話清單會把下面填滿剩餘高度的任務表擠到沒有高度。
        /// </summary>
        private static float TableMaxHeight(int rows, out bool scroll)
        {
            var cellPadY = ImGui.GetStyle().CellPadding.Y * 2;
            float iconFrame;
            using (ImRaii.PushFont(UiBuilder.IconFont))
                iconFrame = ImGui.GetFrameHeight();
            var rowHeight = Math.Max(iconFrame, ImGui.GetFrameHeight()) + cellPadY;
            var headerHeight = ImGui.GetTextLineHeight() + cellPadY;

            var cap = Math.Min(headerHeight + rowHeight * MaxVisibleRows, ImGui.GetWindowHeight() * MaxHeightFraction);
            cap = Math.Max(cap, headerHeight + rowHeight * MinVisibleRows);
            scroll = headerHeight + rowHeight * rows > cap;
            return cap;
        }

        private static void CountCell(int? value)
        {
            if (value is int v)
                ImGui.TextUnformatted(v.ToString());
            else
                ImGui.TextDisabled("?");
        }
    }
}
