using FFXIVClientStructs.FFXIV.Component.GUI;

namespace ICE.Utilities.AddonMasters;

/// <summary>自寫 addon master（商店、兌換、交出選單）共用的 AtkValue 讀取。</summary>
internal static unsafe class AtkValueRead
{
    /// <summary>有邊界檢查：addon 或值陣列為空、索引超出 AtkValuesCount 一律回 false，呼叫端自己決定退化行為。</summary>
    internal static bool TryGetUInt(AtkUnitBase* addon, int index, out uint value)
    {
        value = 0;
        if (addon == null || addon->AtkValues == null || index < 0 || index >= addon->AtkValuesCount)
            return false;
        value = addon->AtkValues[index].UInt;
        return true;
    }
}
