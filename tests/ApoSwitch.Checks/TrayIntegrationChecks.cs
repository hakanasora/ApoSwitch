using System.Reflection;
using ApoSwitch;
using ApoSwitch.Core;

internal static partial class Checks
{
    private static void TrayIntegrationChecks()
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        string directory = Path.Combine(root, "tray-integration");
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "config.txt");
        string one = Path.Combine(directory, "One.txt"), three = Path.Combine(directory, "Three.txt");
        File.WriteAllText(one, "Include: Nested.txt\n");
        File.WriteAllText(three, "# unchanged nested content\n");
        File.WriteAllText(path, "Include: One.txt\n# Include: Two.txt\n# Include: Three.txt\n");
        var store = new SettingsStore(Path.Combine(directory, "settings.json"));
        store.Save(new UserSettings { ConfigFilePath = path, CyclePresetIds = [one, three] });
        var workspace = new ConfigWorkspace(store, () => throw new Exception("测试不应读取真实APO注册表。"));
        var device = new MutableDeviceSource();
        using var context = new TrayApplication(_ => device, configuration: workspace);
        var icon = (NotifyIcon)typeof(TrayApplication).GetField("tray", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(context)!;
        Assert(icon.Text.StartsWith("One") && icon.Text.Contains("96 kHz") && workspace.Document!.Presets.Count(p => p.IsEnabled) == 1,
            "托盘上下文启动只读取隔离配置并显示当前项和采样率");
        byte[] nested = File.ReadAllBytes(one);

        void DoubleClick()
        {
            var mouse = new MouseEventArgs(MouseButtons.Left, 2, 0, 0, 0);
            typeof(NotifyIcon).GetMethod("OnMouseDoubleClick", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(icon, [mouse]);
            typeof(NotifyIcon).GetMethod("OnMouseUp", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(icon, [mouse]);
        }

        DoubleClick();
        Assert(workspace.Document!.Presets.Single(p => p.IsEnabled).Id == three && icon.Text.StartsWith("Three"),
            "真实托盘双击事件只启用下一循环成员并刷新提示");
        Assert(device.RefreshCount == 1, "一次双击不重复查询设备状态");
        Assert(File.ReadAllBytes(one).SequenceEqual(nested), "托盘切换不改动被包含文件内容");

        byte[] active = File.ReadAllBytes(path);
        device.Set(DeviceAvailability.NotInstalled);
        Application.DoEvents();
        DoubleClick();
        Assert(File.ReadAllBytes(path).SequenceEqual(active) && icon.Text.StartsWith("当前设备不适用"),
            "不适用设备的真实双击事件不修改配置");
        device.Set(DeviceAvailability.Installed);
        Application.DoEvents();
        DoubleClick();
        Assert(workspace.Document!.Presets.Single(p => p.IsEnabled).Id == one, "设备恢复后双击继续按原循环顺序切换");

        workspace.ToggleCycle(one);
        workspace.ToggleCycle(three);
        byte[] emptyCycle = File.ReadAllBytes(path);
        DoubleClick();
        Assert(File.ReadAllBytes(path).SequenceEqual(emptyCycle), "真实托盘空循环不写入");

        var switchSampleRate = typeof(TrayApplication).GetMethod("SwitchSampleRate", BindingFlags.Instance | BindingFlags.NonPublic,
            [typeof(AudioFormat), typeof(string)])!;
        var rate192 = device.Current.AudioFormats.SupportedFormats.Single(f => f.SampleRateHz == 192000);
        switchSampleRate.Invoke(context, [rate192, null]);
        Assert(device.SetFormatCount == 1 && device.Current.AudioFormats.Current == rate192 && icon.Text.Contains("192 kHz"),
            "托盘采样率切换更新设备格式并刷新托盘提示");
        switchSampleRate.Invoke(context, [rate192, null]);
        Assert(device.SetFormatCount == 1, "重复选择当前已激活采样率为无操作");
        var rate48 = new AudioFormat(48000, 32, 32, 2, 3);
        switchSampleRate.Invoke(context, [rate48, "other-endpoint"]);
        Assert(device.SetFormatCount == 1 && device.Current.AudioFormats.Current == rate192,
            "默认播放设备在菜单打开期间切换后，拒绝将旧设备采样率应用到新设备");
        device.Set(DeviceAvailability.NotInstalled);
        Application.DoEvents();
        switchSampleRate.Invoke(context, [rate48, null]);
        Assert(device.SetFormatCount == 1, "未安装APO设备上采样率切换不执行");

        context.Dispose();
        context.Dispose();
        Application.DoEvents();
        Assert(device.DisposeCount == 1, "托盘上下文重复退出只释放一次设备源");
    }

    private sealed class MutableDeviceSource : IDeviceStateSource
    {
        private static readonly AudioFormat[] Formats =
        [
            new(48000, 32, 32, 2, 3),
            new(96000, 32, 32, 2, 3),
            new(192000, 32, 32, 2, 3)
        ];
        private AudioFormat activeFormat = Formats[1];
        public DeviceState Current { get; private set; } = new(DeviceAvailability.Installed, "隔离测试设备", "test-endpoint",
            SampleRates: new SampleRateSnapshot(Formats[1], Formats, SampleRateProbeStatus.Ready));
        public event EventHandler? Changed;
        public int RefreshCount { get; private set; }
        public int SetFormatCount { get; private set; }
        public int DisposeCount { get; private set; }
        public void Set(DeviceAvailability state)
        {
            var sampleRates = state == DeviceAvailability.Installed
                ? new SampleRateSnapshot(activeFormat, Formats, SampleRateProbeStatus.Ready)
                : SampleRateSnapshot.Empty;
            Current = new(state, "隔离测试设备", state == DeviceAvailability.NoDevice ? null : "test-endpoint", SampleRates: sampleRates);
            Changed?.Invoke(this, EventArgs.Empty);
        }
        public void Refresh() => RefreshCount++;
        public bool SetAudioFormat(AudioFormat format)
        {
            if (!Current.CanApply || AudioFormatSelector.IsSameDeviceFormat(format, activeFormat))
                return false;
            SetFormatCount++;
            activeFormat = format;
            Current = Current with { SampleRates = new SampleRateSnapshot(activeFormat, Formats, SampleRateProbeStatus.Ready) };
            Changed?.Invoke(this, EventArgs.Empty);
            return true;
        }
        public void Dispose() => DisposeCount++;
    }
}
