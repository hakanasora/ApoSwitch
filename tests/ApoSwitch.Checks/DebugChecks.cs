using System.Text.Json;
using ApoSwitch.Core;
using ApoSwitch.DeviceDebug;

internal static partial class Checks
{
    private static async Task DebugChecks()
    {
        await using var source = new DebugDeviceStateSource(new TestDeviceSource());
        using (var connection = await DebugConnection.ConnectAsync())
        {
            foreach (var state in Enum.GetValues<DeviceAvailability>())
            {
                var reply = await connection.SendAsync(JsonSerializer.Serialize(new DeviceDebugMessage(state.ToString(), "模拟设备")));
                Assert(reply.Ok && source.Current.Availability == state && source.Current.IsSimulated
                    && source.Current.CanApply == (state == DeviceAvailability.Installed), "管道状态及切换门控：" + state);
                if (state != DeviceAvailability.Installed)
                {
                    Assert(source.Current.AudioFormats.SupportedFormats.Count == 0
                        && !source.SetAudioFormat(new AudioFormat(48000, 32, 32, 2, 3)),
                        "不可用或未安装APO的模拟设备不提供也不执行采样率切换：" + state);
                }
            }
            var installedReply = await connection.SendAsync(JsonSerializer.Serialize(
                new DeviceDebugMessage("Installed", "模拟DAC", SampleRateHz: 96000, SupportedSampleRatesHz: [44100, 96000, 192000])));
            Assert(installedReply.Ok && source.Current.AudioFormats.Current?.SampleRateHz == 96000
                && source.Current.AudioFormats.SupportedFormats.Count == 3, "模拟已安装设备携带当前与支持的采样率");
            var active96 = source.Current.AudioFormats.SupportedFormats.Single(f => f.SampleRateHz == 96000);
            var target192 = source.Current.AudioFormats.SupportedFormats.Single(f => f.SampleRateHz == 192000);
            Assert(!source.SetAudioFormat(active96), "模拟设备选择当前已激活采样率为无操作");
            Assert(source.SetAudioFormat(target192) && source.Current.AudioFormats.Current == target192,
                "模拟设备切换到支持的采样率并更新当前状态");
            bool rejectedUnsupported = false;
            try { source.SetAudioFormat(new AudioFormat(384000, 32, 32, 2, 3)); }
            catch (IOException) { rejectedUnsupported = true; }
            Assert(rejectedUnsupported, "模拟设备拒绝不支持的采样率");
            Assert(!(await connection.SendAsync("{\"State\":\"ActivatePreset\"}")).Ok, "模拟协议拒绝配置操作");
            Assert(!(await connection.SendAsync("{\"State\":\"Installed\",\"SampleRateHz\":-1}")).Ok, "模拟协议拒绝非法采样率");
            await connection.SendAsync(JsonSerializer.Serialize(new DeviceDebugMessage("Real")));
            Assert(!source.Current.IsSimulated && source.Current.Name == "真实设备", "恢复真实检测");
            await connection.SendAsync(JsonSerializer.Serialize(new DeviceDebugMessage("Installed")));
        }
        for (int i = 0; i < 30 && source.Current.IsSimulated; i++) await Task.Delay(30);
        Assert(!source.Current.IsSimulated, "模拟器断开清除覆盖");
    }
    private sealed class TestDeviceSource : IDeviceStateSource
    {
        public DeviceState Current => new(DeviceAvailability.NotInstalled, "真实设备");
        public event EventHandler? Changed { add { } remove { } }
        public void Refresh() { }
        public bool SetAudioFormat(AudioFormat format) => false;
        public void Dispose() { }
    }
}
