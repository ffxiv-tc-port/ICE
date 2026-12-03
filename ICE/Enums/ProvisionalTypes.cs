namespace ICE.Enums
{
    public enum ProvisionalTypes
    {
        ProvisionalTimed = 16384,            // Timed Mission
        ProvisionalWeather = 32768,          // Weather Mission
        ProvisionalSequential = 65536,       // Sequential Mission
        // 加在最後、值同 MissionAttributes.Critical：舊設定沒有它，讀回時由 MissionTypeOrder.Normalize 補在最前面。
        Critical = 8192,                     // Critical Mission
    }
}
