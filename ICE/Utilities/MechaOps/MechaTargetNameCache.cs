using System.Collections.Generic;

namespace ICE.Utilities.MechaOps;

/// <summary>
/// 目標名字的解析快取：物件 id、<c>BaseId</c>、原始名字位元組（到第一個 0 為止，
/// 正是 <c>SeString.Parse</c> 實際吃的範圍）三者都相同才沿用上次的結果。
/// 只比 id 不夠：物件表的格位會重用給別的物件。
/// 契約：只在框架執行緒使用；只存純值（id、位元組複本、字串），不存原生指標或物件包裝。
/// </summary>
internal sealed class MechaTargetNameCache
{
    private sealed class Entry
    {
        public uint BaseId;
        public byte[] Raw = new byte[64];
        public int RawLength;
        public string Name = string.Empty;
        public uint Stamp;
    }

    private readonly Dictionary<ulong, Entry> entries = [];
    private uint stamp;

    public int Count => entries.Count;

    public void BeginFrame() => stamp++;

    public bool TryGet(ulong objectId, uint baseId, ReadOnlySpan<byte> raw, out string name)
    {
        if (entries.TryGetValue(objectId, out var e)
            && e.BaseId == baseId
            && raw.SequenceEqual(e.Raw.AsSpan(0, e.RawLength)))
        {
            e.Stamp = stamp;
            name = e.Name;
            return true;
        }

        name = string.Empty;
        return false;
    }

    public void Store(ulong objectId, uint baseId, ReadOnlySpan<byte> raw, string name)
    {
        if (!entries.TryGetValue(objectId, out var e))
        {
            e = new Entry();
            entries[objectId] = e;
        }

        if (e.Raw.Length < raw.Length)
            e.Raw = new byte[raw.Length];
        raw.CopyTo(e.Raw);
        e.RawLength = raw.Length;
        e.BaseId = baseId;
        e.Name = name;
        e.Stamp = stamp;
    }

    /// <summary>清掉這一幀沒用到的項目。項目數沒明顯超過本幀用量時不掃，免得每幀走一遍字典。</summary>
    public void EndFrame(int usedThisFrame)
    {
        if (entries.Count <= usedThisFrame * 2 + 32)
            return;

        foreach (var (id, e) in entries)
        {
            if (e.Stamp != stamp)
                entries.Remove(id);
        }
    }

    public void Clear() => entries.Clear();
}
