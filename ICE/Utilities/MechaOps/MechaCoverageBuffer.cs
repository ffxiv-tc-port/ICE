using System.Collections.Generic;

namespace ICE.Utilities.MechaOps;

/// <summary>
/// 涵蓋統計（技能 id → 已涵蓋／打得到）的雙緩衝：寫入端每幀拿「目前沒發布的那一份」清空重填，填完才發布。
/// 契約：寫入與讀取都在主執行緒（<c>UiBuilder.Draw</c>）；讀者在單次呼叫內用完、不存參照
/// （存了的話，下下幀會看到被清空重填的內容）。
/// 填到一半擲例外時不發布，讀者繼續看到上一份完整的表。
/// </summary>
internal sealed class MechaCoverageBuffer
{
    private static readonly Dictionary<uint, (int Covered, int InReach)> Empty = [];

    private readonly Dictionary<uint, (int Covered, int InReach)> a = [];
    private readonly Dictionary<uint, (int Covered, int InReach)> b = [];

    public IReadOnlyDictionary<uint, (int Covered, int InReach)> Published { get; private set; } = Empty;

    /// <summary>回傳清空的寫入緩衝；永遠不是目前發布的那一份。</summary>
    public Dictionary<uint, (int Covered, int InReach)> BeginWrite()
    {
        var back = ReferenceEquals(Published, a) ? b : a;
        back.Clear();
        return back;
    }

    public void Publish(Dictionary<uint, (int Covered, int InReach)> filled) => Published = filled;

    /// <summary>「這一幀沒有東西可算」：發布共用的空表（永遠不被寫入）。</summary>
    public void PublishEmpty() => Published = Empty;
}
