using System;

namespace Decibel_Monitor.Alerting;

/// <summary>
/// 提醒正文来源前缀的纯逻辑映射：把判定源的 <c>sourceId</c> 映射为通知正文前缀，
/// 用于让用户从通知文案一眼区分本次提醒由哪条判定路径触发。
/// 未识别的来源返回 <c>null</c>（调用方等价于无前缀的原始正文）。
/// </summary>
public static class AlertSourceNotifyText
{
    /// <summary>判定源①（超过阈值自动提醒）的正文前缀。</summary>
    public const string AutoPrefix = "【自动提醒】";

    /// <summary>判定源②（热键确认）的正文前缀。</summary>
    public const string HotkeyPrefix = "【热键确认】";

    /// <summary>
    /// 返回判定源对应的正文前缀；<c>null</c>、空串或未知来源返回 <c>null</c>。
    /// </summary>
    public static string? PrefixFor(string? sourceId)
    {
        return sourceId switch
        {
            AutoThresholdDecisionSource.SourceId => AutoPrefix,
            HotkeyConfirmDecisionSource.SourceId => HotkeyPrefix,
            _ => null,
        };
    }
}
