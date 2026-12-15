using System.Collections.Generic;
using System.Text;
using Dalamud.Game.Text.SeStringHandling;
using Lumina.Text.ReadOnly;

namespace ICE.Utilities;

/// <summary>
/// 聊天訊息監看器（製作失敗、任務結束、機甲探針）共用的兩半：LogMessage 表文字切成句型、收到的訊息攤成純文字；
/// 比對本身在 <see cref="CraftFailureText.Matches"/>（那個檔刻意不引用 Dalamud／Lumina，探針直接連結它）。
/// </summary>
internal static class LogMessagePattern
{
    /// <summary>表文字在每個巨集處切開的字面片段（契約見 <see cref="CraftFailureText"/>）。</summary>
    internal static List<string> Literals(ReadOnlySeString text)
    {
        var literals = new List<string>();
        var current = new StringBuilder();
        foreach (var payload in text)
        {
            if (payload.Type == ReadOnlySePayloadType.Text)
            {
                current.Append(Encoding.UTF8.GetString(payload.Body.Span));
                continue;
            }
            literals.Add(current.ToString());
            current.Clear();
        }
        literals.Add(current.ToString());
        return literals;
    }

    /// <summary>另一端是 Lumina 的字面片段 ⇒ 這一端也走 Lumina 解析器，連字符等 payload 才攤得一致。</summary>
    internal static string ChatText(SeString message) => new ReadOnlySeStringSpan(message.Encode()).ExtractText();
}
