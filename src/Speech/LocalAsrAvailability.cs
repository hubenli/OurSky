namespace OurSky.Speech;

/// <summary>
/// 本地中文识别可用性判定（第 19 轮）：把「是否因阈值被判空」的判断抽成纯函数，
/// 便于测试与上层一致地给出「本地中文识别不可用，语音功能暂不可用」提示。
/// </summary>
internal static class LocalAsrAvailability
{
    public const string UnavailableMessage = "本地中文识别不可用，语音功能暂不可用。";

    /// <summary>阈值判空时需要向用户说明一次；返回 null 表示不需要提示。</summary>
    public static string? Describe(LocalRecognition detail)
    {
        if (detail.Accepted) return null;
        if (!detail.BelowThreshold) return null; // 完全没识别到（可能是静音），按原「没听清」处理
        return detail.RawText.Length == 0
            ? UnavailableMessage
            : $"本地中文识别不可用（置信度 {detail.RawConfidence:0.00} < {WindowsVoice.ConfidenceThreshold:0.00}），语音功能暂不可用。";
    }

    /// <summary>一次性提示门：同一会话只触发一次，避免反复弹出。</summary>
    internal sealed class Once
    {
        private int _fired;
        public bool Fired => Volatile.Read(ref _fired) != 0;

        /// <summary>首次调用返回 true（应用这次提示）；之后返回 false。</summary>
        public bool TryFire() => Interlocked.Exchange(ref _fired, 1) == 0;

        public void Reset() => Interlocked.Exchange(ref _fired, 0);
    }
}
