using ECommons.EzIpcManager;
using System.Collections.Generic;

namespace ICE.IPC;

#nullable disable

/// <summary>AutoRetainer 的「跑一輪就回來」（<c>AutoRetainer.RoundTrip.*</c>）與各角色探險時間（<c>AutoRetainer.GetCharacterTimersV1</c>）。</summary>
/// <remarks>
/// 契約：簽章逐字照 AutoRetainer 提供端（<c>IPC_RoundTrip</c>、<c>CharacterTimers</c>）；元素名不影響型別，形狀不能就地改。
/// <c>SafeWrapper.AnyException</c>：端點不在、型別對不上、對方擲例外都回 default（0／空字串／null），呼叫端一律當「拿不到」。
/// 只在框架執行緒呼叫。
/// </remarks>
public class AutoRetainerRoundTripIPC
{
    public AutoRetainerRoundTripIPC() => EzIPC.Init(this, AutoRetainerIPC.Name, SafeWrapper.AnyException);

    /// <summary>AutoRetainer 現在有沒有載入（即時讀 IsLoaded）。</summary>
    public bool Loaded => Utils.HasPlugin(AutoRetainerIPC.Name);

    /// <summary>1＝有這組端點；0＝沒有（舊版或沒載入）。</summary>
    [EzIPC("RoundTrip.ApiVersion")] public readonly Func<int> RoundTripApiVersion;

    /// <summary>正數＝開始的編號；-1 已有一趟；-2 多角色模式已開；-3 沒登入或角色不在清單；0＝沒回應。</summary>
    [EzIPC("RoundTrip.Start")] public readonly Func<int> RoundTripStart;

    /// <summary>進行中那一趟的編號；0＝沒有。</summary>
    [EzIPC("RoundTrip.ActiveId")] public readonly Func<int> RoundTripActiveId;

    [EzIPC] public readonly Func<bool> GetMultiModeEnabled;

    /// <summary>null＝這次沒答案。</summary>
    [EzIPC] public readonly Func<List<(ulong, string, string, string, (string, ulong, bool, uint, long)[], (string, uint)[], (string, uint)[])>> GetCharacterTimersV1;
}
