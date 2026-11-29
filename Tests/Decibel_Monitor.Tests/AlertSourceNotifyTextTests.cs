using Decibel_Monitor.Alerting;

namespace Decibel_Monitor.Tests;

/// <summary>
/// 通知正文来源前缀的分支覆盖：两个已识别来源、null 与未知来源。
/// </summary>
public class AlertSourceNotifyTextTests
{
    [Fact]
    public void PrefixFor_AutoThreshold_ReturnsAutoPrefix()
    {
        Assert.Equal("【自动提醒】", AlertSourceNotifyText.PrefixFor("auto-threshold"));
    }

    [Fact]
    public void PrefixFor_HotkeyConfirm_ReturnsHotkeyPrefix()
    {
        Assert.Equal("【热键确认】", AlertSourceNotifyText.PrefixFor("hotkey-confirm"));
    }

    [Fact]
    public void PrefixFor_NullOrUnknownOrEmpty_ReturnsNull()
    {
        Assert.Null(AlertSourceNotifyText.PrefixFor(null));
        Assert.Null(AlertSourceNotifyText.PrefixFor(""));
        Assert.Null(AlertSourceNotifyText.PrefixFor("unknown-source"));
    }
}
