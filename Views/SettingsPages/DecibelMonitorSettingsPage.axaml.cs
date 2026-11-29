using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using Avalonia.Interactivity;
using ClassIsland.Core.Abstractions.Controls;
using ClassIsland.Core.Attributes;
using ClassIsland.Core.Controls;
using ClassIsland.Core.Enums.SettingsWindow;
using ClassIsland.Shared;
using Decibel_Monitor.Alerting;
using Decibel_Monitor.Measurement;
using Decibel_Monitor.Models;
using Decibel_Monitor.Services;
using KeyboardCapture.Abstractions;

namespace Decibel_Monitor.Views.SettingsPages;

/// <summary>判定源优先级列表中的一项（视图模型，仅供设置页列表展示与排序）。</summary>
/// <param name="Id">判定源标识（写回设置用）。</param>
/// <param name="DisplayName">判定源显示名。</param>
/// <param name="Description">判定源简要说明。</param>
public sealed record AlertSourcePriorityItem(string Id, string DisplayName, string Description);

/// <summary>
/// Decibel_Monitor 插件设置页（与其他设置项同层级）。
/// 承载插件全局配置、提醒判定源设置与设备诊断。
/// </summary>
[SettingsPageInfo(
    "Decibel_Monitor.PluginSettings",
    "Decibel_Monitor",
    "\uEB88",
    "\uEB88",
    category: SettingsPageCategory.External)]
public partial class DecibelMonitorSettingsPage : SettingsPageBase
{
    private readonly AudioPeakMeter? _audioPeakMeter;
    private readonly AlertDecisionCoordinator? _coordinator;

    /// <summary>
    /// 插件全局设置（用于绑定采样偏好与各判定源设置）。
    /// </summary>
    public DecibelMonitorGlobalSettings GlobalSettings { get; }

    /// <summary>
    /// 判定源优先级列表（按设置中的顺序排列，可经“上移/下移”调整）。
    /// </summary>
    public ObservableCollection<AlertSourcePriorityItem> PriorityItems { get; } = new();

    /// <summary>
    /// KeyboardCapture 插件是否可用（不可用时禁用“热键确认”判定源的全部设置项）。
    /// </summary>
    public bool KeyboardCaptureAvailable { get; }

    /// <summary>
    /// 是否显示「确认热键为空」警告：热键源已启用但键名空白时，筛选窗口永远不会开启。
    /// </summary>
    public bool ShowHotkeyKeyEmptyWarning =>
        GlobalSettings.HotkeySourceEnabled && string.IsNullOrWhiteSpace(GlobalSettings.HotkeyKey);

    /// <summary>
    /// 刷新两条热键相关警告的显隐。
    /// </summary>
    /// <remarks>
    /// <see cref="SettingsPageBase"/> 派生自 <c>AvaloniaObject</c>，没有可用于计算属性重新求值的
    /// 普通属性通知入口（<c>OnPropertyChanged</c> 只接受 <c>AvaloniaPropertyChangedEventArgs</c>），
    /// 因此这里直接控制控件的 <c>IsVisible</c>，效果等价且不依赖绑定通知链。
    /// </remarks>
    private void RefreshHotkeyWarnings()
    {
        if (TextHotkeyKeyEmptyWarning is not null)
        {
            TextHotkeyKeyEmptyWarning.IsVisible = ShowHotkeyKeyEmptyWarning;
        }

        // 钩子不可用警告另受 KeyboardCaptureAvailable 约束，XAML 绑定的基础可见性保持不变，
        // 此处仅叠加「热键源已启用」这一条件，避免未启用时也无谓提示。
        if (TextHotkeyHookWarning is not null && !KeyboardCaptureAvailable)
        {
            TextHotkeyHookWarning.IsVisible = GlobalSettings.HotkeySourceEnabled;
        }
    }

    /// <summary>
    /// 确认热键的候选键名（供设置页下拉选择）。
    /// </summary>
    /// <remarks>
    /// 键名取自 KeyboardCapture 契约里的 <see cref="KeyboardKeys"/> 字符串常量（该契约没有键名枚举，
    /// 无法用 <c>Enum.GetValues</c> 生成）。只列常用键；若设置里的当前值不在清单内（旧版本允许手输，
    /// 可能是小键盘或媒体键），由 <see cref="BuildHotkeyKeyOptions"/> 把该值插入首位保留。
    /// </remarks>
    public ObservableCollection<string> HotkeyKeyOptions { get; } = new();

    /// <summary>下拉里的常用键，按“功能键 → 字母 → 数字 → 编辑与导航键”分组排列。</summary>
    private static readonly string[] CommonHotkeyKeys =
    {
        // 功能键
        KeyboardKeys.F1, KeyboardKeys.F2, KeyboardKeys.F3, KeyboardKeys.F4, KeyboardKeys.F5,
        KeyboardKeys.F6, KeyboardKeys.F7, KeyboardKeys.F8, KeyboardKeys.F9, KeyboardKeys.F10,
        KeyboardKeys.F11, KeyboardKeys.F12, KeyboardKeys.F13, KeyboardKeys.F14, KeyboardKeys.F15,
        KeyboardKeys.F16, KeyboardKeys.F17, KeyboardKeys.F18, KeyboardKeys.F19, KeyboardKeys.F20,
        KeyboardKeys.F21, KeyboardKeys.F22, KeyboardKeys.F23, KeyboardKeys.F24,

        // 字母键
        KeyboardKeys.A, KeyboardKeys.B, KeyboardKeys.C, KeyboardKeys.D, KeyboardKeys.E,
        KeyboardKeys.F, KeyboardKeys.G, KeyboardKeys.H, KeyboardKeys.I, KeyboardKeys.J,
        KeyboardKeys.K, KeyboardKeys.L, KeyboardKeys.M, KeyboardKeys.N, KeyboardKeys.O,
        KeyboardKeys.P, KeyboardKeys.Q, KeyboardKeys.R, KeyboardKeys.S, KeyboardKeys.T,
        KeyboardKeys.U, KeyboardKeys.V, KeyboardKeys.W, KeyboardKeys.X, KeyboardKeys.Y,
        KeyboardKeys.Z,

        // 主键盘数字键
        KeyboardKeys.Digit0, KeyboardKeys.Digit1, KeyboardKeys.Digit2, KeyboardKeys.Digit3,
        KeyboardKeys.Digit4, KeyboardKeys.Digit5, KeyboardKeys.Digit6, KeyboardKeys.Digit7,
        KeyboardKeys.Digit8, KeyboardKeys.Digit9,

        // 编辑与导航键
        KeyboardKeys.Space, KeyboardKeys.Enter, KeyboardKeys.Escape, KeyboardKeys.Tab,
        KeyboardKeys.Backspace, KeyboardKeys.Delete, KeyboardKeys.Insert, KeyboardKeys.Home,
        KeyboardKeys.End, KeyboardKeys.PageUp, KeyboardKeys.PageDown, KeyboardKeys.ArrowUp,
        KeyboardKeys.ArrowDown, KeyboardKeys.ArrowLeft, KeyboardKeys.ArrowRight,
    };

    /// <summary>
    /// 供 XAML 资源加载器 / 设计器使用的默认构造。
    /// </summary>
    public DecibelMonitorSettingsPage() : this(new DecibelMonitorSettingsService(null), null, null)
    {
    }

    public DecibelMonitorSettingsPage(
        DecibelMonitorSettingsService settingsService,
        AudioPeakMeter? audioPeakMeter = null,
        AlertDecisionCoordinator? coordinator = null)
    {
        InitializeComponent();
        GlobalSettings = settingsService.Settings;
        _audioPeakMeter = audioPeakMeter;
        _coordinator = coordinator;
        KeyboardCaptureAvailable = IAppHost.TryGetService<IKeyboardCaptureService>() is not null;

        // 热键源启用状态或键名变化时刷新警告显隐（无定时器，纯属性通知）。
        GlobalSettings.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(DecibelMonitorGlobalSettings.HotkeySourceEnabled)
                or nameof(DecibelMonitorGlobalSettings.HotkeyKey))
            {
                RefreshHotkeyWarnings();
            }
        };

        DataContext = this;
        BuildHotkeyKeyOptions();
        RebuildPriorityItems();
        RefreshDefaultDeviceText();
        RefreshMagnificationText();
        RefreshHotkeyWarnings();
    }

    /// <summary>
    /// 重建确认热键下拉的候选项。
    /// </summary>
    /// <remarks>
    /// 必须保证设置值一定能在清单里找到：<c>ComboBox.SelectedItem</c> 与设置双向绑定时，
    /// 若当前值不在候选项内，控件匹配不到项会把选中项置空并写回设置，导致键名被静默清空
    /// ——而键名为空时热键永远无法命中、筛选窗口永不打开。因此把清单外的存量值插到首位。
    /// </remarks>
    private void BuildHotkeyKeyOptions()
    {
        HotkeyKeyOptions.Clear();

        var current = GlobalSettings.HotkeyKey;
        if (!string.IsNullOrWhiteSpace(current) && !CommonHotkeyKeys.Contains(current))
        {
            HotkeyKeyOptions.Add(current);
        }

        foreach (var key in CommonHotkeyKeys)
        {
            HotkeyKeyOptions.Add(key);
        }
    }

    /// <summary>
    /// 按设置中的优先级顺序重建列表；设置中未列出的判定源按仲裁模块的顺序追加到末尾。
    /// </summary>
    private void RebuildPriorityItems()
    {
        PriorityItems.Clear();
        if (_coordinator is null) return;

        var sources = _coordinator.Sources;
        var ordered = new List<IAlertDecisionSource>();
        foreach (var id in GlobalSettings.SourcePriorityOrder ?? new List<string>())
        {
            var matched = sources.FirstOrDefault(s => s.Id == id);
            if (matched is not null && ordered.All(o => o.Id != matched.Id)) ordered.Add(matched);
        }

        foreach (var source in sources)
        {
            if (ordered.All(o => o.Id != source.Id)) ordered.Add(source);
        }

        foreach (var source in ordered)
        {
            PriorityItems.Add(new AlertSourcePriorityItem(source.Id, source.DisplayName, source.Description));
        }
    }

    /// <summary>把列表当前顺序写回设置（运行时编排服务会在下一拍应用到仲裁模块）。</summary>
    private void SavePriorityOrder()
    {
        GlobalSettings.SourcePriorityOrder = PriorityItems.Select(i => i.Id).ToList();
    }

    /// <summary>"上移"按钮：把选中判定源的优先级提高一位。</summary>
    public void On_MovePriorityUp(object? sender, RoutedEventArgs e) => MovePriority(-1);

    /// <summary>"下移"按钮：把选中判定源的优先级降低一位。</summary>
    public void On_MovePriorityDown(object? sender, RoutedEventArgs e) => MovePriority(1);

    private void MovePriority(int offset)
    {
        var index = ListPriorityOrder.SelectedIndex;
        var target = index + offset;
        if (index < 0 || target < 0 || target >= PriorityItems.Count) return;

        PriorityItems.Move(index, target);
        ListPriorityOrder.SelectedIndex = target;
        SavePriorityOrder();
    }

    /// <summary>
    /// 刷新默认捕获设备描述文本。
    /// </summary>
    private void RefreshDefaultDeviceText()
    {
        try
        {
            var desc = _audioPeakMeter?.GetDefaultCaptureDeviceDescription();
            TextDefaultDevice.Text = string.IsNullOrWhiteSpace(desc)
                ? "（未发现可用的默认捕获设备）"
                : $"当前默认捕获设备：{desc}";
        }
        catch
        {
            TextDefaultDevice.Text = "（读取默认捕获设备失败）";
        }
    }

    /// <summary>
    /// 刷新当前全局放大倍数文本。
    /// </summary>
    private void RefreshMagnificationText()
    {
        TextMagnification.Text = $"{GlobalSettings.Magnification:F3}×";
    }

    /// <summary>
    /// 校准按钮：短暂采样一次默认麦克风，按全局参考 dB 计算并保存全局放大倍数。
    /// </summary>
    public async void On_Calibrate(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        try
        {
            if (_audioPeakMeter is null)
            {
                _ = CommonTaskDialogs.ShowDialog("校准失败", "采样服务不可用。");
                return;
            }

            float measuredLinear = await _audioPeakMeter
                .CaptureSamplePeakAsync(_audioPeakMeter.DefaultCaptureMs).ConfigureAwait(false);

            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (measuredLinear <= 0f)
                {
                    try
                    {
                        _ = CommonTaskDialogs.ShowDialog("校准结果",
                            "未检测到有效输入，无法完成校准。请确认麦克风已启用并有声源。");
                    }
                    catch { }
                    return;
                }

                double targetDb = GlobalSettings.ReferenceDecibel;
                double magnification = DecibelCalculator.CalculateMagnification(targetDb, measuredLinear);
                double adjustedLinear = measuredLinear * magnification;
                double adjustedDb = adjustedLinear > 0 ? 20.0 * Math.Log10(adjustedLinear) : double.NegativeInfinity;
                double measuredDb = measuredLinear > 0 ? 20.0 * Math.Log10(measuredLinear) : double.NegativeInfinity;

                GlobalSettings.Magnification = magnification;
                RefreshMagnificationText();

                try
                {
                    _ = CommonTaskDialogs.ShowDialog("校准结果",
                        $"测量线性值: {measuredLinear:F4}\n" +
                        $"测量 dBFS: {measuredDb:F1} dB\n" +
                        $"目标 dB (显示): {targetDb:F1} dB\n" +
                        $"目标 dBFS: {DecibelCalculator.DisplayDbToDbFs(targetDb):F1} dBFS\n" +
                        $"全局放大倍数: {magnification:F6}×\n" +
                        $"放大后 dBFS（验证）: {adjustedDb:F1} dBFS\n\n" +
                        "该校准对插件内所有组件生效。");
                }
                catch { }
            });
        }
        catch (Exception ex)
        {
            try { _ = CommonTaskDialogs.ShowDialog("校准失败", $"发生异常：{ex.Message}"); } catch { }
        }
    }

    /// <summary>
    /// "刷新设备"按钮点击事件。
    /// </summary>
    public void On_RefreshDevices(object? sender, RoutedEventArgs e)
    {
        RefreshDefaultDeviceText();
    }

    /// <summary>
    /// "捕获设备列表"按钮点击事件。
    /// </summary>
    public void On_ShowDevices(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (_audioPeakMeter is null)
            {
                _ = CommonTaskDialogs.ShowDialog("捕获设备列表", "采样服务不可用。");
                return;
            }

            var devices = _audioPeakMeter.GetCaptureDeviceDescriptions();
            var text = string.Join("\n", devices);
            _ = CommonTaskDialogs.ShowDialog("捕获设备列表",
                string.IsNullOrWhiteSpace(text) ? "（未发现可用捕获设备）" : text);
        }
        catch
        {
            /* 忽略诊断失败 */
        }
    }
}
