namespace ICE.Enums
{
    /// <summary>「只接補金星清單上的任務」開著、這一輪清單上的任務都接不到時怎麼辦。</summary>
    /// <remarks>會序列化進設定檔；<c>Wait</c> 必須是 0，<c>default</c> 才會落在「只跑清單」上。</remarks>
    public enum GoldListNoneAction
    {
        /// <summary>只等清單上的任務：一般任務照常重骰，限定／緊急任務每 10 秒重查；這個職業在這顆星球清單上一個都沒有就停止。</summary>
        Wait = 0,

        /// <summary>下一輪改用平常的選任務方式（目前的模式與勾選），聊天欄提示一次；接完那個任務再回到清單。</summary>
        FallBackToNormal = 1,
    }
}
