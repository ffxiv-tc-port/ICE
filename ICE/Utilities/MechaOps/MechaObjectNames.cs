using Dalamud.Game.ClientState.Objects.Enums;
using ICE.Utilities.Cosmic_Helper;
using Lumina.Excel.Sheets;
using System.Collections.Generic;

namespace ICE.Utilities.MechaOps;

/// <summary>
/// 機甲行動裡「這個物件到底叫什麼、算不算任務目標」的**資料表**後備。
/// 🔴 <b>自我驗證</b>：白名單讀的是 <c>WKSMechaEventObject.Unknown1</c>——那個欄位的語意是
/// 我們自己推出來的，不是官方文件。所以每一個值都要通過「落在 EObj 的 id 區間」＋
/// 「<c>EObjName</c> 真的有這一列」兩關才收下。推論若是錯的，結果是<b>白名單空掉</b>
/// （＝退回純執行期配對，也就是這個檔案出現以前的行為），不會冒出一堆錯的目標。
/// </summary>
internal static class MechaObjectNames
{
    /// <summary>EObj／EObjName 的列 id 區間（台服的 EObjName 是 2000000..2014999）。</summary>
    private const uint EObjIdMin = 2_000_000;
    private const uint EObjIdMax = 2_099_999;

    /// <summary>BaseId → 資料表名字。空字串＝查過了，資料表就是沒給名字（不要再查一次）。</summary>
    private static readonly Dictionary<uint, string> sheetNames = [];

    private static HashSet<uint>? knownEventObjectIds;
    private static Dictionary<uint, uint>? layoutToBaseId;

    /// <summary>
    /// <c>WKSMechaEventObject</c> 的列 id → (物件 <c>DataId</c>, 物件種類欄 <c>Unknown3</c>)。
    /// 這是 <see cref="WKSMechaEventObjectGroup"/> 的解參考表：群組表的值是**這張表的列號**，
    /// 不是 DataId，所以要先有這一份才查得動群組。
    /// </summary>
    private static Dictionary<uint, (uint BaseId, uint Type, uint Layout, uint Kind2)>? objectRows;

    /// <summary>共用的空集合。資料表還沒準備好時回這一份，**不快取**，下一幀會再試。</summary>
    private static readonly HashSet<uint> EmptyIds = [];

    private static readonly Dictionary<uint, uint> EmptyMap = [];

    /// <summary>
    /// <c>BaseId</c>（＝<c>IGameObject.BaseId</c>，EventObj 的話就是 EObj 的列 id）→ 物件名。
    /// 拿不到（不在 EObj 區間、沒有這一列、或名字是空的）一律回 <c>null</c>，
    /// 由呼叫端決定要畫什麼後備標籤。
    /// </summary>
    public static string? FromSheet(uint baseId)
    {
        if (baseId < EObjIdMin || baseId > EObjIdMax)
            return null;

        if (sheetNames.TryGetValue(baseId, out var cached))
            return cached.Length == 0 ? null : cached;

        var text = string.Empty;
        try
        {
            var row = Svc.Data.GetExcelSheet<EObjName>()?.GetRowOrDefault(baseId);
            if (row != null)
            {
                // 任務／物件名開頭可能夾私用區圖示字元，ImGui 畫不出來（見 GameTextUtil）。
                text = GameTextUtil.StripGameIcons(row.Value.Singular.ExtractText());
            }
        }
        catch (Exception ex)
        {
            if (EzThrottler.Throttle("MechaObjectNameSheetFailed", 60_000))
                IceLogging.Info($"讀 EObjName 失敗，物件名改用後備標籤：{ex.Message}", "[MechaOps]");
            return null;   // 這次不快取，下次還可以再試
        }

        sheetNames[baseId] = text;
        return text.Length == 0 ? null : text;
    }

    /// <summary>
    /// 機甲事件會用到的物件 <c>DataId</c> 白名單。
    /// 🔑 用途是**過濾**，不是識別：清單裡的東西即使沒有名字、也不可選取，
    /// 仍然要當成「疑似任務目標」列出來；反過來不在清單裡的無名場景裝飾才是雜訊。
    /// 讀不到就是空集合＝這條線索不生效，過濾完全退回原本的行為。
    /// </summary>
    public static IReadOnlySet<uint> KnownEventObjectIds
    {
        get
        {
            EnsureBuilt();
            return knownEventObjectIds ?? EmptyIds;
        }
    }

    /// <summary>
    /// 這個 <c>BaseId</c> 是不是「機甲事件會用到的物件」——<b>不分身份、不分是哪一場事件</b>。
    /// 🔑 <b>用途只有一個：當雜訊過濾的豁免</b>。它回答的是「這東西屬不屬於機甲事件這個家族」，
    /// 不是「這東西是不是你該打的目標」（後者請用
    /// <see cref="ObjectIdsForRole"/> 或 <c>MechaObjectiveTracker.IsObjectiveBaseId</c>）。
    /// </summary>
    public static bool IsKnownEventObjectId(uint baseId)
        => baseId != 0 && KnownEventObjectIds.Contains(baseId);

    /// <summary>
    /// 從實體的 <see cref="ObjectKind"/> 推它屬於哪一種身份的目標。
    /// ⚠️ <b>只對機甲事件家族的 <c>DataId</c> 有意義</b>——呼叫端必須先過
    /// <see cref="IsKnownEventObjectId"/>，否則場景裡一堆 EventObj 都會被判成駕駛員目標。
    /// 🔑 規律是<b>執行期生成的 per-player 目標會是 <c>CardStand</c>，靜態佈置的巨型目標是
    /// <c>EventObj</c></b>，跟 <c>WKSMechaEventObject.Unknown3</c> 的 4／3 完全對得起來。
    /// </summary>
    public static MechaRole RoleByObjectKind(ObjectKind kind) => kind switch
    {
        ObjectKind.CardStand => MechaRole.GroundSupport,
        ObjectKind.EventObj => MechaRole.Pilot,
        _ => MechaRole.Unknown,
    };

    // ---- 身份相關 ----

    /// <summary>上一次做身份分類時用的事件列 id。換事件就要重算。</summary>
    private static uint roleSplitRowId;
    private static HashSet<uint>? groundSupportIds;
    private static HashSet<uint>? pilotIds;

    /// <summary>
    /// 這一場事件的 <c>DataId</c> → <b>歸屬</b>（顯示層身份分流用）。
    /// ⚠️ 表裡只會有 <c>Pilot</c>／<c>GroundSupport</c>／<c>Shared</c> 三種值；
    /// 查不到就是 <c>Unknown</c>（＝不分流）。
    /// </summary>
    private static Dictionary<uint, MechaTargetOwner>? objectOwners;

    /// <summary>
    /// 這個身份**該看到**的機甲事件物件 <c>DataId</c>。
    /// ⚠️ 菌床場<b>協助員</b>的目標是 <b>2014723</b>，
    /// 不是 2014722（後者是駕駛員的巨型目標）。
    /// ⚠️ <see cref="MechaRole.Unknown"/> 一律回空集合——判不出身份時只信遊戲自己的標記。
    /// </summary>
    public static IReadOnlySet<uint> ObjectIdsForRole(uint dataRowId, MechaRole role)
    {
        if (role == MechaRole.Unknown)
            return EmptyIds;

        EnsureRoleSplit(dataRowId);

        if (role == MechaRole.GroundSupport)
            return groundSupportIds ?? EmptyIds;

        // 駕駛員：自己的目標 ＋ 協助員也看得到的共用物件（野外探測器之類）。
        // 多畫一個探測器不會造成「打錯批」，所以這一邊不必收緊。
        return pilotIds ?? EmptyIds;
    }

    /// <summary>診斷用：這一場事件分到這個身份那一邊的有幾個。</summary>
    public static int RoleIdCount(uint dataRowId, MechaRole role)
    {
        if (role == MechaRole.Unknown)
            return 0;
        EnsureRoleSplit(dataRowId);
        return (role == MechaRole.GroundSupport ? groundSupportIds?.Count : pilotIds?.Count) ?? 0;
    }

    /// <summary>診斷用：這一輪的身份分類是怎麼算出來的（群組表 or 後備）。</summary>
    public static string RoleSplitSource { get; private set; } = "未建立";

    /// <summary>
    /// 這個 <c>DataId</c> 依<b>群組表</b>算出來的歸屬。查不到（沒進這一場的群組、
    /// 或群組表根本不可用）一律回 <see cref="MechaTargetOwner.Unknown"/>，
    /// 由呼叫端決定要不要再問別的線索——見 <c>MechaObjectiveTracker.OwnerOf</c>。
    /// 🔑 <b>歸屬要兩個互相獨立的軸都同意才算數</b>：
    /// ①這個 <c>DataId</c> 出現在哪一個身份的群組（<c>Unknown18</c> vs <c>Unknown19/20</c>）；
    /// ②物件種類欄（<c>WKSMechaEventObject.Unknown3</c>：3＝駕駛員巨型、4＝協助員小型）。
    /// </summary>
    public static MechaTargetOwner OwnerFromGroups(uint dataRowId, uint baseId)
    {
        if (baseId == 0)
            return MechaTargetOwner.Unknown;

        EnsureRoleSplit(dataRowId);

        return objectOwners != null && objectOwners.TryGetValue(baseId, out var owner)
            ? owner
            : MechaTargetOwner.Unknown;
    }

    /// <summary>
    /// 診斷用：這一場事件的歸屬表長什麼樣（例如 <c>2014717=共用,2014720=駕駛員,2014721=協助員</c>）。
    /// 📌 這一行是「身份分流有沒有生效」唯一問得出答案的地方——空的代表整個分流不生效
    /// （＝全部照舊顯示），跟「分流生效但沒東西被擋」不是同一件事。
    /// </summary>
    public static string DescribeOwners(uint dataRowId)
    {
        EnsureRoleSplit(dataRowId);

        if (objectOwners == null || objectOwners.Count == 0)
            return "（空的＝這一場沒有歸屬資料，身份分流不生效）";

        return string.Join(", ", objectOwners.OrderBy(kv => kv.Key).Select(kv => $"{kv.Key}={OwnerText(kv.Value)}"));
    }

    /// <summary>這一場的歸屬是不是由群組表建出來的（false＝群組表不可用，走後備）。</summary>
    public static bool HasGroupOwnership(uint dataRowId)
    {
        EnsureRoleSplit(dataRowId);
        return objectOwners is { Count: > 0 };
    }

    /// <summary>歸屬的顯示字樣。⚠️ 面向使用者的診斷用繁中，不要直接印列舉名。</summary>
    public static string OwnerText(MechaTargetOwner owner) => owner switch
    {
        MechaTargetOwner.Pilot => "駕駛員",
        MechaTargetOwner.GroundSupport => "協助員",
        MechaTargetOwner.Shared => "共用",
        _ => "判不出來",
    };

    private static void EnsureRoleSplit(uint dataRowId)
    {
        if (groundSupportIds != null && roleSplitRowId == dataRowId)
            return;

        EnsureBuilt();
        var all = knownEventObjectIds;
        if (all == null)
            return;   // 白名單本身還沒建起來；不要把空結果快取住，下次再試

        HashSet<uint> support;
        HashSet<uint> pilot;
        string source;

        if (TryBuildRoleSplitFromGroups(dataRowId, out var groupSupport, out var groupPilot, out var groupOwners))
        {
            support = groupSupport;
            pilot = groupPilot;
            objectOwners = groupOwners;
            source = "群組表";

            // 🔑 <b>這一場事件的群組沒提到的 DataId 一律「兩種身份都顯示」</b>。
            //    可能來源：別場事件的物件、或群組表沒收進去的新東西。
            //    兩個方向的失敗代價不對等——多顯示一個圈只是雜訊，
            //    少顯示的那個可能正是使用者要打的目標，
            //    所以未知一律倒向「都顯示」，不猜邊。
            foreach (var id in all)
            {
                if (support.Contains(id) || pilot.Contains(id))
                    continue;
                support.Add(id);
                pilot.Add(id);
            }
        }
        else
        {
            // 後備：群組表讀不到或形狀不對（例如日後改版）。
            // 🔑 這裡刻意<b>不</b>退回舊的「比名字」做法——那個做法對無名目標必定落空，
            //    而落空的方向是「協助員少看到自己的目標」。改成整份都給兩邊：
            //    退化行為變成「多顯示」而不是「漏顯示」，跟上面未知 DataId 的處置同一個原則。
            support = [.. all];
            pilot = [.. all];

            // 🔴 歸屬表也一起清空——群組表是**唯一**的歸屬來源，它不可用時就是
            //    「一個都判不出歸屬」，於是顯示層的身份分流整個不生效（全部照舊顯示）。
            //    ⚠️ 這裡絕不可以拿上面那份「兩邊都給」的白名單去反推歸屬：
            //    那份的設計方向是寧多勿漏，反推出來的歸屬會是錯的，而且錯的方向是藏東西。
            objectOwners = [];
            source = "後備（群組表不可用，兩身份共用完整白名單）";
        }

        // 駕駛員仍然看得到協助員那一批（野外探測器是共用的）。
        // 多畫一個探測器不會造成「打錯批」，所以這一邊不必收緊。
        pilot.UnionWith(support);

        groundSupportIds = support;
        pilotIds = pilot;
        roleSplitRowId = dataRowId;
        RoleSplitSource = source;
    }

    /// <summary>
    /// 依 <c>WKSMechaEventData</c> 的三個群組欄把這一場事件的物件分給兩種身份。
    /// 任何一關沒過就整份放棄、回 <c>false</c>，由呼叫端走後備。
    /// 也就是說推論若是錯的，結果是「退回兩邊都顯示」，<b>不會</b>把某一邊的目標藏起來。
    /// </summary>
    /// <param name="owners">
    /// ⚠️ 回 <c>false</c> 時這一份是半成品，呼叫端<b>不得</b>使用。
    /// </param>
    private static bool TryBuildRoleSplitFromGroups(
        uint dataRowId,
        out HashSet<uint> support,
        out HashSet<uint> pilot,
        out Dictionary<uint, MechaTargetOwner> owners)
    {
        support = [];
        pilot = [];
        owners = [];

        if (dataRowId == 0 || objectRows == null)
            return false;

        try
        {
            var eventRow = Svc.Data.GetExcelSheet<WKSMechaEventData>()?.GetRowOrDefault(dataRowId);
            if (eventRow == null)
                return false;

            var groupSheet = Svc.Data.GetSubrowExcelSheet<WKSMechaEventObjectGroup>();
            if (groupSheet == null)
                return false;

            var supportGroup = (uint)eventRow.Value.Unknown18;
            var pilotGroupA = (uint)eventRow.Value.Unknown19;
            var pilotGroupB = (uint)eventRow.Value.Unknown20;

            // 種類欄的守衛。
            var supportTypes = new HashSet<uint>();
            var pilotTypes = new HashSet<uint>();

            CollectGroup(groupSheet, supportGroup, support, supportTypes, MechaRole.GroundSupport, owners);
            CollectGroup(groupSheet, pilotGroupA, pilot, pilotTypes, MechaRole.Pilot, owners);
            CollectGroup(groupSheet, pilotGroupB, pilot, pilotTypes, MechaRole.Pilot, owners);

            if (support.Count == 0)
                return false;
            if (supportTypes.Contains(PilotObjectType))
                return false;
            if (pilotTypes.Contains(GroundSupportObjectType))
                return false;

            return true;
        }
        catch (Exception ex)
        {
            if (EzThrottler.Throttle("MechaRoleSplitGroupFailed", 60_000))
                IceLogging.Info($"讀機甲事件物件群組失敗，身份分類改走後備：{ex.Message}", "[MechaOps]");
            return false;
        }
    }

    /// <summary><c>WKSMechaEventObject.Unknown3</c>：駕駛員的巨型目標。</summary>
    private const uint PilotObjectType = 3;

    /// <summary><c>WKSMechaEventObject.Unknown3</c>：協助員的小型目標（執行期 per-player 生成）。</summary>
    private const uint GroundSupportObjectType = 4;

    /// <summary>
    /// 把一個群組展開成 <c>DataId</c> 集合。
    /// ⚠️ 群組表的值是 <c>WKSMechaEventObject</c> 的<b>列號</b>，不是 <c>DataId</c>——
    /// 直接當 DataId 用會查無此物件而且不報錯。
    /// </summary>
    private static void CollectGroup(
        Lumina.Excel.SubrowExcelSheet<WKSMechaEventObjectGroup> groupSheet,
        uint groupId,
        HashSet<uint> into,
        HashSet<uint> types,
        MechaRole groupRole,
        Dictionary<uint, MechaTargetOwner> owners)
    {
        if (groupId == 0 || objectRows == null)
            return;

        var subrows = groupSheet.GetRowOrDefault(groupId);
        if (subrows == null)
            return;

        foreach (var sub in subrows.Value)
        {
            var objectRowId = (uint)sub.Unknown0;
            if (objectRowId == 0)
                continue;
            if (!objectRows.TryGetValue(objectRowId, out var entry))
                continue;   // 那一列沒通過 EnsureBuilt 的自我驗證，跳過

            into.Add(entry.BaseId);
            types.Add(entry.Type);
            RecordOwner(owners, entry.BaseId, groupRole, entry.Type);
        }
    }

    /// <summary>
    /// 把一筆物件列的歸屬記進表裡。**兩個互相獨立的軸都同意才歸給某一個身份**，
    /// 否則一律退成 <see cref="MechaTargetOwner.Shared"/>（顯示層看到 Shared 就照舊顯示）。
    /// ⚠️ 同一個 <c>DataId</c> 若在兩個身份的群組裡都出現（資料改版或我們欄位推錯），
    /// 結論同樣退成 <c>Shared</c>：分不出來就不要擋。
    /// </summary>
    private static void RecordOwner(
        Dictionary<uint, MechaTargetOwner> owners,
        uint baseId,
        MechaRole groupRole,
        uint type)
    {
        var byType = type switch
        {
            PilotObjectType => MechaTargetOwner.Pilot,
            GroundSupportObjectType => MechaTargetOwner.GroundSupport,
            _ => MechaTargetOwner.Shared,      // 台服目前只有 7＝野外探測器
        };

        var byGroup = groupRole == MechaRole.Pilot
            ? MechaTargetOwner.Pilot
            : MechaTargetOwner.GroundSupport;

        // 兩軸一致才歸給那個身份；不一致（含種類欄是「共用」的 7）就是 Shared。
        var owner = byType == byGroup ? byType : MechaTargetOwner.Shared;

        if (owners.TryGetValue(baseId, out var prev) && prev != owner)
            owner = MechaTargetOwner.Shared;

        owners[baseId] = owner;
    }

    /// <summary>
    /// 這一場事件對**這個身份**的指示文字。
    /// 🔑 兩欄的歸屬不是猜的：欄 Unknown2 每一列都以「駕駛…」開頭，而欄 Unknown3 點名的
    /// 宇宙鑽頭／宇宙火焰噴射器正好就是 <c>MechaActionShapes</c> 裡
    /// 標記為「協助員」的 42150／42258 兩個技能。
    /// </summary>
    public static string? EventObjectiveText(uint dataRowId, MechaRole role)
    {
        if (dataRowId == 0 || role == MechaRole.Unknown)
            return null;

        try
        {
            var row = Svc.Data.GetExcelSheet<WKSMechaEventData>()?.GetRowOrDefault(dataRowId);
            if (row == null)
                return null;

            var raw = role == MechaRole.GroundSupport ? row.Value.Unknown3 : row.Value.Unknown2;
            var text = GameTextUtil.StripGameIcons(raw.ExtractText());
            return text.Length == 0 ? null : text;
        }
        catch (Exception ex)
        {
            if (EzThrottler.Throttle("MechaObjectiveTextFailed", 60_000))
                IceLogging.Info($"讀 WKSMechaEventData 的指示文字失敗，這一段不顯示：{ex.Message}", "[MechaOps]");
            return null;
        }
    }

    private static uint axisRowId;
    private static HashSet<uint>? axisPersonalIds;
    private static string axisDescription = "";

    /// <summary>
    /// 這一場事件裡「物件列軸」判為協助員個人目標的 <c>DataId</c>：只出現在協助員群組，
    /// 且每一筆物件列都是 layout=0、Unknown2=3、種類欄 4。資料表讀不到回空集合（＝不打）。
    /// </summary>
    public static IReadOnlySet<uint> PersonalAxisIds(uint dataRowId)
    {
        EnsureAxis(dataRowId);
        return axisRowId == dataRowId ? axisPersonalIds ?? EmptyIds : EmptyIds;
    }

    /// <summary>診斷用：這一場每個 <c>DataId</c> 的物件列摘要（群組、layout、Unknown2、種類欄、物件列軸結論）。</summary>
    public static string DescribeObjectRows(uint dataRowId)
    {
        EnsureAxis(dataRowId);
        return axisRowId == dataRowId && axisPersonalIds != null ? axisDescription : "?";
    }

    private static void EnsureAxis(uint dataRowId)
    {
        if (axisPersonalIds != null && axisRowId == dataRowId)
            return;
        if (dataRowId == 0)
            return;

        EnsureBuilt();
        if (objectRows == null)
            return;   // 資料表還沒好：不快取，下次再試

        var agg = new SortedDictionary<uint, AxisAgg>();
        try
        {
            var eventRow = Svc.Data.GetExcelSheet<WKSMechaEventData>()?.GetRowOrDefault(dataRowId);
            var groupSheet = Svc.Data.GetSubrowExcelSheet<WKSMechaEventObjectGroup>();
            if (eventRow == null || groupSheet == null)
                return;

            Collect((uint)eventRow.Value.Unknown18, support: true);
            Collect((uint)eventRow.Value.Unknown19, support: false);
            Collect((uint)eventRow.Value.Unknown20, support: false);

            void Collect(uint groupId, bool support)
            {
                if (groupId == 0 || groupSheet.GetRowOrDefault(groupId) is not { } subrows)
                    return;
                foreach (var sub in subrows)
                {
                    if (!objectRows.TryGetValue((uint)sub.Unknown0, out var e))
                        continue;
                    if (!agg.TryGetValue(e.BaseId, out var a))
                        agg[e.BaseId] = a = new AxisAgg();
                    a.Support |= support;
                    a.Pilot |= !support;
                    a.Rows++;
                    if (e.Layout != 0)
                        a.NonZeroLayouts++;
                    a.Kind2.Add(e.Kind2);
                    a.Types.Add(e.Type);
                }
            }
        }
        catch (Exception ex)
        {
            if (EzThrottler.Throttle("MechaPersonalAxisFailed", 60_000))
                IceLogging.Info($"讀機甲事件物件列失敗，自動施放這一場判不出個人目標（不會施放）：{ex.Message}", "[MechaOps]");
            return;
        }

        var ids = new HashSet<uint>();
        var parts = new List<string>();
        foreach (var (baseId, a) in agg)
        {
            var personal = a.Support && !a.Pilot && a.NonZeroLayouts == 0
                && a.Kind2.Count == 1 && a.Kind2.Contains(PersonalKind2)
                && a.Types.Count == 1 && a.Types.Contains(GroundSupportObjectType);
            if (personal)
                ids.Add(baseId);
            parts.Add($"{baseId}[grp={(a.Support ? a.Pilot ? "both" : "support" : "pilot")},rows={a.Rows}"
                + $",layoutNonZero={a.NonZeroLayouts},u2={string.Join("/", a.Kind2.Order())}"
                + $",type={string.Join("/", a.Types.Order())},axis={(personal ? "personal" : "-")}]");
        }

        axisRowId = dataRowId;
        axisPersonalIds = ids;
        axisDescription = parts.Count == 0 ? "（這一場的群組表沒有物件列）" : string.Join(",", parts);
    }

    /// <summary><c>WKSMechaEventObject.Unknown2</c>：協助員個人目標列的值（7.2／7.3 四個個人目標都是 3）。</summary>
    private const uint PersonalKind2 = 3;

    private sealed class AxisAgg
    {
        public bool Support;
        public bool Pilot;
        public int Rows;
        public int NonZeroLayouts;
        public readonly HashSet<uint> Kind2 = [];
        public readonly HashSet<uint> Types = [];
    }

    /// <summary>
    /// 佈局實例 id → 物件 <c>DataId</c>。
    /// ⚠️ <b>只給診斷用，不參與任何顯示判斷</b>：這裡假設
    /// <c>WKSMechaEventMapMarker.LayoutId</c>（marker +0xB8）與
    /// <c>WKSMechaEventObject</c> 第 0 欄是同一套編號——兩邊的數值範圍吻合
    /// （皆為 1.09e7~1.18e7），但沒有離線證明。假設不成立時診斷那一行會查不到值，
    /// 顯示與過濾完全不受影響。
    /// </summary>
    public static IReadOnlyDictionary<uint, uint> LayoutToBaseId
    {
        get
        {
            EnsureBuilt();
            return layoutToBaseId ?? EmptyMap;
        }
    }

    /// <summary>上一次嘗試建表的時刻。⚠️ 沒有它的話，資料表還沒好時會**每個物件每幀**重試一次。</summary>
    private static long lastBuildAttemptTick;

    private static void EnsureBuilt()
    {
        if (knownEventObjectIds != null)
            return;

        // 建不起來時最多 5 秒重試一次（呼叫端在每幀的物件迴圈裡）。
        var now = Environment.TickCount64;
        if (lastBuildAttemptTick != 0 && now - lastBuildAttemptTick < 5_000)
            return;
        lastBuildAttemptTick = now;

        HashSet<uint> ids;
        Dictionary<uint, uint> map;
        Dictionary<uint, (uint BaseId, uint Type, uint Layout, uint Kind2)> rowsById;

        try
        {
            var sheet = Svc.Data.GetExcelSheet<WKSMechaEventObject>();
            var nameSheet = Svc.Data.GetExcelSheet<EObjName>();
            if (sheet == null || nameSheet == null)
                return;   // 資料還沒好，不快取，下次再來

            ids = [];
            map = [];
            rowsById = [];

            foreach (var row in sheet)
            {
                var raw = row.Unknown1;
                if (raw <= 0)
                    continue;

                var baseId = (uint)raw;

                // 🔑 自我驗證的兩關。沒過就當這一欄不是我們以為的東西，直接跳過。
                if (baseId < EObjIdMin || baseId > EObjIdMax)
                    continue;
                if (nameSheet.GetRowOrDefault(baseId) == null)
                    continue;

                // 🔑 沒有佈局實例 id 的列也要收進白名單：「沒有佈局實例 id」的語意是「執行期動態生成」而不是「佔位」——
                //    協助員的小型目標是 per-player 生成的，本來就不可能有靜態佈局實例 id。
                //    被排除在白名單外的話它拿不到 <c>Likely</c> 分級，會掉進 <c>MechaOpsMonitor.IsKnownNoise</c>（無名＋不可選取）被靜默濾掉。
                //    所以那一欄只能拿來建佈局對照，<b>不能拿來當「這個 DataId 算不算目標」的判準</b>。
                ids.Add(baseId);
                rowsById[row.RowId] = (baseId, (uint)row.Unknown3, row.Unknown0, (uint)row.Unknown2);

                // 佈局對照仍然只收得到實例 id 的那些（純診斷用，見 LayoutToBaseId）。
                var layoutId = row.Unknown0;
                if (layoutId != 0)
                    map[layoutId] = baseId;
            }
        }
        catch (Exception ex)
        {
            if (EzThrottler.Throttle("MechaObjectWhitelistFailed", 60_000))
                IceLogging.Info($"讀 WKSMechaEventObject 失敗，機甲物件白名單這一輪不生效：{ex.Message}", "[MechaOps]");
            return;
        }

        knownEventObjectIds = ids;
        layoutToBaseId = map;
        objectRows = rowsById;

        // 📌 要使用者回報的診斷：這一行正是
        //    「白名單有沒有生效」唯一問得出答案的地方（空的＝欄位推論不成立）。
        IceLogging.Info(
            $"機甲事件物件白名單：{ids.Count} 個 DataId"
            + (ids.Count == 0
                ? "（空的＝WKSMechaEventObject 的欄位語意跟預期不同，過濾退回純執行期配對）"
                : "：" + string.Join(", ", ids.OrderBy(x => x).Select(id => $"{id}({FromSheet(id) ?? "無名"})")))
            + $"；佈局對照 {map.Count} 筆；物件列 {rowsById.Count} 筆（身份分群用）",
            "[MechaOps]");
    }

    /// <summary>
    /// 目前這場機甲事件的名稱（例如「有害菌床驅除指令」）。取不到回 <c>null</c>。
    /// </summary>
    /// <param name="dataRowId">
    /// ⚠️ 「這個欄位是 <c>WKSMechaEventData</c> 的列 id」沿用 CS 的欄位命名，台服沒有另外證明；
    /// 錯的話這裡不是查無此列（回 null＝不顯示）就是顯示另一場事件的名字，兩種都只是顯示問題。
    /// </param>
    public static string? EventName(uint dataRowId)
    {
        if (dataRowId == 0)
            return null;

        try
        {
            var row = Svc.Data.GetExcelSheet<WKSMechaEventData>()?.GetRowOrDefault(dataRowId);
            if (row == null)
                return null;

            var text = GameTextUtil.StripGameIcons(row.Value.Unknown0.ExtractText());
            return text.Length == 0 ? null : text;
        }
        catch (Exception ex)
        {
            if (EzThrottler.Throttle("MechaEventNameFailed", 60_000))
                IceLogging.Info($"讀 WKSMechaEventData 失敗，事件名不顯示：{ex.Message}", "[MechaOps]");
            return null;
        }
    }
}
