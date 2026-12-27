using System.Runtime.InteropServices;
using ApoSwitch.Core;
using Microsoft.Win32;

namespace ApoSwitch;

internal readonly struct ProbeCacheKey(string endpointId, int channels, uint channelMask) : IEquatable<ProbeCacheKey>
{
    public string EndpointId { get; } = endpointId;
    public int Channels { get; } = channels;
    public uint ChannelMask { get; } = channelMask;

    public bool Equals(ProbeCacheKey other) =>
        Channels == other.Channels
        && ChannelMask == other.ChannelMask
        && string.Equals(EndpointId, other.EndpointId, StringComparison.OrdinalIgnoreCase);

    public override bool Equals(object? obj) => obj is ProbeCacheKey other && Equals(other);

    public override int GetHashCode() =>
        HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(EndpointId), Channels, ChannelMask);

    public static bool operator ==(ProbeCacheKey left, ProbeCacheKey right) => left.Equals(right);
    public static bool operator !=(ProbeCacheKey left, ProbeCacheKey right) => !left.Equals(right);
}

internal sealed class SampleRateProbeCache(
    long deviceInUseCooldownMs = 30_000,
    long unavailableCooldownMs = 60_000,
    long userRetryCooldownMs = 2_000)
{
    private sealed record CacheEntry(IReadOnlyList<AudioFormat>? Formats, SampleRateProbeStatus Status, long TimestampMs);

    private readonly object gate = new();
    private readonly Dictionary<ProbeCacheKey, CacheEntry> entries = [];
    private readonly HashSet<ProbeCacheKey> inFlight = [];

    public SampleRateSnapshot Resolve(ProbeCacheKey key, AudioFormat currentFormat, long nowMs,
        out bool shouldStartProbe, bool allowEarlyRetry = false)
    {
        lock (gate)
        {
            if (entries.TryGetValue(key, out var entry) && entry.Status == SampleRateProbeStatus.Ready)
            {
                shouldStartProbe = false;
                return new SampleRateSnapshot(currentFormat, entry.Formats, SampleRateProbeStatus.Ready);
            }
            if (inFlight.Contains(key))
            {
                shouldStartProbe = false;
                return new SampleRateSnapshot(currentFormat, null, SampleRateProbeStatus.Probing);
            }
            if (entry is not null)
            {
                long cooldown = entry.Status == SampleRateProbeStatus.DeviceInUse
                    ? (allowEarlyRetry ? Math.Min(deviceInUseCooldownMs, userRetryCooldownMs) : deviceInUseCooldownMs)
                    : unavailableCooldownMs;
                if (nowMs - entry.TimestampMs < cooldown)
                {
                    shouldStartProbe = false;
                    return new SampleRateSnapshot(currentFormat, null, entry.Status);
                }
            }
            inFlight.Add(key);
            shouldStartProbe = true;
            return new SampleRateSnapshot(currentFormat, null, SampleRateProbeStatus.Probing);
        }
    }

    public void CompleteSuccess(ProbeCacheKey key, IReadOnlyList<AudioFormat> formats, long nowMs)
    {
        lock (gate)
        {
            inFlight.Remove(key);
            if (formats.Count > 0)
                entries[key] = new CacheEntry(formats, SampleRateProbeStatus.Ready, nowMs);
            else
                RecordFailureIfNotCached(key, SampleRateProbeStatus.Unavailable, nowMs);
        }
    }

    public void CompleteDeviceInUse(ProbeCacheKey key, long nowMs)
    {
        lock (gate)
        {
            inFlight.Remove(key);
            RecordFailureIfNotCached(key, SampleRateProbeStatus.DeviceInUse, nowMs);
        }
    }

    public void CompleteFailure(ProbeCacheKey key, long nowMs)
    {
        lock (gate)
        {
            inFlight.Remove(key);
            RecordFailureIfNotCached(key, SampleRateProbeStatus.Unavailable, nowMs);
        }
    }

    public void CancelInFlight(ProbeCacheKey key)
    {
        lock (gate) inFlight.Remove(key);
    }

    private void RecordFailureIfNotCached(ProbeCacheKey key, SampleRateProbeStatus status, long nowMs)
    {
        if (entries.TryGetValue(key, out var existing) && existing.Status == SampleRateProbeStatus.Ready)
            return;
        entries[key] = new CacheEntry(null, status, nowMs);
    }
}

public sealed class WindowsDeviceStateSource : IDeviceStateSource
{
    private readonly Action<Action> dispatch;
    private readonly SampleRateProbeCache probeCache = new();
    private readonly CancellationTokenSource probeCancellation = new();
    private readonly object lifecycleGate = new();
    private readonly HashSet<Task> activeProbes = [];
    private IMMDeviceEnumerator? enumerator;
    private NotificationClient? notifications;
    private volatile string? activeEndpointId;
    private int switchingFormat;
    private volatile bool disposed;

    public DeviceState Current { get; private set; } = new(DeviceAvailability.Error);
    public event EventHandler? Changed;

    public WindowsDeviceStateSource(Action<Action> dispatch)
    {
        this.dispatch = dispatch;
        Refresh();
    }

    public void Refresh() => RefreshCore(allowEarlyRetry: false);

    public void RefreshForUser() => RefreshCore(allowEarlyRetry: true);

    private void RefreshCore(bool allowEarlyRetry)
    {
        if (disposed) return;
        DeviceState state;
        try
        {
            var currentEnumerator = enumerator;
            if (currentEnumerator is null)
            {
                var candidate = (IMMDeviceEnumerator)new MMDeviceEnumeratorClass();
                var callback = new NotificationClient(OnDeviceEvent, OnPropertyChanged);
                try { Marshal.ThrowExceptionForHR(candidate.RegisterEndpointNotificationCallback(callback)); }
                catch { Marshal.ReleaseComObject(candidate); throw; }
                enumerator = candidate;
                notifications = callback;
                currentEnumerator = candidate;
            }
            int result = currentEnumerator.GetDefaultAudioEndpoint(AudioFormatInterop.DataFlowRender, AudioFormatInterop.RoleMultimedia, out var device);
            if (result == AudioFormatInterop.HrNotFound)
            {
                activeEndpointId = null;
                state = new(DeviceAvailability.NoDevice);
            }
            else
            {
                Marshal.ThrowExceptionForHR(result);
                try
                {
                    Marshal.ThrowExceptionForHR(device.GetId(out string id));
                    activeEndpointId = id;
                    bool installed = HasEqualizerApo(id);
                    var (name, currentFormat) = ReadDeviceInfo(device, readFormat: installed);
                    var sampleRates = installed ? ResolveSampleRates(id, currentFormat, allowEarlyRetry) : SampleRateSnapshot.Empty;
                    state = new(installed ? DeviceAvailability.Installed : DeviceAvailability.NotInstalled,
                        name, id, SampleRates: sampleRates);
                }
                finally { Marshal.ReleaseComObject(device); }
            }
        }
        catch (COMException ex)
        {
            // A disconnected audio service leaves its old COM session unusable; retry with a new one next time.
            ReleaseEnumerator();
            activeEndpointId = null;
            state = new(DeviceAvailability.Error, Detail: ex.Message);
        }
        catch (Exception ex)
        {
            activeEndpointId = null;
            state = new(DeviceAvailability.Error, Detail: ex.Message);
        }
        if (Current != state) { Current = state; Changed?.Invoke(this, EventArgs.Empty); }
    }

    public bool SetAudioFormat(AudioFormat format)
    {
        ArgumentNullException.ThrowIfNull(format);
        if (disposed) return false;
        if (Interlocked.CompareExchange(ref switchingFormat, 1, 0) != 0) return false;
        try
        {
            Refresh();
            var state = Current;
            if (!state.CanApply || string.IsNullOrWhiteSpace(state.EndpointId))
                return false;
            if (!AudioFormatSelector.IsCompatibleChannelLayout(format, state.AudioFormats.Current))
                throw new IOException("当前播放设备的声道配置已变更，请重新打开菜单选择采样率。");
            if (AudioFormatSelector.IsSameDeviceFormat(format, state.AudioFormats.Current))
                return false;

            ApplyDeviceFormat(state.EndpointId, format);
            Refresh();
            return true;
        }
        finally
        {
            Interlocked.Exchange(ref switchingFormat, 0);
        }
    }

    private SampleRateSnapshot ResolveSampleRates(string endpointId, AudioFormat? currentFormat, bool allowEarlyRetry)
    {
        if (currentFormat is null)
            return new SampleRateSnapshot(null, null, SampleRateProbeStatus.Unavailable);

        uint mask = currentFormat.ChannelMask != 0
            ? currentFormat.ChannelMask
            : AudioFormat.DefaultChannelMask(currentFormat.Channels);
        var key = new ProbeCacheKey(endpointId, currentFormat.Channels, mask);
        var snapshot = probeCache.Resolve(key, currentFormat, Environment.TickCount64, out bool shouldStartProbe, allowEarlyRetry);
        if (shouldStartProbe) StartBackgroundProbe(key, currentFormat);
        return snapshot;
    }

    private void StartBackgroundProbe(ProbeCacheKey key, AudioFormat currentFormat)
    {
        lock (lifecycleGate)
        {
            if (disposed)
            {
                probeCache.CancelInFlight(key);
                return;
            }
            var token = probeCancellation.Token;
            Task? probeTask = null;
            probeTask = Task.Run(() =>
            {
                try { RunBackgroundProbe(key, currentFormat, token); }
                finally
                {
                    lock (lifecycleGate)
                    {
                        if (probeTask is not null) activeProbes.Remove(probeTask);
                    }
                }
            }, CancellationToken.None);
            activeProbes.Add(probeTask);
        }
    }

    private void RunBackgroundProbe(ProbeCacheKey key, AudioFormat currentFormat, CancellationToken cancellationToken)
    {
        try
        {
            if (cancellationToken.IsCancellationRequested || disposed)
            {
                probeCache.CancelInFlight(key);
                return;
            }

            var (formats, deviceInUse) = ProbeEndpointFormats(key, currentFormat, cancellationToken);
            if (cancellationToken.IsCancellationRequested || disposed)
            {
                probeCache.CancelInFlight(key);
                return;
            }

            long now = Environment.TickCount64;
            if (deviceInUse) probeCache.CompleteDeviceInUse(key, now);
            else probeCache.CompleteSuccess(key, formats, now);
        }
        catch
        {
            if (cancellationToken.IsCancellationRequested || disposed)
                probeCache.CancelInFlight(key);
            else
                probeCache.CompleteFailure(key, Environment.TickCount64);
        }

        if (!cancellationToken.IsCancellationRequested && !disposed)
            dispatch(Refresh);
    }

    private static (IReadOnlyList<AudioFormat> Formats, bool DeviceInUse) ProbeEndpointFormats(
        ProbeCacheKey key, AudioFormat currentFormat, CancellationToken cancellationToken)
    {
        var localEnumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorClass();
        try
        {
            if (cancellationToken.IsCancellationRequested) return ([], false);
            int deviceHr = localEnumerator.GetDevice(key.EndpointId, out var device);
            if (deviceHr < 0) return ([], deviceHr == AudioFormatInterop.HrDeviceInUse);
            try
            {
                if (cancellationToken.IsCancellationRequested) return ([], false);
                var clientIid = AudioFormatInterop.AudioClientInterfaceId;
                int activateHr = device.Activate(ref clientIid, AudioFormatInterop.ClsCtxAll, 0, out nint clientPointer);
                if (activateHr < 0) return ([], activateHr == AudioFormatInterop.HrDeviceInUse);
                IAudioClient client;
                try { client = (IAudioClient)Marshal.GetObjectForIUnknown(clientPointer); }
                finally { Marshal.Release(clientPointer); }
                try
                {
                    return ProbeAudioClient(client, key.Channels, key.ChannelMask, currentFormat, cancellationToken);
                }
                finally { Marshal.ReleaseComObject(client); }
            }
            finally { Marshal.ReleaseComObject(device); }
        }
        catch (COMException ex)
        {
            return ([], ex.HResult == AudioFormatInterop.HrDeviceInUse);
        }
        finally { Marshal.ReleaseComObject(localEnumerator); }
    }

    private static (IReadOnlyList<AudioFormat> Formats, bool DeviceInUse) ProbeAudioClient(
        IAudioClient client, int channels, uint channelMask, AudioFormat currentFormat, CancellationToken cancellationToken)
    {
        int[] candidateRates = AudioFormatSelector.BuildCandidateRates(currentFormat.SampleRateHz);
        var candidateBitDepths = AudioFormatSelector.BuildCandidateBitDepths(currentFormat);
        var discovered = new List<AudioFormat>(candidateRates.Length);
        nint buffer = Marshal.AllocHGlobal(AudioFormatInterop.WaveFormatExtensibleSize);
        try
        {
            foreach (int rate in candidateRates)
            {
                if (cancellationToken.IsCancellationRequested) return ([], false);
                foreach (var (bitsPerSample, validBitsPerSample, isFloat) in candidateBitDepths)
                {
                    if (cancellationToken.IsCancellationRequested) return ([], false);
                    var candidate = new AudioFormat(rate, bitsPerSample, validBitsPerSample, channels, channelMask, IsFloat: isFloat);
                    AudioFormatInterop.WriteEndpointFormat(candidate, buffer);
                    // Exclusive-mode IsFormatSupported requires ppClosestMatch == NULL per WASAPI contract.
                    int hr = client.IsFormatSupported(AudioFormatInterop.ShareModeExclusive, buffer, 0);
                    if (hr == 0)
                    {
                        discovered.Add(candidate);
                        break;
                    }
                    if (hr == AudioFormatInterop.HrDeviceInUse) return ([], true);
                    if (hr is AudioFormatInterop.HrDeviceInvalidated or AudioFormatInterop.HrExclusiveModeNotAllowed)
                        return ([], false);

                    if (!isFloat && bitsPerSample == 16 && validBitsPerSample == 16 && channels <= 2)
                    {
                        var legacyCandidate = candidate with { UseLegacyPcmHeader = true };
                        AudioFormatInterop.WriteEndpointFormat(legacyCandidate, buffer);
                        int legacyHr = client.IsFormatSupported(AudioFormatInterop.ShareModeExclusive, buffer, 0);
                        if (legacyHr == 0)
                        {
                            discovered.Add(legacyCandidate);
                            break;
                        }
                        if (legacyHr == AudioFormatInterop.HrDeviceInUse) return ([], true);
                        if (legacyHr is AudioFormatInterop.HrDeviceInvalidated or AudioFormatInterop.HrExclusiveModeNotAllowed)
                            return ([], false);
                    }
                }
            }
            return (AudioFormatSelector.SelectHighestBitDepthPerSampleRate(discovered), false);
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    private static (string Name, AudioFormat? Format) ReadDeviceInfo(IMMDevice device, bool readFormat)
    {
        string name = "默认播放设备";
        AudioFormat? format = null;
        if (device.OpenPropertyStore(0, out var store) >= 0)
        {
            try
            {
                name = ReadName(store);
                if (readFormat)
                {
                    format = ReadFormatProperty(store, AudioFormatInterop.AudioEngineDeviceFormatKey)
                        ?? ReadFormatProperty(store, AudioFormatInterop.AudioEngineOemFormatKey);
                }
            }
            finally { Marshal.ReleaseComObject(store); }
        }
        if (readFormat && format is null)
            format = ReadMixFormatFallback(device);
        return (name, format);
    }

    private static string ReadName(IPropertyStore store)
    {
        var key = AudioFormatInterop.DeviceFriendlyNameKey;
        if (store.GetValue(ref key, out var value) < 0) return "默认播放设备";
        try
        {
            return value.Type == AudioFormatInterop.VariantTypeLpwstr
                ? Marshal.PtrToStringUni(value.Pointer) ?? "默认播放设备"
                : "默认播放设备";
        }
        finally { PropVariantClear(ref value); }
    }

    private static AudioFormat? ReadFormatProperty(IPropertyStore store, PropertyKey key)
    {
        if (store.GetValue(ref key, out var value) < 0) return null;
        try
        {
            if (value.Type != AudioFormatInterop.VariantTypeBlob || value.Blob.Data == 0 || value.Blob.Size > int.MaxValue)
                return null;
            return AudioFormatInterop.TryParseWaveFormat(value.Blob.Data, (int)value.Blob.Size, false, out var format)
                ? format
                : null;
        }
        finally { PropVariantClear(ref value); }
    }

    private static AudioFormat? ReadMixFormatFallback(IMMDevice device)
    {
        var clientIid = AudioFormatInterop.AudioClientInterfaceId;
        if (device.Activate(ref clientIid, AudioFormatInterop.ClsCtxAll, 0, out nint clientPointer) < 0)
            return null;
        IAudioClient client;
        try { client = (IAudioClient)Marshal.GetObjectForIUnknown(clientPointer); }
        finally { Marshal.Release(clientPointer); }
        try
        {
            if (client.GetMixFormat(out nint mixPointer) < 0 || mixPointer == 0) return null;
            try
            {
                return AudioFormatInterop.TryParseCoTaskWaveFormat(mixPointer, isMixFormatFallback: true, out var format)
                    ? format
                    : null;
            }
            finally { Marshal.FreeCoTaskMem(mixPointer); }
        }
        finally { Marshal.ReleaseComObject(client); }
    }

    private static void ApplyDeviceFormat(string endpointId, AudioFormat target)
    {
        var policyConfig = (IPolicyConfig)new PolicyConfigClientClass();
        nint endpointBuffer = Marshal.AllocHGlobal(AudioFormatInterop.WaveFormatExtensibleSize);
        nint mixBuffer = Marshal.AllocHGlobal(AudioFormatInterop.WaveFormatExtensibleSize);
        try
        {
            AudioFormatInterop.WriteEndpointFormat(target, endpointBuffer);
            AudioFormatInterop.WriteMixFormat(target, mixBuffer);
            int hr = policyConfig.SetDeviceFormat(endpointId, endpointBuffer, mixBuffer);
            if (hr < 0) throw CreateFormatSwitchException(hr);
        }
        finally
        {
            Marshal.FreeHGlobal(mixBuffer);
            Marshal.FreeHGlobal(endpointBuffer);
            Marshal.ReleaseComObject(policyConfig);
        }
    }

    internal static Exception CreateFormatSwitchException(int hr) => hr switch
    {
        AudioFormatInterop.HrDeviceInUse => new IOException("设备正被其他程序独占使用，无法切换采样率。"),
        AudioFormatInterop.HrUnsupportedFormat or AudioFormatInterop.HrNotSupported =>
            new IOException("当前播放设备或音频增强服务不支持所选采样率格式。"),
        AudioFormatInterop.HrInvalidArg => new IOException("所选采样率格式参数不被系统接受。"),
        AudioFormatInterop.HrDeviceInvalidated => new IOException("默认播放设备已断开或失效，请重试。"),
        AudioFormatInterop.HrAccessDenied => new UnauthorizedAccessException("没有权限更改此设备的采样率。"),
        _ => new IOException($"系统拒绝切换采样率 (0x{hr:X8})。", Marshal.GetExceptionForHR(hr))
    };

    internal static bool IsRelevantProperty(PropertyKey key) =>
        key == AudioFormatInterop.DeviceFriendlyNameKey
        || key == AudioFormatInterop.AudioEngineDeviceFormatKey
        || key == AudioFormatInterop.AudioEngineOemFormatKey
        || (key.Format == AudioFormatInterop.FxPropertyFormat && key.Id is 1 or 2 or 5 or 6 or 7);

    private void OnDeviceEvent()
    {
        if (!disposed) dispatch(Refresh);
    }

    private void OnPropertyChanged(string id, PropertyKey key)
    {
        if (disposed || !IsRelevantProperty(key)) return;
        string? currentId = activeEndpointId;
        if (currentId is not null && !string.Equals(id, currentId, StringComparison.OrdinalIgnoreCase))
            return;
        dispatch(Refresh);
    }

    public static bool HasEqualizerApo(string endpointId)
    {
        int start = endpointId.LastIndexOf('{');
        if (start < 0 || !Guid.TryParse(endpointId[start..], out Guid id))
            throw new IOException("无法识别播放设备的端点 ID。");
        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var effects = machine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Render\"
            + id.ToString("B") + @"\FxProperties");
        if (effects is null) return false;
        // Same five installation slots used by Equalizer APO 1.4.2 DeviceAPOInfo.
        foreach (int slot in new[] { 1, 2, 5, 6, 7 })
        {
            var raw = effects.GetValue($"{{d04e05a6-594b-4fb6-a80d-01af5eed7d1d}},{slot}") as string;
            if (Guid.TryParse(raw, out var effect) && (effect == new Guid("EACD2258-FCAC-4FF4-B36D-419E924A6D79")
                || effect == new Guid("EC1CC9CE-FAED-4822-828A-82A81A6F018F"))) return true;
        }
        return false;
    }

    public void Dispose()
    {
        Task[] pending;
        lock (lifecycleGate)
        {
            if (disposed) return;
            disposed = true;
            pending = [.. activeProbes];
        }
        probeCancellation.Cancel();
        ReleaseEnumerator();
        if (pending.Length == 0)
        {
            probeCancellation.Dispose();
            return;
        }
        _ = Task.WhenAll(pending).ContinueWith(task => { _ = task.Exception; probeCancellation.Dispose(); },
            CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    private void ReleaseEnumerator()
    {
        var previous = enumerator;
        var callback = notifications;
        enumerator = null;
        notifications = null;
        if (previous is null) return;
        try
        {
            if (callback is not null) previous.UnregisterEndpointNotificationCallback(callback);
        }
        catch (COMException) { /* A disconnected COM session cannot unregister its callback. */ }
        finally { Marshal.ReleaseComObject(previous); }
    }

    [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PropVariant value);

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    private sealed class NotificationClient(Action notify, Action<string, PropertyKey> propertyChanged) : IMMNotificationClient
    {
        public int OnDeviceStateChanged(string id, uint state) { notify(); return 0; }
        public int OnDeviceAdded(string id) { notify(); return 0; }
        public int OnDeviceRemoved(string id) { notify(); return 0; }
        public int OnDefaultDeviceChanged(int flow, int role, string? id)
        {
            if (flow == AudioFormatInterop.DataFlowRender && role == AudioFormatInterop.RoleMultimedia) notify();
            return 0;
        }
        public int OnPropertyValueChanged(string id, PropertyKey key) { propertyChanged(id, key); return 0; }
    }
}
