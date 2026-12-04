using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using ECommons.GameHelpers;
using ICE.Utilities.Cosmic_Helper;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using Lumina.Excel;
using Lumina.Excel.Sheets;
using System.Collections.Generic;
using static ECommons.UIHelpers.AddonMasterImplementations.AddonMaster;
using GameObjectStruct = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace ICE.Utilities.MechaOps;

// 本檔契約：
//  - NPC 不寫死 ID：載入時從資料表建 DataId 集合（ENpcBase.ENpcData 指向名稱以 CtsWksMechaEntryTicketCounter 開頭的 CustomTalk），
//    兩顆星球、各建設階段的分身一起涵蓋；每幀從 ObjectTable 重找，只回傳純值或當場用掉的物件。
//  - 選單／確認框／對話文字從同一張 custom 表讀（TALK_CHOICES2／QUESTION／WARP_TALK1／WARP_TALK2）；讀不到就是 null，呼叫端不按。
//  - Talk 文字只在呼叫端確認窗就緒、守衛沒擋時當幀讀，兩個文字節點都比（不依賴哪一個是本文）。

/// <summary>機甲行動傳送 NPC 的資料表查詢、物件搜尋與對話文字。只在框架執行緒呼叫。</summary>
internal static unsafe class MechaJoinNpc
{
    private const string Prefix = "[MechaJoin]";
    private const string CustomTalkPrefix = "CtsWksMechaEntryTicketCounter";

    /// <summary>對話中要按的選單與確認框文字；<c>null</c>＝讀不到。</summary>
    public static string? ChoiceHelper { get; private set; }
    public static string? Question { get; private set; }
    public static string? WarpOpen { get; private set; }
    public static string? WarpClosed { get; private set; }

    public static IReadOnlySet<uint> NpcDataIds => npcDataIds;
    private static HashSet<uint> npcDataIds = [];
    private static bool loaded;
    public static string LoadFailure { get; private set; } = "";

    /// <summary>載入資料表（只做一次）；回 false＝這一版找不到 NPC 或文字，整串不能對話。</summary>
    public static bool EnsureLoaded()
    {
        if (loaded)
            return LoadFailure.Length == 0;
        loaded = true;

        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            var talkIds = new Dictionary<uint, string>();
            foreach (var row in Svc.Data.GetExcelSheet<CustomTalk>())
            {
                var name = row.Name.ExtractText();
                if (name.StartsWith(CustomTalkPrefix, StringComparison.Ordinal))
                    talkIds[row.RowId] = name;
            }

            var ids = new HashSet<uint>();
            foreach (var npc in Svc.Data.GetExcelSheet<ENpcBase>())
            {
                foreach (var data in npc.ENpcData)
                {
                    if (talkIds.ContainsKey(data.RowId))
                    {
                        ids.Add(npc.RowId);
                        break;
                    }
                }
            }
            npcDataIds = ids;

            var texts = talkIds.Values.Distinct().ToList();
            if (texts.Count > 0)
                LoadTexts(texts[0]);

            LoadFailure = ids.Count == 0 ? "資料表找不到機甲行動傳送 NPC"
                : ChoiceHelper == null || Question == null ? "讀不到 NPC 選單或確認框文字"
                : "";
            IceLogging.Info(
                $"資料表：CustomTalk {talkIds.Count} 列 [{string.Join(",", talkIds.Select(kv => $"{kv.Key}={kv.Value}"))}]"
                + $"；NPC DataId [{string.Join(",", ids.Order())}]"
                + $"；文字 選項={Len(ChoiceHelper)} 確認={Len(Question)} 窗開={Len(WarpOpen)} 窗未開={Len(WarpClosed)} 字"
                + $"；{sw.ElapsedMilliseconds} ms" + (LoadFailure.Length > 0 ? $"；失敗：{LoadFailure}" : ""),
                Prefix);
        }
        catch (Exception ex)
        {
            LoadFailure = $"讀資料表失敗：{ex.Message}";
            IceLogging.Error($"讀機甲行動 NPC 資料表失敗：{ex}", Prefix);
        }
        return LoadFailure.Length == 0;

        static string Len(string? s) => s == null ? "?" : s.Length.ToString();
    }

    /// <summary>custom 表路徑＝custom/名稱尾碼前三碼/名稱（例：..._00932 → custom/009/..._00932）。</summary>
    private static void LoadTexts(string name)
    {
        var us = name.LastIndexOf('_');
        if (us < 0 || name.Length - us - 1 < 3)
            return;
        var path = $"custom/{name.Substring(us + 1, 3)}/{name}";
        ExcelSheet<RawRow> sheet;
        try
        {
            sheet = Svc.Data.Excel.GetSheet<RawRow>(name: path);
        }
        catch (Exception ex)
        {
            IceLogging.Info($"讀不到 {path}：{ex.Message}", Prefix);
            return;
        }

        var keyPrefix = "TEXT_" + name.ToUpperInvariant() + "_";
        foreach (var row in sheet)
        {
            string key, value;
            try
            {
                key = row.ReadStringColumn(0).ExtractText();
                value = row.ReadStringColumn(1).ExtractText();
            }
            catch (Exception)
            {
                continue;
            }
            if (!key.StartsWith(keyPrefix, StringComparison.Ordinal) || value.Length == 0)
                continue;
            switch (key[keyPrefix.Length..])
            {
                case "TALK_CHOICES2": ChoiceHelper = value; break;
                case "QUESTION": Question = value; break;
                case "WARP_TALK1": WarpOpen = value; break;
                case "WARP_TALK2": WarpClosed = value; break;
            }
        }
    }

    /// <summary>最近的傳送 NPC（純值）。找不到回 false。</summary>
    public static bool TryFind(out ulong objectId, out Vector3 position, out float distance)
    {
        objectId = 0;
        position = default;
        distance = float.MaxValue;
        var self = Player.Object;
        if (self == null || npcDataIds.Count == 0)
            return false;
        var origin = self.Position;
        foreach (var obj in Svc.Objects)
        {
            if (obj == null || obj.ObjectKind != ObjectKind.EventNpc || !npcDataIds.Contains(obj.BaseId))
                continue;
            var d = Vector3.Distance(origin, obj.Position);
            if (d >= distance)
                continue;
            distance = d;
            objectId = obj.GameObjectId;
            position = obj.Position;
        }
        return objectId != 0;
    }

    /// <summary>照 id 當幀重找物件，交給 <paramref name="use"/> 立刻用掉；找不到回 false。</summary>
    public static bool WithObject(ulong objectId, Action<IGameObject> use)
    {
        if (objectId == 0)
            return false;
        foreach (var obj in Svc.Objects)
        {
            if (obj == null || obj.GameObjectId != objectId)
                continue;
            use(obj);
            return true;
        }
        return false;
    }

    /// <summary>遊戲自己的互動距離判定；<c>null</c>＝問不到（函式沒解析到或單例不在），呼叫端退回距離判斷。</summary>
    public static bool? InInteractRange(IGameObject target)
    {
        if (EventFramework.MemberFunctionPointers.CheckInteractRange == null || !Player.Available || Player.Object == null)
            return null;
        try
        {
            var framework = EventFramework.Instance();
            if (framework == null)
                return null;
            return framework->CheckInteractRange((GameObjectStruct*)Player.Object.Address, (GameObjectStruct*)target.Address, 1, false);
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>Talk 兩個文字節點的內容（當幀讀、節點為 null 就是空字串）。呼叫端先確認窗就緒且守衛沒擋。</summary>
    public static (string A, string B) ReadTalk(Talk talk)
    {
        var addon = talk.Addon;
        if (addon == null)
            return ("", "");
        return (NodeText(addon->AtkTextNode220), NodeText(addon->AtkTextNode228));

        static string NodeText(FFXIVClientStructs.FFXIV.Component.GUI.AtkTextNode* node)
            => node == null ? "" : GenericHelpers.ReadSeString(&node->NodeText).GetText();
    }

    /// <summary>Talk 文字分類：1＝窗開（WARP_TALK1）、2＝窗未開（WARP_TALK2）、0＝別的對話。</summary>
    public static int ClassifyTalk((string A, string B) t)
    {
        if (MechaJoinDecision.TextEquals(t.A, WarpClosed) || MechaJoinDecision.TextEquals(t.B, WarpClosed))
            return 2;
        if (MechaJoinDecision.TextEquals(t.A, WarpOpen) || MechaJoinDecision.TextEquals(t.B, WarpOpen))
            return 1;
        return 0;
    }
}
