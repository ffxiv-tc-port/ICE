using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Xml.Linq;
using System.Numerics; // Add this for Vector2 and Vector3
using System.Diagnostics.CodeAnalysis;

namespace ICE.Utilities;

internal static class NpcData // Renamed the class to avoid conflict
{
    public enum NpcType
    {
        Repair,
        Credit,
        Relic,
        Gamba
    }

    public class NPCInfo // Keep this class for the dictionary
    {
        public NpcType type { get; set; }
        public uint NpcId { get; set; }
        public uint[] AlternateNpcIds { get; set; } = [];
        public string Name { get; set; }
        public Vector2 BoxCorner1 { get; set; }
        public Vector2 BoxCorner2 { get; set; }
        public Vector3 NpcLocation { get; set; }
        public Vector3 Corner1 { get; set; }
        public Vector3 Corner2 { get; set; }
        public Vector3 Corner3 { get; set; }
        public Vector3 Corner4 { get; set; }
    }

    /// <summary>
    /// 取得某個月面區域裡指定用途的 NPC。查不到就回 false —— <b>不要直接索引 MoonNpcs</b>。
    /// </summary>
    /// <remarks>
    /// 🔴 <c>MoonNpcs</c> 只有兩個 key（1237 Sinus Ardorum／1291 Phaenna），而所有呼叫端
    /// 傳進來的都是 <c>Player.Territory</c> —— 也就是<b>會在任務排隊到一半突然改變</b>的值。
    /// </remarks>
    public static bool TryGetMoonNpc(uint zoneId, NpcType type, [MaybeNullWhen(false)] out NPCInfo npc)
    {
        npc = null;
        if (!MoonNpcs.TryGetValue(zoneId, out var list))
            return false;

        npc = list.FirstOrDefault(x => x.type == type);
        return npc != null;
    }

    /// <summary>
    /// 目前區域（<c>Player.Territory</c>）的這種 NPC；查不到就記一行 Information（同種每 5 秒最多一次）並回 false，
    /// 呼叫端走自己的中止出口。佇列排好之後玩家仍可能被傳送走（機甲行動抽中駕駛員），所以每一步都要重查。
    /// </summary>
    public static bool TryGetHereOrLog(NpcType type, [MaybeNullWhen(false)] out NPCInfo npc)
    {
        var zoneId = ECommons.GameHelpers.Player.Territory;
        if (TryGetMoonNpc(zoneId, type, out npc))
            return true;
        if (EzThrottler.Throttle($"ICE: moon npc missing {type}", 5000))
            Cosmic_Helper.IceLogging.Info($"目前區域 {zoneId} 沒有登記{MissingLabel(type)} NPC 的資料（可能已經被傳送離開月面），中止這一步。", "[ICE]");
        return false;
    }

    private static string MissingLabel(NpcType type) => type switch
    {
        NpcType.Repair => "修理",
        NpcType.Credit => "兌換",
        NpcType.Relic => "研究員",
        NpcType.Gamba => "轉盤",
        _ => type.ToString(),
    };

    public static Dictionary<uint, List<NPCInfo>> MoonNpcs = new() // Use NPCInfo instead of NpcInfo
    {
        [CosmicZones.SinusArdorum] = new List<NPCInfo>
        {
            new NPCInfo // Repair | Gil Gear Vendor
            {
                type = NpcType.Repair,
                NpcId = 1052610,
                AlternateNpcIds = [1052589, 1052601, 1052609],
                Name = "Godgyth",
                NpcLocation = new Vector3(19.46f, 1.69f, 18.11f),
                Corner1 = new Vector3(18.50f, 1.69f, 15.25f),
                Corner2 = new Vector3(15.05f, 1.69f, 18.70f),
                Corner3 = new Vector3(14.52f, 1.69f, 17.49f),
                Corner4 = new Vector3(17.97f, 1.69f, 14.20f),
            },
            new NPCInfo // Credit Exchange Vendor
            {
                type = NpcType.Credit,
                NpcId = 1052608,
                AlternateNpcIds = [1052588, 1052600, 1052607],
                Name = "Mesouaidonque",
                NpcLocation = new Vector3(18.23f, 1.69f, 19.42f),
                Corner1 = new Vector3(17.80f, 1.69f, 15.94f),
                Corner2 = new Vector3(15.13f, 1.69f, 18.62f),
                Corner3 = new Vector3(14.78f, 1.69f, 17.21f),
                Corner4 = new Vector3(17.40f, 1.69f, 15.17f),
            },
            new NPCInfo // Relic NPC
            {
                type = NpcType.Relic,
                NpcId = 1052605,
                AlternateNpcIds = [1052583, 1052586, 1052598],
                Name = "Researchingway",
                NpcLocation = new Vector3(-18.91f, 2.15f, 18.84f),
                Corner1 = new Vector3(-14.67f, 1.69f, 19.09f),
                Corner2 = new Vector3(-18.64f, 1.69f, 15.11f),
                Corner3 = new Vector3(-16.89f, 1.69f, 14.18f),
                Corner4 = new Vector3(-13.74f, 1.69f, 17.70f),
            },
            new NPCInfo // Cosmic Fortune aka Gamba Wheel
            {
                type = NpcType.Gamba,
                NpcId = 1052612,
                AlternateNpcIds = [1052590, 1052602, 1052611],
                Name = "Orbitingway",
                NpcLocation = new Vector3(18.84f, 2.24f, -18.91f),
                Corner1 = new Vector3(14.97f, 1.69f, -18.79f),
                Corner2 = new Vector3(18.74f, 1.69f, -15.02f),
                Corner3 = new Vector3(17.23f, 1.69f, -14.45f),
                Corner4 = new Vector3(13.96f, 1.69f, -17.90f),
            }
        },
        // 法恩娜的 NPC 在 ENpcResident 沒有依建設階段換 DataId 的同名分身（[1237] 有），所以不帶 AlternateNpcIds；
        // ⚠️ 之後改版若加了分身，症狀是到了據點找不到 NPC（log 會列出設定的 DataId）。
        [CosmicZones.Phaenna] = new List<NPCInfo>
        {
            new NPCInfo()
            {
                type = NpcType.Repair,
                NpcId = 1052641,
                Name = "Godgyth",
                NpcLocation = new Vector3(359.52f, 52.75f, -401.72f),
                Corner1 = new Vector3(359.40f, 52.69f, -405.65f),
                Corner2 = new Vector3(354.36f, 52.69f, -400.62f),
                Corner3 = new Vector3(352.80f, 52.61f, -402.19f),
                Corner4 = new Vector3(357.93f, 52.64f, -406.99f),
            },
            new NPCInfo // Credit Exchange Vendor
            {
                type = NpcType.Credit,
                NpcId = 1052640,
                Name = "Mesouaidonque",
                NpcLocation = new Vector3(358.33f, 52.75f, -400.44f),
                Corner1 = new Vector3(359.40f, 52.69f, -405.65f),
                Corner2 = new Vector3(354.36f, 52.69f, -400.62f),
                Corner3 = new Vector3(352.80f, 52.61f, -402.19f),
                Corner4 = new Vector3(357.93f, 52.64f, -406.99f),
            },
            new NPCInfo // Relic NPC
            {
                type = NpcType.Relic,
                NpcId = 1052629,
                Name = "Researchingway",
                NpcLocation = new Vector3(321.22f, 53.19f, -401.24f),
                Corner1 = new Vector3(325.77f, 52.69f, -400.47f),
                Corner2 = new Vector3(320.52f, 52.69f, -405.73f),
                Corner3 = new Vector3(322.31f, 52.69f, -406.82f),
                Corner4 = new Vector3(326.88f, 52.69f, -402.41f),
            },
            new NPCInfo // Cosmic Fortune aka Gamba Wheel
            {
                type = NpcType.Gamba,
                NpcId = 1052642,
                Name = "Orbitingway",
                NpcLocation = new Vector3(358.82f, 53.19f, -438.86f),
                Corner1 = new Vector3(354.66f, 52.69f, -439.08f),
                Corner2 = new Vector3(358.74f, 52.69f, -435.01f),
                Corner3 = new Vector3(357.67f, 52.69f, -433.95f),
                Corner4 = new Vector3(353.90f, 52.69f, -437.59f),
            }
        },
    };
}
