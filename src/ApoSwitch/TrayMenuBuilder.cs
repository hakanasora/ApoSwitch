using ApoSwitch.Core;

namespace ApoSwitch;

internal static class TrayMenuBuilder
{
    public static IReadOnlyList<MenuEntry> Build(DeviceState device, ConfigDocument? config, string? configError,
        UserSettings? settings, bool debug, bool autoStart, Action<string> apply, Func<string, bool> toggleCycle,
        Action toggleAutoStart, Action exit, Action chooseConfigFile, Action restoreAutomaticConfig,
        Action<AudioFormat>? switchSampleRate = null)
    {
        var entries = new List<MenuEntry> { new(debug ? "APO 切换器 · 调试模式" : "APO 切换器", false), MenuEntry.Separator };
        if (!device.CanApply || configError is not null)
        {
            entries.Add(new(!device.CanApply ? device.StatusText : "无法读取 config.txt", false));
            string name = !string.IsNullOrWhiteSpace(device.Name) ? device.Name
                : device.Availability == DeviceAvailability.NoDevice ? "无播放设备" : "未知设备";
            entries.Add(new("设备：" + name, false));
            if (device.Availability == DeviceAvailability.Error && !string.IsNullOrWhiteSpace(device.Detail))
                entries.Add(new(SingleLineDetail(device.Detail), false));
            if (!device.CanApply && configError is not null) entries.Add(new("无法读取 config.txt", false));
            if (configError is not null)
                entries.Add(new(SingleLineDetail(configError), false));
            entries.Add(MenuEntry.Separator);
        }
        var presets = config?.Presets ?? [];
        foreach (var preset in presets)
        {
            string id = preset.Id;
            entries.Add(new(preset.Name, device.CanApply && configError is null, preset.IsEnabled, () => apply(id)));
        }
        if (presets.Count == 0) entries.Add(new("未找到一级配置", false));
        entries.Add(MenuEntry.Separator);
        entries.Add(new("采样率", Enabled: false));
        entries.Add(BuildSampleRateEntry(device, switchSampleRate));
        entries.Add(MenuEntry.Separator);
        var cycleEntries = presets.Select(p => new MenuEntry(p.Name, Checked: settings?.Contains(p.Id) == true,
            ToggleChecked: () => toggleCycle(p.Id))).ToList();
        if (cycleEntries.Count == 0) cycleEntries.Add(new("未找到一级配置", false));
        entries.Add(new("循环以下配置", Children: cycleEntries));
        entries.Add(MenuEntry.Separator);
        string locationText = settings?.ConfigFilePath is null && config is not null && configError is null
            ? "配置文件已自动识别" : "配置文件位置";
        entries.Add(new(locationText, Children:
        [
            new("手动配置 config.txt…", Action: chooseConfigFile),
            new("恢复自动定位", Enabled: settings?.ConfigFilePath is not null, Action: restoreAutomaticConfig)
        ]));
        entries.Add(MenuEntry.Separator);
        entries.Add(new("开机自启动", Checked: autoStart, Action: toggleAutoStart));
        entries.Add(new("退出", Action: exit));
        return entries;
    }

    private static MenuEntry BuildSampleRateEntry(DeviceState device, Action<AudioFormat>? switchSampleRate)
    {
        if (!device.CanApply)
            return new(device.StatusText, Enabled: false, Children: [new(device.StatusText, false)]);

        var formats = device.AudioFormats;
        var current = formats.Current;
        string rowText = BuildSampleRateRowText(current);

        if (formats.SupportedFormats.Count > 0)
        {
            var children = formats.SupportedFormats.Select(format =>
            {
                var selected = format;
                return new MenuEntry(
                    format.Label,
                    Enabled: true,
                    Checked: AudioFormatSelector.IsActiveFormat(format, current),
                    Action: switchSampleRate is null ? null : () => switchSampleRate(selected));
            }).ToList();
            return new(rowText, Enabled: true, Children: children);
        }

        string statusText = formats.Status switch
        {
            SampleRateProbeStatus.Probing => "正在检测支持的采样率…",
            SampleRateProbeStatus.DeviceInUse => "设备正被独占使用，暂无法检测",
            _ => "未检测到可切换的采样率"
        };
        return new(rowText, Enabled: true, Children: [new(statusText, false)]);
    }

    private static string BuildSampleRateRowText(AudioFormat? current)
    {
        if (current is null) return "未检测到采样率";
        if (current.IsMixFormatFallback) return current.SampleRateLabel;
        return current.Label;
    }

    private static string SingleLineDetail(string text)
    {
        string detail = text.Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ');
        return detail.Length > 140 ? detail[..139] + "…" : detail;
    }
}
