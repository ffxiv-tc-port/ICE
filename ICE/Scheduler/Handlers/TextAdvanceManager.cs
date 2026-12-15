using ECommons.EzSharedDataManager;
using System.Collections.Generic;

namespace ICE.Scheduler.Handlers
{
    internal static class TextAdvancedManager
    {
        private static bool WasChanged = false;
        private static long nextReassertAt;

        /// <summary>條件與補放節奏同 <see cref="YesAlreadyManager.Tick"/>（TextAdvance 重載時會清空清單）。</summary>
        internal static void Tick()
        {
            if (YesAlreadyManager.ShouldSuppress)
            {
                var now = Environment.TickCount64;
                if (!WasChanged || now >= nextReassertAt)
                {
                    WasChanged = true;
                    nextReassertAt = now + YesAlreadyManager.ReassertIntervalMs;
                    LockTA();
                }
            }
            else if (WasChanged)
            {
                WasChanged = false;
                UnlockTA();
            }
        }
        internal static void LockTA()
        {
            if (EzSharedData.TryGet<HashSet<string>>("TextAdvance.StopRequests", out var data))
            {
                data.Add(Name);
            }
        }

        /// <summary>暫停清單現在有沒有 ICE（共享資料不存在＝false）。</summary>
        internal static bool IsLockHeld()
            => EzSharedData.TryGet<HashSet<string>>("TextAdvance.StopRequests", out var data) && data.Contains(Name);

        /// <summary>TextAdvance 在（共享清單存在）但清單裡沒有 ICE＝它可能正在自動填／交「任務需求」視窗。</summary>
        internal static bool MayActOnRequest()
            => EzSharedData.TryGet<HashSet<string>>("TextAdvance.StopRequests", out var data) && !data.Contains(Name);

        internal static void UnlockTA()
        {
            if (EzSharedData.TryGet<HashSet<string>>("TextAdvance.StopRequests", out var data))
            {
                data.Remove(Name);
            }
        }
    }
}

