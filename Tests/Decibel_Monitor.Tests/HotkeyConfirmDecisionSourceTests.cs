using System;
using Decibel_Monitor.Alerting;

namespace Decibel_Monitor.Tests;

public class HotkeyConfirmDecisionSourceTests
{
    private const double Threshold = 100.0;
    private const string KeyName = "F5";

    private static readonly DateTime Now = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private static readonly TimeSpan Window = TimeSpan.FromSeconds(10);

    private static AlertContext Context(double averageDb) => new(averageDb, averageDb);

    private static HotkeyConfirmDecisionSource CreateSource(
        bool enabled = true,
        TimeSpan? cooldown = null,
        HotkeyModifiers modifiers = HotkeyModifiers.None)
        => new(Threshold, new HotkeyDefinition(KeyName, modifiers), Window, cooldown) { IsEnabled = enabled };

    // ---- 窗口开闭 ----

    [Fact]
    public void Decide_Should_NotOpenWindow_WhenDisabled()
    {
        var source = CreateSource(enabled: false);

        var decision = source.Decide(Context(150.0), Now);

        Assert.False(decision.ShouldAlert);
        Assert.False(source.IsWindowOpen);
    }

    [Fact]
    public void Decide_Should_NotOpenWindow_WhenBelowThreshold()
    {
        var source = CreateSource();

        var decision = source.Decide(Context(50.0), Now);

        Assert.False(decision.ShouldAlert);
        Assert.False(decision.IsTriggerActive);
        Assert.False(source.IsWindowOpen);
    }

    [Fact]
    public void Decide_Should_OpenWindow_WithoutAlerting_WhenOverThreshold()
    {
        var source = CreateSource();

        var decision = source.Decide(Context(120.0), Now);

        Assert.False(decision.ShouldAlert);
        Assert.True(decision.IsTriggerActive);
        Assert.True(source.IsWindowOpen);
    }

    [Fact]
    public void Decide_Should_NotOpenWindow_WhenHotkeyNotConfigured()
    {
        var source = new HotkeyConfirmDecisionSource(Threshold, HotkeyDefinition.None, Window) { IsEnabled = true };

        var decision = source.Decide(Context(120.0), Now);

        Assert.False(decision.ShouldAlert);
        Assert.False(source.IsWindowOpen);
    }

    // ---- 热键确认 ----

    [Fact]
    public void Decide_Should_Alert_WhenHotkeyHitInsideWindow()
    {
        var source = CreateSource();
        source.Decide(Context(120.0), Now);

        var hit = source.HandleKeyPress(KeyName, HotkeyModifiers.None, Now.AddSeconds(1));
        var decision = source.Decide(Context(120.0), Now.AddSeconds(1));

        Assert.True(hit);
        Assert.True(decision.ShouldAlert);
        Assert.False(source.IsWindowOpen);
    }

    [Fact]
    public void Decide_Should_Alert_WhenConfirmedKeyConsumedAfterDeadline()
    {
        // 采样拍与窗口截止时间不对齐：按键本身落在窗口内（HandleKeyPress 放行，_confirmed 置真），
        // 但消费这次确认的那一拍已经越过截止时间。
        // 这类确认必须兑现：否则用户明明按了键，却既不提醒、又白进一次冷却。
        var source = CreateSource(cooldown: TimeSpan.FromMinutes(5));
        source.Decide(Context(120.0), Now);

        var hit = source.HandleKeyPress(KeyName, HotkeyModifiers.None, Now + Window - TimeSpan.FromMilliseconds(1));
        var decisionAt = Now + Window + TimeSpan.FromMilliseconds(400);
        var decision = source.Decide(Context(120.0), decisionAt);

        Assert.True(hit);
        Assert.True(decision.ShouldAlert);
        Assert.False(source.IsWindowOpen);
        Assert.Equal(decisionAt.AddMinutes(5), source.NextAlertTimeUtc);
    }

    // ---- 闸门抑制：窗口作废 ----

    [Fact]
    public void CancelWindow_Should_DropWindowAndConfirmation_WithoutWritingCooldown()
    {
        var source = CreateSource(cooldown: TimeSpan.FromMinutes(5));
        source.Decide(Context(120.0), Now);
        source.HandleKeyPress(KeyName, HotkeyModifiers.None, Now + TimeSpan.FromSeconds(1));

        source.CancelWindow();

        Assert.False(source.IsWindowOpen);
        Assert.Equal(DateTime.MinValue, source.WindowOpenUntilUtc);
        Assert.Equal(DateTime.MinValue, source.NextAlertTimeUtc);
        Assert.False(source.IsCoolingDown(Now + TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public void CancelWindow_Should_BeNoOp_WhenWindowClosed()
    {
        var source = CreateSource(cooldown: TimeSpan.FromMinutes(5));

        source.CancelWindow();

        Assert.False(source.IsWindowOpen);
        Assert.Equal(DateTime.MinValue, source.NextAlertTimeUtc);
    }

    [Fact]
    public void Decide_Should_NotAlert_AfterCancelledConfirmation()
    {
        // 闸门期间作废掉的确认不能在闸门解除后被兑现，否则"课间按的键，上课后才响"
        var source = CreateSource(cooldown: TimeSpan.FromMinutes(5));
        source.Decide(Context(120.0), Now);
        source.HandleKeyPress(KeyName, HotkeyModifiers.None, Now + TimeSpan.FromSeconds(1));
        source.CancelWindow();

        var decision = source.Decide(Context(120.0), Now + TimeSpan.FromSeconds(2));

        Assert.False(decision.ShouldAlert);
    }

    [Fact]
    public void Decide_Should_ReopenFullWindow_AfterGateLifted()
    {
        // 作废不写冷却：闸门解除后仍超阈值 → 立刻重开一个完整时长的窗口
        var source = CreateSource(cooldown: TimeSpan.FromMinutes(5));
        source.Decide(Context(120.0), Now);
        source.CancelWindow();

        var reopenAt = Now + TimeSpan.FromSeconds(30);
        source.Decide(Context(120.0), reopenAt);

        Assert.True(source.IsWindowOpen);
        Assert.Equal(reopenAt + Window, source.WindowOpenUntilUtc);
    }

    [Fact]
    public void Decide_Should_NotAlert_WhenOtherKeyPressedInsideWindow()
    {
        var source = CreateSource();
        source.Decide(Context(120.0), Now);

        var hit = source.HandleKeyPress("F6", HotkeyModifiers.None, Now.AddSeconds(1));
        var decision = source.Decide(Context(120.0), Now.AddSeconds(1));

        Assert.False(hit);
        Assert.False(decision.ShouldAlert);
        Assert.True(source.IsWindowOpen);
    }

    [Fact]
    public void Decide_Should_NotAlert_WhenModifiersMismatch()
    {
        var source = CreateSource(modifiers: HotkeyModifiers.Ctrl);
        source.Decide(Context(120.0), Now);

        var hit = source.HandleKeyPress(KeyName, HotkeyModifiers.None, Now.AddSeconds(1));
        var decision = source.Decide(Context(120.0), Now.AddSeconds(1));

        Assert.False(hit);
        Assert.False(decision.ShouldAlert);
        Assert.True(source.IsWindowOpen);
    }

    [Fact]
    public void HandleKeyPress_Should_ReturnFalse_WhenWindowNotOpen()
    {
        var source = CreateSource();

        Assert.False(source.HandleKeyPress(KeyName, HotkeyModifiers.None, Now));
    }

    // ---- 窗口超时 ----

    [Fact]
    public void WindowOpenUntilUtc_Should_ExposeDeadlineOnlyWhileWindowOpen()
    {
        // 供运行时服务计算窗口剩余时间与呼吸时机：窗口关闭后不得残留过期截止时间
        var source = CreateSource();
        Assert.Equal(DateTime.MinValue, source.WindowOpenUntilUtc);

        source.Decide(Context(120.0), Now);
        Assert.Equal(Now + Window, source.WindowOpenUntilUtc);

        source.Decide(Context(120.0), Now + Window + TimeSpan.FromMilliseconds(1));
        Assert.False(source.IsWindowOpen);
        Assert.Equal(DateTime.MinValue, source.WindowOpenUntilUtc);
    }

    [Fact]
    public void Decide_Should_CloseWindowWithoutAlerting_WhenWindowTimedOut()
    {
        var source = CreateSource();
        source.Decide(Context(120.0), Now);

        var timedOut = source.Decide(Context(120.0), Now + Window + TimeSpan.FromMilliseconds(1));

        Assert.False(timedOut.ShouldAlert);
        Assert.False(source.IsWindowOpen);
    }

    [Fact]
    public void Decide_Should_IgnoreKeyPress_WhenWindowTimedOut()
    {
        var source = CreateSource();
        source.Decide(Context(120.0), Now);

        var hit = source.HandleKeyPress(KeyName, HotkeyModifiers.None, Now + Window + TimeSpan.FromSeconds(1));

        Assert.False(hit);
    }

    [Fact]
    public void Decide_Should_EnterCooldown_WhenWindowTimedOut()
    {
        // 超时未确认同样视为"已经给过一次机会"：关窗并写入冷却
        var source = CreateSource(cooldown: TimeSpan.FromMinutes(5));
        source.Decide(Context(120.0), Now);

        var timeoutAt = Now + Window + TimeSpan.FromSeconds(1);
        var timedOut = source.Decide(Context(120.0), timeoutAt);

        Assert.False(timedOut.ShouldAlert);
        Assert.False(source.IsWindowOpen);
        Assert.Equal(timeoutAt.AddMinutes(5), source.NextAlertTimeUtc);
        Assert.True(source.IsCoolingDown(timeoutAt.AddSeconds(1)));
    }

    [Fact]
    public void Decide_Should_NotOpenWindowAgain_WhileTimeoutCooldownActive()
    {
        // 超时后的冷却期内即使仍超阈值也不开窗，否则三角会立即重新常亮
        var source = CreateSource(cooldown: TimeSpan.FromMinutes(5));
        source.Decide(Context(120.0), Now);
        source.Decide(Context(120.0), Now + Window + TimeSpan.FromSeconds(1));

        source.Decide(Context(120.0), Now + Window + TimeSpan.FromSeconds(2));

        Assert.False(source.IsWindowOpen);
    }

    [Fact]
    public void Decide_Should_OpenWindowAgain_AfterTimeoutCooldownElapsed()
    {
        var source = CreateSource(cooldown: TimeSpan.FromMinutes(5));
        source.Decide(Context(120.0), Now);
        var timeoutAt = Now + Window + TimeSpan.FromSeconds(1);
        source.Decide(Context(120.0), timeoutAt);

        source.Decide(Context(120.0), timeoutAt.AddMinutes(5));

        Assert.True(source.IsWindowOpen);
    }

    // ---- 冷却 ----

    [Fact]
    public void Decide_Should_NotOpenWindow_WhileCoolingDown()
    {
        var source = CreateSource(cooldown: TimeSpan.FromMinutes(5));
        source.Decide(Context(120.0), Now);
        source.HandleKeyPress(KeyName, HotkeyModifiers.None, Now.AddSeconds(1));
        Assert.True(source.Decide(Context(120.0), Now.AddSeconds(1)).ShouldAlert);

        var cooling = source.Decide(Context(120.0), Now.AddSeconds(2));

        Assert.False(cooling.ShouldAlert);
        Assert.False(source.IsWindowOpen);
        Assert.Equal(Now.AddSeconds(1).AddMinutes(5), source.NextAlertTimeUtc);
    }

    [Fact]
    public void Decide_Should_OpenWindowAgain_AfterCooldownElapsed()
    {
        var source = CreateSource(cooldown: TimeSpan.FromMinutes(5));
        source.Decide(Context(120.0), Now);
        source.HandleKeyPress(KeyName, HotkeyModifiers.None, Now);
        source.Decide(Context(120.0), Now);

        var afterCooldown = Now.AddMinutes(5);
        source.Decide(Context(120.0), afterCooldown);

        Assert.True(source.IsWindowOpen);
    }

    [Fact]
    public void Decide_Should_ResetWindow_WhenDisabled()
    {
        var source = CreateSource();
        source.Decide(Context(120.0), Now);
        Assert.True(source.IsWindowOpen);

        source.IsEnabled = false;
        source.Decide(Context(120.0), Now.AddSeconds(1));

        Assert.False(source.IsWindowOpen);
        Assert.False(source.IsTriggerActive);
    }

    [Fact]
    public void IsCoolingDown_Should_BeTrue_AfterAlert_UntilCooldownElapsed()
    {
        var source = CreateSource(cooldown: TimeSpan.FromMinutes(5));
        Assert.False(source.IsCoolingDown(Now));

        source.Decide(Context(120.0), Now);
        Assert.False(source.IsCoolingDown(Now));

        source.HandleKeyPress(KeyName, HotkeyModifiers.None, Now);
        source.Decide(Context(120.0), Now);

        Assert.True(source.IsCoolingDown(Now.AddMinutes(1)));
        Assert.False(source.IsCoolingDown(Now.AddMinutes(5)));
    }

    [Fact]
    public void IsCoolingDown_Should_BeTrue_WhenWindowClosedWithoutConfirming()
    {
        // 超时未确认同样进入冷却：状态点在超时后转为冷却空心方，而不是一直停在三角
        var source = CreateSource(cooldown: TimeSpan.FromMinutes(5));
        source.Decide(Context(120.0), Now);

        var timeoutAt = Now.Add(Window).AddSeconds(1);
        source.Decide(Context(120.0), timeoutAt);

        Assert.True(source.IsCoolingDown(timeoutAt));
    }

    // ---- 热键匹配 ----

    [Fact]
    public void Hotkey_Should_MatchKeyName_IgnoringCase()
    {
        var hotkey = new HotkeyDefinition("f5", HotkeyModifiers.None);

        Assert.True(hotkey.Matches("F5", HotkeyModifiers.None));
    }

    [Fact]
    public void Hotkey_Should_RequireExactModifiers()
    {
        var hotkey = new HotkeyDefinition(KeyName, HotkeyModifiers.Ctrl | HotkeyModifiers.Shift);

        Assert.True(hotkey.Matches(KeyName, HotkeyModifiers.Ctrl | HotkeyModifiers.Shift));
        Assert.False(hotkey.Matches(KeyName, HotkeyModifiers.Ctrl));
        Assert.False(hotkey.Matches(KeyName, HotkeyModifiers.Ctrl | HotkeyModifiers.Shift | HotkeyModifiers.Alt));
    }

    [Fact]
    public void Hotkey_Should_NotMatch_WhenKeyNameEmpty()
    {
        Assert.False(HotkeyDefinition.None.Matches(KeyName, HotkeyModifiers.None));
        Assert.False(new HotkeyDefinition(KeyName, HotkeyModifiers.None).Matches(null, HotkeyModifiers.None));
    }

    // ---- 应急强制提醒 ----

    private static HotkeyConfirmDecisionSource CreateForceSource(
        int pressCount = 2,
        TimeSpan? cooldown = null,
        HotkeyModifiers modifiers = HotkeyModifiers.None)
        => new(Threshold, new HotkeyDefinition(KeyName, modifiers), Window, cooldown)
        {
            IsEnabled = true,
            ForceAlertEnabled = true,
            ForceAlertPressCount = pressCount,
        };

    [Fact]
    public void ForceAlert_Should_RequestOncePressCountReached()
    {
        var source = CreateForceSource(pressCount: 2);

        Assert.False(source.HandleKeyPress(KeyName, HotkeyModifiers.None, Now));
        Assert.False(source.TryConsumeForceRequest(Now.AddMilliseconds(500)));
        Assert.False(source.HandleKeyPress(KeyName, HotkeyModifiers.None, Now.AddMilliseconds(500)));

        Assert.True(source.TryConsumeForceRequest(Now.AddMilliseconds(600)));
        // 请求只能消费一次
        Assert.False(source.TryConsumeForceRequest(Now.AddMilliseconds(700)));
    }

    [Fact]
    public void ForceAlert_Should_RestartCounting_WhenIntervalExceeded()
    {
        var source = CreateForceSource(pressCount: 2);

        source.HandleKeyPress(KeyName, HotkeyModifiers.None, Now);
        // 间隔超过 1 秒：第一次按键失效，本次只算第 1 次
        source.HandleKeyPress(KeyName, HotkeyModifiers.None, Now.AddMilliseconds(1500));

        Assert.False(source.TryConsumeForceRequest(Now.AddMilliseconds(1600)));
    }

    [Fact]
    public void ForceAlert_Should_HonourConfiguredPressCount()
    {
        var source = CreateForceSource(pressCount: 3);

        source.HandleKeyPress(KeyName, HotkeyModifiers.None, Now);
        source.HandleKeyPress(KeyName, HotkeyModifiers.None, Now.AddMilliseconds(300));
        Assert.False(source.TryConsumeForceRequest(Now.AddMilliseconds(400)));

        source.HandleKeyPress(KeyName, HotkeyModifiers.None, Now.AddMilliseconds(600));
        Assert.True(source.TryConsumeForceRequest(Now.AddMilliseconds(700)));
    }

    [Fact]
    public void ForceAlert_Should_CountPresses_WhileWindowClosed()
    {
        var source = CreateForceSource(pressCount: 2);

        // 从未调用 Decide：筛选窗口未开，强制通道仍应计数
        source.HandleKeyPress(KeyName, HotkeyModifiers.None, Now);
        source.HandleKeyPress(KeyName, HotkeyModifiers.None, Now.AddMilliseconds(300));

        Assert.True(source.TryConsumeForceRequest(Now.AddMilliseconds(400)));
    }

    [Fact]
    public void ForceAlert_Should_NotCount_WhenDisabled()
    {
        var source = CreateSource(cooldown: TimeSpan.FromSeconds(60));

        source.HandleKeyPress(KeyName, HotkeyModifiers.None, Now);
        source.HandleKeyPress(KeyName, HotkeyModifiers.None, Now.AddMilliseconds(300));

        Assert.False(source.TryConsumeForceRequest(Now.AddMilliseconds(400)));
    }

    [Fact]
    public void ForceAlert_Should_IgnoreOtherKeysAndModifiers()
    {
        var source = CreateForceSource(pressCount: 2, modifiers: HotkeyModifiers.Ctrl);

        source.HandleKeyPress("F6", HotkeyModifiers.Ctrl, Now);
        source.HandleKeyPress(KeyName, HotkeyModifiers.None, Now.AddMilliseconds(100));
        source.HandleKeyPress(KeyName, HotkeyModifiers.Ctrl, Now.AddMilliseconds(200));

        Assert.False(source.TryConsumeForceRequest(Now.AddMilliseconds(300)));
    }

    [Fact]
    public void ForceAlert_Should_WriteCooldown_WhenConsumed()
    {
        var source = CreateForceSource(pressCount: 2, cooldown: TimeSpan.FromSeconds(60));

        source.HandleKeyPress(KeyName, HotkeyModifiers.None, Now);
        source.HandleKeyPress(KeyName, HotkeyModifiers.None, Now.AddMilliseconds(300));
        Assert.True(source.TryConsumeForceRequest(Now.AddSeconds(1)));

        Assert.True(source.IsCoolingDown(Now.AddSeconds(2)));
        Assert.False(source.IsCoolingDown(Now.AddSeconds(62)));
    }

    [Fact]
    public void ForceAlert_Should_CloseWindow_WhenConsumed()
    {
        var source = CreateForceSource(pressCount: 2);

        // 窗口未开时连按两次即挂起请求
        source.HandleKeyPress(KeyName, HotkeyModifiers.None, Now);
        source.HandleKeyPress(KeyName, HotkeyModifiers.None, Now.AddMilliseconds(300));

        // 此时判定恰好开出筛选窗口
        source.Decide(Context(120.0), Now.AddMilliseconds(400));
        Assert.True(source.IsWindowOpen);

        // 兑现强制提醒时必须关掉该窗口，否则紧随其后的判定会再经确认分支发一条重复提醒
        Assert.True(source.TryConsumeForceRequest(Now.AddMilliseconds(500)));
        Assert.False(source.IsWindowOpen);
    }

    [Fact]
    public void ForceAlert_Should_ClearPendingRequest_WhenDisabled()
    {
        var source = CreateForceSource(pressCount: 2);

        source.HandleKeyPress(KeyName, HotkeyModifiers.None, Now);
        source.HandleKeyPress(KeyName, HotkeyModifiers.None, Now.AddMilliseconds(300));
        Assert.True(source.TryConsumeForceRequest(Now.AddMilliseconds(400)));

        // 未启用时清空内部状态（含连按计数与挂起请求）
        source.IsEnabled = false;
        source.Decide(Context(0.0), Now.AddSeconds(1));

        Assert.False(source.TryConsumeForceRequest(Now.AddSeconds(2)));
    }

    [Fact]
    public void ForceAlert_Should_ResetPressCount_WhenNormalConfirmationSucceeded()
    {
        var source = CreateForceSource(pressCount: 2);
        source.Decide(Context(120.0), Now);

        // 窗口内命中一次：走正常确认，之前累积的连按计数应被清掉
        Assert.True(source.HandleKeyPress(KeyName, HotkeyModifiers.None, Now.AddMilliseconds(100)));

        var decision = source.Decide(Context(120.0), Now.AddMilliseconds(200));
        Assert.True(decision.ShouldAlert);
    }

    // ---- 连续超阈时长 ----

    /// <summary>按 250 ms 节拍推进判定（模拟真实采样，避免触发 SustainedDurationTracker 的 MaxGap 中断），返回期间是否曾开窗。</summary>
    private static bool AnyWindowOpened(HotkeyConfirmDecisionSource source, double averageDb, DateTime startUtc, TimeSpan span)
    {
        var step = TimeSpan.FromMilliseconds(250);
        for (var t = TimeSpan.Zero; t <= span; t += step)
        {
            source.Decide(Context(averageDb), startUtc + t);
            if (source.IsWindowOpen) return true;
        }

        return false;
    }

    [Fact]
    public void Decide_Should_NotOpenWindow_BeforeSustainDurationElapsed()
    {
        var source = CreateSource();
        source.SustainThreshold = TimeSpan.FromSeconds(5);

        Assert.False(AnyWindowOpened(source, 120.0, Now, TimeSpan.FromSeconds(4)));
        // 未满足持续性要求时仍应显示"超阈值"，否则状态点与读数自相矛盾
        Assert.True(source.IsTriggerActive);
    }

    [Fact]
    public void Decide_Should_OpenWindow_OnceSustainDurationElapsed()
    {
        var source = CreateSource();
        source.SustainThreshold = TimeSpan.FromSeconds(5);

        Assert.True(AnyWindowOpened(source, 120.0, Now, TimeSpan.FromSeconds(6)));
    }

    [Fact]
    public void Decide_Should_OpenWindowImmediately_WhenSustainThresholdIsZero()
    {
        var source = CreateSource();
        source.SustainThreshold = TimeSpan.Zero;

        source.Decide(Context(120.0), Now);

        Assert.True(source.IsWindowOpen);
    }

    // ---- 探测与观察（P1 两段式） ----

    [Fact]
    public void WouldAlert_Should_BeTrue_OnlyWhileWindowOpenWithConfirmedKey()
    {
        var source = CreateSource();
        Assert.False(source.WouldAlert(Context(120.0), Now));

        // 开窗但未确认：不满足提醒条件
        source.Decide(Context(120.0), Now);
        Assert.False(source.WouldAlert(Context(120.0), Now.AddSeconds(1)));

        source.HandleKeyPress(KeyName, HotkeyModifiers.None, Now.AddSeconds(1));
        Assert.True(source.WouldAlert(Context(120.0), Now.AddSeconds(1)));
    }

    [Fact]
    public void WouldAlert_Should_NotMutateWindowState()
    {
        var source = CreateSource();
        source.Decide(Context(120.0), Now);

        // 即使已越过窗口截止时间，探测也不得关窗（状态推进只能由 Decide/Observe 完成）
        source.WouldAlert(Context(120.0), Now + Window + TimeSpan.FromSeconds(1));

        Assert.True(source.IsWindowOpen);
    }

    [Fact]
    public void Observe_Should_ConsumeConfirmation_WithoutAlerting()
    {
        var source = CreateSource(cooldown: TimeSpan.FromMinutes(5));
        source.Decide(Context(120.0), Now);
        source.HandleKeyPress(KeyName, HotkeyModifiers.None, Now.AddSeconds(1));

        var observed = source.Observe(Context(120.0), Now.AddSeconds(1));

        // 未被选为目标源：确认按"已给过一次机会"落地（关窗 + 写冷却），但不发提醒
        Assert.False(observed.ShouldAlert);
        Assert.False(source.IsWindowOpen);
        Assert.Equal(Now.AddSeconds(1).AddMinutes(5), source.NextAlertTimeUtc);
    }
}

/// <summary>
/// 回落窗口（<see cref="HotkeyConfirmDecisionSource.FallWindow"/>）：窗口开启期间噪声自行停止时
/// 提前关窗且不写冷却，避免"噪声早就没了还空转满整个窗口、再白吃一次冷却"。
/// </summary>
public class HotkeyFallWindowTests
{
    private const double Threshold = 100.0;
    private const string KeyName = "F5";

    private static readonly DateTime Start = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly TimeSpan Window = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan Cooldown = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan Tick = TimeSpan.FromMilliseconds(250);

    private static AlertContext Context(double averageDb) => new(averageDb, averageDb);

    /// <summary>按真实采样节拍推进到 target 时刻，逐拍喂入给定分贝值。</summary>
    private static AlertDecision Advance(
        HotkeyConfirmDecisionSource source, DateTime from, DateTime target, double db)
    {
        var last = default(AlertDecision);
        for (var t = from + Tick; t <= target; t += Tick)
        {
            last = source.Decide(Context(db), t);
        }

        return last;
    }

    private static HotkeyConfirmDecisionSource CreateSource(TimeSpan fallWindow, TimeSpan? cooldown = null)
        => new(Threshold, new HotkeyDefinition(KeyName, HotkeyModifiers.None), Window, cooldown ?? Cooldown)
        {
            IsEnabled = true,
            FallWindow = fallWindow,
        };

    [Fact]
    public void FallWindow_Should_CloseWindow_WhenQuietLongerThanFallWindow()
    {
        var source = CreateSource(TimeSpan.FromSeconds(5));
        var opened = Advance(source, Start, Start + Tick, 150.0);
        Assert.True(source.IsWindowOpen);

        // 静默 6 秒 > 回落窗口 5 秒：应提前关窗
        Advance(source, Start + Tick, Start + TimeSpan.FromSeconds(6), 10.0);

        Assert.False(source.IsWindowOpen);
    }

    [Fact]
    public void FallWindow_Should_KeepWindowOpen_WhenQuietShorterThanFallWindow()
    {
        var source = CreateSource(TimeSpan.FromSeconds(5));
        Advance(source, Start, Start + Tick, 150.0);
        Assert.True(source.IsWindowOpen);

        // 静默 2 秒 ≤ 回落窗口：窗口应仍然开着（容忍短暂回落）
        Advance(source, Start + Tick, Start + TimeSpan.FromSeconds(2), 10.0);

        Assert.True(source.IsWindowOpen);
    }

    [Fact]
    public void FallWindow_Should_NotWriteCooldown_WhenClosedByFall()
    {
        var source = CreateSource(TimeSpan.FromSeconds(5));
        Advance(source, Start, Start + Tick, 150.0);

        // 静默超过回落窗口 → 提前关窗且不写冷却
        var quietEnd = Start + TimeSpan.FromSeconds(6);
        Advance(source, Start + Tick, quietEnd, 10.0);
        Assert.False(source.IsWindowOpen);

        // 立刻再次超阈：若写过冷却就不会开窗；此处应当能重新开窗
        source.Decide(Context(150.0), quietEnd + Tick);
        Assert.True(source.IsWindowOpen);
    }

    [Fact]
    public void FallWindow_Should_BehaveLikeBefore_WhenDisabled()
    {
        var source = CreateSource(TimeSpan.Zero);
        Advance(source, Start, Start + Tick, 150.0);

        // 回落窗口关闭时，静默不关窗，仍由超时路径负责
        Advance(source, Start + Tick, Start + TimeSpan.FromSeconds(6), 10.0);
        Assert.True(source.IsWindowOpen);

        // 超过窗口超时（10 秒）后才关窗并写冷却
        Advance(source, Start + TimeSpan.FromSeconds(6), Start + TimeSpan.FromSeconds(11), 10.0);
        Assert.False(source.IsWindowOpen);

        // 已写冷却：立刻再超阈不应开窗
        source.Decide(Context(150.0), Start + TimeSpan.FromSeconds(11) + Tick);
        Assert.False(source.IsWindowOpen);
    }

    [Fact]
    public void FallWindow_Should_NotKeepStaleTimer_WhenWindowCancelledThenReopened()
    {
        var source = CreateSource(TimeSpan.FromSeconds(5));
        Advance(source, Start, Start + Tick, 150.0);

        // 静默 3 秒（未达回落窗口）
        var quiet = Start + TimeSpan.FromSeconds(4);
        Advance(source, Start + Tick, quiet, 10.0);

        // 闸门作废窗口
        source.CancelWindow();
        Assert.False(source.IsWindowOpen);

        // 重新开窗后，先前的回落计时不得残留：再静默 3 秒（累计 6 秒）也不该立刻关窗
        source.Decide(Context(10.0), quiet + Tick);
        Assert.False(source.IsWindowOpen);

        source.Decide(Context(150.0), quiet + Tick + Tick);
        Assert.True(source.IsWindowOpen);

        Advance(source, quiet + Tick + Tick, quiet + Tick + Tick + TimeSpan.FromSeconds(3), 10.0);
        Assert.True(source.IsWindowOpen);
    }
}
