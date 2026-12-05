using FFXIVClientStructs.FFXIV.Component.GUI;
using System.Collections.Generic;
using Callback = ECommons.Automation.Callback;

namespace ICE.Utilities.AddonMasters;

/// <summary>「任務需求」視窗按格子後跳出的道具選單（ContextIconMenu），只讀交出候選與選一項。</summary>
/// <remarks>
/// 📌 台服 7.3，離線讀執行檔 AgentNpcTrade 開選單函式：[4] 項數；第 i 項 [11+8i] 圖示、[12+8i]＝(背包種類&lt;&lt;16)|格，
/// 與選單送回 (0, i) 時代理取用的道具清單同一份、同順序。讀不到或項數超出 AtkValue 範圍就回空清單，由呼叫端放棄。
/// </remarks>
public unsafe class HandInMenu
{
    private const int IdxCount = 4;
    private const int IdxFirstEntry = 11;
    private const int EntryStride = 8;

    public HandInMenu(AtkUnitBase* addon) => Base = addon;

    public AtkUnitBase* Base { get; }

    private bool TryGetUInt(int index, out uint value)
    {
        value = 0;
        if (Base == null || Base->AtkValues == null || index < 0 || index >= Base->AtkValuesCount)
            return false;
        value = Base->AtkValues[index].UInt;
        return true;
    }

    /// <summary>每一項的 (圖示, 打包的背包種類與格)。</summary>
    public List<(uint Icon, uint Packed)> Entries
    {
        get
        {
            var list = new List<(uint, uint)>();
            if (!TryGetUInt(IdxCount, out var count) || count > 200)
                return list;
            for (var i = 0; i < count; i++)
            {
                var b = IdxFirstEntry + i * EntryStride;
                if (!TryGetUInt(b, out var icon) || !TryGetUInt(b + 1, out var packed))
                    return [];
                list.Add((icon, packed));
            }
            return list;
        }
    }

    /// <summary>選第 index 項；代理只讀前兩個值，後兩個照遊戲自己送的形狀補上。</summary>
    public void Select(int index, uint icon, uint packed) => Callback.Fire(Base, false, 0, index, icon, packed);
}
