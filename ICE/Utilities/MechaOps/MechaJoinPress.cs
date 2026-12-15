using Dalamud.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.Game.WKS;
using FFXIVClientStructs.FFXIV.Component.Exd;
using System.Diagnostics;
using System.Runtime.InteropServices;
using CsFramework = FFXIVClientStructs.FFXIV.Client.System.Framework.Framework;

namespace ICE.Utilities.MechaOps;

// 本檔契約（等同按任務情報的「加入行動」）：
//  - 只呼叫按鈕最後走到的遊戲加入函式（WKSMechaEventModule 的成員，CS 沒具名），唯一參數是模組；刻意不呼叫 ExecuteCommand、不組封包、不寫記憶體、不 hook。
//  - 位址只在建構子解析一次：特徵碼唯一命中，函式碼讀的 CurrentEvent／Flags／事件列號、它呼叫的解鎖檢查讀的 Framework 靜態指標與 ExdModule 位移都要對上 CS；任一不符＝不可用、插件照常載入。
//  - 遊戲這條路徑會不判空解參考的指標（WKSManager、EventFramework、Framework→ExdModule→ExcelModule、UIModule、自己的角色），呼叫前當幀全部判過；任一為空＝這次不呼叫。
//  - 只在框架執行緒呼叫；CurrentEvent 不在模組自己的事件陣列格首、或旗標不允許就不呼叫。

/// <summary>機甲行動「加入行動」的遊戲函式呼叫端。</summary>
internal static unsafe class MechaJoinPress
{
    // push rbx; sub rsp,N; cmp [rcx+CurrentEvent],0; mov rbx,rcx; je; mov eax,[rcx+Flags]; shr eax,BIT; test al,1; je
    private const string Signature = "40 53 48 83 EC ?? 48 83 B9 ?? ?? ?? ?? 00 48 8B D9 74 ?? 8B 81 ?? ?? ?? ?? C1 E8 ?? A8 01 74";
    private const int CurrentEventDispAt = 9;
    private const int FlagsDispAt = 21;
    private const int JoinBitAt = 27;
    private const int BodyWindow = 0x100;
    private const int CalleeWindow = 0x40;
    private const int GetRowWindow = 0x20;
    private const ulong MinUserPtr = 0x10000;
    private const ulong MaxUserPtr = 0x00007FFFFFFFFFFF;

    private static delegate* unmanaged<WKSMechaEventModule*, byte> join;

    /// <summary>加入路徑（解鎖檢查、ExecuteCommand、錯誤訊息）自己讀的 Framework 靜態指標的位址；呼叫前比對它與 CS 的 Framework 是同一個。</summary>
    private static nint frameworkStatic;

    public static bool Available => join != null;

    /// <summary>遊戲加入函式自己要求亮著的模組旗標位（從函式碼讀出，CS 沒命名）；0＝未解析。</summary>
    public static uint JoinableMask { get; private set; }

    /// <summary>解析失敗的原因（已在地化前的中文，給 log 與聊天）；成功時為空字串。</summary>
    public static string FailureReason { get; private set; } = "還沒解析";

    public static string AddressText { get; private set; } = "";

    /// <summary>
    /// 遊戲加入函式讀模組 Flags 的位移等於 CS 版面（只看特徵碼唯一命中＋這個位移，不依賴其餘形狀檢查）。
    /// 駕駛申請／中選旗標都從這個 Flags 讀；整串開始前要求它成立。
    /// </summary>
    public static bool FlagsOffsetVerified { get; private set; }

    public static string FlagsCheckText { get; private set; } = "還沒驗證";

    public static bool Resolve(ISigScanner scanner)
    {
        try
        {
            if (ResolveInner(scanner))
                return true;
        }
        catch (Exception ex)
        {
            FailureReason = $"解析時發生例外（{ex.GetType().Name}）";
        }
        join = null;
        frameworkStatic = 0;
        JoinableMask = 0;
        return false;
    }

    private static bool ResolveInner(ISigScanner scanner)
    {
        var hits = scanner.ScanAllText(Signature);
        if (hits.Length != 1)
        {
            FailureReason = $"找不到遊戲的加入函式（特徵碼命中 {hits.Length} 個，遊戲改版後可能變了）";
            FlagsCheckText = $"無法驗證（特徵碼命中 {hits.Length} 個）";
            return false;
        }
        var hit = hits[0];
        // ScanAllText 回的是真模組位址（掃描用的副本已換算回來），界限也要用真模組算。
        var textBase = scanner.Module.BaseAddress + (nint)scanner.TextSectionOffset;
        var textEnd = textBase + scanner.TextSectionSize;
        if (hit < textBase || hit + BodyWindow > textEnd)
        {
            FailureReason = "加入函式位址不在遊戲程式碼區段內";
            FlagsCheckText = "無法驗證（加入函式不在程式碼區段內）";
            return false;
        }

        var cs = CsOffsets();
        var codeCur = *(int*)(hit + CurrentEventDispAt);
        var codeFlags = *(int*)(hit + FlagsDispAt);
        var bit = *(byte*)(hit + JoinBitAt);
        FlagsOffsetVerified = MechaJoinDecision.FlagsOffsetMatches(codeFlags, cs.Flags);
        FlagsCheckText = FlagsOffsetVerified
            ? $"一致（0x{cs.Flags:X}）"
            : $"不一致（遊戲碼 0x{codeFlags:X}、CS 版面 0x{cs.Flags:X}）";
        if (codeCur != cs.Cur || codeFlags != cs.Flags || bit > 31)
        {
            FailureReason = $"加入函式讀的位移 0x{codeCur:X}／0x{codeFlags:X} 與 CS 版面 0x{cs.Cur:X}／0x{cs.Flags:X} 對不上";
            return false;
        }
        if (!ReadsEventRow(hit, cs.Cur, cs.Row))
        {
            FailureReason = $"加入函式裡找不到讀事件列號（0x{cs.Row:X}）的指令";
            return false;
        }
        if (!FindUnlockCheck(hit, textBase, textEnd, scanner.Module, cs, out var fwStatic, out var why))
        {
            FailureReason = why;
            return false;
        }

        frameworkStatic = fwStatic;
        join = (delegate* unmanaged<WKSMechaEventModule*, byte>)hit;
        JoinableMask = 1u << bit;
        FailureReason = "";
        AddressText = $"ffxiv_dx11.exe+0x{hit - scanner.Module.BaseAddress:X}；開放加入旗標 0x{JoinableMask:X}"
                      + $"；Framework 靜態指標 ffxiv_dx11.exe+0x{fwStatic - scanner.Module.BaseAddress:X}（ExdModule +0x{cs.Exd:X}）";
        return true;
    }

    /// <summary>函式本體裡要有「mov rax,[rbx+CurrentEvent]」之後 0x20 bytes 內「mov edx,[rax+事件列號]」。</summary>
    private static bool ReadsEventRow(nint fn, int curOff, int rowOff)
    {
        var body = new ReadOnlySpan<byte>((void*)fn, BodyWindow);
        for (var i = 0; i + 7 <= body.Length; i++)
        {
            if (body[i] != 0x48 || body[i + 1] != 0x8B || body[i + 2] != 0x83 || BitConverter.ToInt32(body[(i + 3)..]) != curOff)
                continue;
            var end = Math.Min(body.Length - 6, i + 7 + 0x20);
            for (var j = i + 7; j <= end; j++)
                if (body[j] == 0x8B && body[j + 1] == 0x90 && BitConverter.ToInt32(body[(j + 2)..]) == rowOff)
                    return true;
        }
        return false;
    }

    /// <summary>
    /// 加入函式呼叫的解鎖檢查要剛好一支：「mov rax,[rip+Framework 靜態]」→「mov rcx,[rax+ExdModule]」→「call ExdModule.GetRowBySheetIndexAndRowIndex」，
    /// ExdModule 位移等於 CS、該靜態指標此刻等於 CS 的 Framework.Instance()、GetRow 讀的 ExcelModule 位移等於 CS。
    /// </summary>
    private static bool FindUnlockCheck(nint joinFn, nint textBase, nint textEnd, ProcessModule module, Offsets cs, out nint fwStatic, out string why)
    {
        fwStatic = 0;
        var getRow = (nint)ExdModule.MemberFunctionPointers.GetRowBySheetIndexAndRowIndex;
        if (getRow < textBase || getRow + GetRowWindow > textEnd)
        {
            why = "CS 的 ExdModule.GetRowBySheetIndexAndRowIndex 解不出";
            return false;
        }

        var body = new ReadOnlySpan<byte>((void*)joinFn, BodyWindow);
        var count = 0;
        for (var i = 0; i + 5 <= body.Length; i++)
        {
            if (body[i] != 0xE8)
                continue;
            var callee = joinFn + i + 5 + BitConverter.ToInt32(body[(i + 1)..]);
            if (callee < textBase || callee + CalleeWindow > textEnd || !MatchUnlockCheck(callee, getRow, cs.Exd, out var stat))
                continue;
            count++;
            fwStatic = stat;
        }
        if (count != 1)
        {
            why = $"加入函式裡讀 Framework→ExdModule（+0x{cs.Exd:X}）的解鎖檢查有 {count} 個（要剛好 1 個）";
            return false;
        }

        var image = module.BaseAddress;
        if (fwStatic < image || fwStatic + sizeof(nint) > image + module.ModuleMemorySize)
        {
            why = "解鎖檢查讀的 Framework 靜態指標不在遊戲映像內";
            return false;
        }
        var fw = CsFramework.Instance();
        if (fw == null || *(CsFramework**)fwStatic != fw)
        {
            why = "解鎖檢查讀的 Framework 靜態指標與 CS 的 Framework.Instance() 不是同一個";
            return false;
        }

        var g = new ReadOnlySpan<byte>((void*)getRow, GetRowWindow);
        for (var k = 0; k + 4 <= g.Length; k++)
        {
            if (g[k] == 0x48 && g[k + 1] == 0x8B && g[k + 2] == 0x49 && g[k + 3] == cs.Excel)
            {
                why = "";
                return true;
            }
        }
        why = $"ExdModule.GetRowBySheetIndexAndRowIndex 讀的 ExcelModule 位移與 CS（+0x{cs.Excel:X}）對不上";
        return false;
    }

    private static bool MatchUnlockCheck(nint fn, nint getRow, int exdOff, out nint fwStatic)
    {
        fwStatic = 0;
        var t = new ReadOnlySpan<byte>((void*)fn, CalleeWindow);
        for (var j = 0; j + 7 <= t.Length; j++)
        {
            if (t[j] != 0x48 || t[j + 1] != 0x8B || t[j + 2] != 0x05)
                continue;
            var stat = fn + j + 7 + BitConverter.ToInt32(t[(j + 3)..]);
            for (var k = j + 7; k + 7 <= t.Length; k++)
            {
                if (t[k] != 0x48 || t[k + 1] != 0x8B || t[k + 2] != 0x88 || BitConverter.ToInt32(t[(k + 3)..]) != exdOff)
                    continue;
                for (var m = k + 7; m + 5 <= t.Length; m++)
                {
                    if (t[m] == 0xE8 && fn + m + 5 + BitConverter.ToInt32(t[(m + 1)..]) == getRow)
                    {
                        fwStatic = stat;
                        return true;
                    }
                }
            }
        }
        return false;
    }

    private readonly record struct Offsets(int Cur, int Flags, int Row, int Exd, int Excel);

    private static Offsets CsOffsets()
    {
        var mod = (WKSMechaEventModule*)NativeMemory.AllocZeroed((nuint)sizeof(WKSMechaEventModule));
        var ev = (WKSMechaEvent*)NativeMemory.AllocZeroed((nuint)sizeof(WKSMechaEvent));
        var fw = (CsFramework*)NativeMemory.AllocZeroed((nuint)sizeof(CsFramework));
        var exd = (ExdModule*)NativeMemory.AllocZeroed((nuint)sizeof(ExdModule));
        try
        {
            return new((int)((byte*)&mod->CurrentEvent - (byte*)mod),
                       (int)((byte*)&mod->Flags - (byte*)mod),
                       (int)((byte*)&ev->WKSMechaEventDataRowId - (byte*)ev),
                       (int)((byte*)&fw->ExdModule - (byte*)fw),
                       (int)((byte*)&exd->ExcelModule - (byte*)exd));
        }
        finally
        {
            NativeMemory.Free(mod);
            NativeMemory.Free(ev);
            NativeMemory.Free(fw);
            NativeMemory.Free(exd);
        }
    }

    /// <summary>模組旗標裡遊戲加入函式要求的那一位亮著（＝這裡按得動「加入行動」）。</summary>
    public static bool IsJoinable(WKSEventModuleFlag flags) => JoinableMask != 0 && ((uint)flags & JoinableMask) != 0;

    /// <summary>
    /// 呼叫一次遊戲的加入函式。回傳 true＝真的呼叫了（遊戲的回傳值只記 log，不當成敗；成敗看之後有沒有加入）；
    /// false＝這一幀的前提不成立，沒有呼叫。<paramref name="detail"/> 是給 log 的中文。
    /// </summary>
    public static bool TryPress(out string detail)
    {
        if (join == null || frameworkStatic == 0)
        {
            detail = "加入函式不可用：" + FailureReason;
            return false;
        }
        WKSManager* wks;
        EventFramework* events;
        CsFramework* fw;
        BattleChara* self;
        try
        {
            wks = WKSManager.Instance();
            events = EventFramework.Instance();
            fw = CsFramework.Instance();
            self = Control.GetLocalPlayer();
        }
        catch (InvalidOperationException)
        {
            wks = null;
            events = null;
            fw = null;
            self = null;
        }
        if (!Plausible(wks))
        {
            detail = "讀不到 WKSManager";
            return false;
        }
        if (!Plausible(events))
        {
            detail = "讀不到 EventFramework";
            return false;
        }
        if (!Plausible(fw) || *(CsFramework**)frameworkStatic != fw)
        {
            detail = "讀不到 Framework（或與遊戲加入路徑讀的不是同一個）";
            return false;
        }
        var exd = fw->ExdModule;
        if (!Plausible(exd) || !Plausible(exd->ExcelModule))
        {
            detail = "讀不到 ExdModule／ExcelModule";
            return false;
        }
        if (!Plausible(fw->UIModule))
        {
            detail = "讀不到 UIModule";
            return false;
        }
        if (!Plausible(self))
        {
            detail = "讀不到自己的角色";
            return false;
        }
        var mod = wks->MechaEventModule;
        if (!Plausible(mod))
        {
            detail = "讀不到機甲模組";
            return false;
        }
        var flags = mod->Flags;
        if ((flags & WKSEventModuleFlag.IsJoined) != 0)
        {
            detail = "已經加入";
            return false;
        }
        if (!IsJoinable(flags))
        {
            detail = $"遊戲沒有開放加入（模組旗標 0x{(uint)flags:X}）";
            return false;
        }
        var ev = mod->CurrentEvent;
        if (ev == null || !MechaOpsMonitor.IsInsideEventArray(mod, ev))
        {
            detail = "目前事件指標不在模組的事件陣列內";
            return false;
        }

        var ret = join(mod);
        detail = $"已呼叫（遊戲回傳 {ret}；模組旗標 0x{(uint)flags:X}）";
        return true;
    }

    private static bool Plausible(void* p) => (ulong)p >= MinUserPtr && (ulong)p <= MaxUserPtr;
}
