using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using ApoSwitch.Core;

namespace ApoSwitch.DeviceDebug;

/// <summary>Only constructed by the separate ApoSwitch.Debug host.</summary>
public sealed class DebugDeviceStateSource : IDeviceStateSource, IAsyncDisposable
{
    private readonly IDeviceStateSource real;
    private readonly CancellationTokenSource stop = new();
    private readonly object gate = new();
    private readonly Task listener;
    private DeviceState? simulated;
    private string? listenerError;
    private bool disposed;
    public event EventHandler? Changed;
    public DeviceState Current
    {
        get
        {
            lock (gate) return simulated ?? (listenerError is null ? real.Current
                : new(DeviceAvailability.Error, real.Current.Name, Detail: "调试设备通道不可用：" + listenerError));
        }
    }

    public DebugDeviceStateSource(IDeviceStateSource real)
    {
        this.real = real;
        real.Changed += RealChanged;
        listener = Task.Run(ListenAsync);
    }
    private void RealChanged(object? sender, EventArgs e)
    {
        lock (gate) { if (disposed) return; }
        Changed?.Invoke(this, EventArgs.Empty);
    }
    public void Refresh()
    {
        lock (gate) { if (disposed) return; }
        real.Refresh();
    }
    public void RefreshForUser()
    {
        lock (gate) { if (disposed) return; }
        real.RefreshForUser();
    }
    public bool SetAudioFormat(AudioFormat format)
    {
        ArgumentNullException.ThrowIfNull(format);
        bool delegateToReal = false;
        lock (gate)
        {
            if (disposed) return false;
            if (simulated is null)
            {
                if (listenerError is not null) return false;
                delegateToReal = true;
            }
            else
            {
                if (!simulated.CanApply) return false;
                if (AudioFormatSelector.IsSameDeviceFormat(format, simulated.AudioFormats.Current))
                    return false;
                if (!simulated.AudioFormats.SupportedFormats.Any(option => option == format))
                    throw new IOException("模拟设备不支持所选采样率格式。");
                simulated = simulated with
                {
                    SampleRates = new SampleRateSnapshot(format, simulated.AudioFormats.SupportedFormats, SampleRateProbeStatus.Ready)
                };
            }
        }
        if (delegateToReal) return real.SetAudioFormat(format);
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }
    private void SetOverride(DeviceState? value)
    {
        lock (gate)
        {
            if (disposed || simulated == value) return;
            simulated = value;
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }
    private void SetListenerError(string? value)
    {
        lock (gate)
        {
            if (disposed || listenerError == value) return;
            listenerError = value;
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private async Task ListenAsync()
    {
        try { await ListenConnectionsAsync().ConfigureAwait(false); }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception ex) { SetListenerError(ex.Message); }
        finally { SetOverride(null); }
    }

    private async Task ListenConnectionsAsync()
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                using var server = new NamedPipeServerStream(DeviceDebugProtocol.PipeName, PipeDirection.InOut, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                SetListenerError(null);
                await server.WaitForConnectionAsync(stop.Token);
                using var reader = new StreamReader(server, Encoding.UTF8, false, 1024, true);
                using var writer = new StreamWriter(server, new UTF8Encoding(false), 1024, true) { AutoFlush = true };
                while (!stop.IsCancellationRequested && server.IsConnected)
                {
                    string? line = await DeviceDebugProtocol.ReadLineAsync(reader, stop.Token);
                    if (line is null) break;
                    DeviceDebugReply reply;
                    try
                    {
                        var message = JsonSerializer.Deserialize<DeviceDebugMessage>(line)
                            ?? throw new InvalidDataException("缺少设备状态。");
                        if (message.State == "Real") SetOverride(null);
                        else if (Enum.TryParse<DeviceAvailability>(message.State, false, out var state) && Enum.IsDefined(state))
                        {
                            var sampleRates = state == DeviceAvailability.Installed
                                ? BuildSimulatedSampleRates(message)
                                : SampleRateSnapshot.Empty;
                            SetOverride(new(state, message.DeviceName ?? "模拟播放设备",
                                EndpointId: state == DeviceAvailability.NoDevice ? null : "simulated-endpoint",
                                IsSimulated: true, SampleRates: sampleRates));
                        }
                        else throw new InvalidDataException("未知设备状态。");
                        reply = new(true, Current.StatusText);
                    }
                    catch (Exception ex) when (ex is JsonException or InvalidDataException)
                    { reply = new(false, ex.Message); }
                    await writer.WriteLineAsync(JsonSerializer.Serialize(reply).AsMemory(), stop.Token);
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { break; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                SetListenerError(ex.Message);
                await Task.Delay(150, stop.Token);
            }
            finally { SetOverride(null); }
        }
    }

    private static readonly int[] DefaultSimulatedRatesHz =
        [44100, 48000, 88200, 96000, 176400, 192000, 352800, 384000];

    private static SampleRateSnapshot BuildSimulatedSampleRates(DeviceDebugMessage message)
    {
        if (message.SampleRateHz is int requestedRate && requestedRate is < 8000 or > 1_000_000)
            throw new InvalidDataException("模拟采样率超出有效范围。");
        int[] rawRates = message.SupportedSampleRatesHz ?? DefaultSimulatedRatesHz;
        if (rawRates.Length > 32 || rawRates.Any(rate => rate is < 8000 or > 1_000_000))
            throw new InvalidDataException("模拟支持的采样率列表无效。");

        var supported = AudioFormatSelector.SelectHighestBitDepthPerSampleRate(
            rawRates.Select(rate => new AudioFormat(rate, 32, 32, 2, AudioFormat.DefaultChannelMask(2))));
        int? currentRate = message.SampleRateHz
            ?? (supported.Any(f => f.SampleRateHz == 96000) ? 96000 : supported.FirstOrDefault()?.SampleRateHz);
        AudioFormat? current = currentRate is int rateHz
            ? supported.FirstOrDefault(f => f.SampleRateHz == rateHz)
              ?? new AudioFormat(rateHz, 32, 32, 2, AudioFormat.DefaultChannelMask(2))
            : null;
        var status = supported.Count > 0 ? SampleRateProbeStatus.Ready : SampleRateProbeStatus.Unavailable;
        return new SampleRateSnapshot(current, supported, status);
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            simulated = null;
        }
        stop.Cancel();
        real.Changed -= RealChanged;
        try { real.Dispose(); }
        finally
        {
            // Observe completion and release the token without blocking the UI thread on its listener.
            _ = listener.ContinueWith(task => { _ = task.Exception; stop.Dispose(); },
                CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
    }

    public async ValueTask DisposeAsync()
    {
        Dispose();
        await listener.ConfigureAwait(false);
    }
}
