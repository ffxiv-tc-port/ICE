using Dalamud.Game.ClientState.Keys;
using System.Collections.Generic;

namespace ICE.Utilities.MechaOps;

// 跨 repo 同步：BOCCHI 同名檔（BOCCHI/Pathfinding/HandsOnProbe.cs）的按鍵／手把讀法；改一邊要看另一邊。
// ICE 版刻意只留「讀輸入」：不讀遊戲文字輸入框（那要呼叫遊戲函式），打字時按到移動鍵也算在操作＝只會多讓位、不會多動。
// 只讀不寫任何輸入；只在框架執行緒用。

/// <summary>「使用者剛按過移動鍵」的記憶：按著時每拍記下，放開後 <see cref="LatchMs"/> 內仍算剛按過。純邏輯。</summary>
internal sealed class HandsOnLatch
{
    public const long LatchMs = 1_000;

    private bool seen;
    private long lastAt;

    public void Note(bool pressed, long now)
    {
        if (pressed)
        {
            seen = true;
            lastAt = now;
        }
    }

    public bool Active(long now) => seen && now - lastAt <= LatchMs;
}

/// <summary>
/// 「使用者在操作」：鍵盤移動鍵（WASD、QE、方向鍵）、滑鼠左右鍵同按、手把左搖桿。插件視窗的文字框在打字時鍵盤不算。
/// 讀不到（服務不在、擲例外）就記一行、之後不再讀＝只剩速度判斷。自訂按鍵綁定讀不到，那時也只剩速度判斷。
/// </summary>
internal sealed class HandsOnProbe
{
    /// <summary>手把左搖桿的值域約 ±99，超過這個值才算在推。</summary>
    public const int StickThreshold = 30;

    private static readonly VirtualKey[] Candidates =
    [
        VirtualKey.W, VirtualKey.A, VirtualKey.S, VirtualKey.D, VirtualKey.Q, VirtualKey.E,
        VirtualKey.UP, VirtualKey.DOWN, VirtualKey.LEFT, VirtualKey.RIGHT,
    ];

    private readonly HandsOnLatch latch = new();
    private VirtualKey[]? keys;
    private bool mouseValid;
    private bool broken;

    /// <summary>每輪呼叫：記下這一輪有沒有按，回傳剛按過沒。</summary>
    public bool ReadInput(long now, Action<string> logInfo)
    {
        if (!broken)
        {
            try
            {
                latch.Note(Pressed(), now);
            }
            catch (Exception ex)
            {
                broken = true;
                logInfo($"讀不到按鍵／手把狀態（{ex.GetType().Name}：{ex.Message}）：之後只看角色有沒有持續移動。");
            }
        }
        return latch.Active(now);
    }

    private bool Pressed()
    {
        var state = Svc.KeyState;
        if (keys == null)
        {
            var valid = new List<VirtualKey>(Candidates.Length);
            foreach (var key in Candidates)
            {
                if (state.IsVirtualKeyValid(key))
                    valid.Add(key);
            }
            keys = valid.ToArray();
            mouseValid = state.IsVirtualKeyValid(VirtualKey.LBUTTON) && state.IsVirtualKeyValid(VirtualKey.RBUTTON);
        }

        if (keys.Length > 0 && !ImGui.GetIO().WantTextInput)
        {
            foreach (var key in keys)
            {
                if (state[key])
                    return true;
            }
        }

        if (mouseValid && state[VirtualKey.LBUTTON] && state[VirtualKey.RBUTTON])
            return true;

        var stick = Svc.GamepadState.LeftStick;
        return Math.Abs(stick.X) >= StickThreshold || Math.Abs(stick.Y) >= StickThreshold;
    }
}
