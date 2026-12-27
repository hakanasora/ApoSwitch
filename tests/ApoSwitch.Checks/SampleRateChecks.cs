using System.Runtime.InteropServices;
using ApoSwitch;
using ApoSwitch.Core;

internal static partial class Checks
{
    private static void SampleRateChecks()
    {
        SampleRatePruningChecks();
        SampleRateFormatAndEqualityChecks();
        AudioInteropBinaryChecks();
        PropertyFilterAndProbeCacheChecks();
        SampleRateMenuChecks();
    }

    private static void SampleRatePruningChecks()
    {
        int[] smslRates = [44100, 48000, 88200, 96000, 176400, 192000, 352800, 384000];
        var rectangular = new List<AudioFormat>();
        foreach (int rate in smslRates.Reverse())
        {
            rectangular.Add(new AudioFormat(rate, 16, 16, 2, 3));
            rectangular.Add(new AudioFormat(rate, 32, 24, 2, 3));
            rectangular.Add(new AudioFormat(rate, 32, 32, 2, 3));
        }
        var prunedRectangular = AudioFormatSelector.SelectHighestBitDepthPerSampleRate(rectangular);
        Assert(prunedRectangular.Count == 8
            && prunedRectangular.Select(f => f.SampleRateHz).SequenceEqual(smslRates)
            && prunedRectangular.All(f => f.BitsPerSample == 32 && f.ValidBitsPerSample == 32),
            "矩形32-bit设备按采样率保留唯一32-bit项并升序排列");

        var nonRectangular = new[]
        {
            new AudioFormat(44100, 16, 16, 6, 0x60F),
            new AudioFormat(44100, 32, 32, 6, 0x60F),
            new AudioFormat(88200, 16, 16, 6, 0x60F),
            new AudioFormat(192000, 32, 24, 6, 0x60F),
            new AudioFormat(192000, 24, 24, 6, 0x60F),
            new AudioFormat(384000, 16, 16, 6, 0x60F),
            new AudioFormat(384000, 32, 24, 6, 0x60F),
            new AudioFormat(0, 32, 32, 2, 3),
            new AudioFormat(48000, 0, 0, 2, 3)
        };
        var prunedMixed = AudioFormatSelector.SelectHighestBitDepthPerSampleRate(nonRectangular);
        Assert(prunedMixed.Count == 4, "非矩形设备保留每个支持采样率且过滤无效项");
        Assert(prunedMixed[0] == new AudioFormat(44100, 32, 32, 6, 0x60F), "44.1 kHz 取最高 32-bit 并保留多声道掩码");
        Assert(prunedMixed[1] == new AudioFormat(88200, 16, 16, 6, 0x60F), "仅支持 16-bit 的采样率不被丢弃");
        Assert(prunedMixed[2] == new AudioFormat(192000, 24, 24, 6, 0x60F), "同为 24-bit 有效位深时优先紧打包 24-bit");
        Assert(prunedMixed[3] == new AudioFormat(384000, 32, 24, 6, 0x60F), "仅支持 24-in-32 的高频采样率保留 24/32 而不降到 16-bit");

        Assert(AudioFormatSelector.SelectHighestBitDepthPerSampleRate([]).Count == 0, "空候选集合返回空结果");

        var standardRates = AudioFormatSelector.BuildCandidateRates(96000);
        Assert(standardRates.SequenceEqual(AudioFormatSelector.StandardSampleRatesHz), "标准当前采样率复用标准候选列表");
        var customRates = AudioFormatSelector.BuildCandidateRates(768000);
        Assert(customRates[^1] == 768000 && customRates.Length == AudioFormatSelector.StandardSampleRatesHz.Length + 1,
            "非标准当前采样率自动并入候选并保持升序");
        Assert(AudioFormatSelector.BuildCandidateRates(-1).SequenceEqual(AudioFormatSelector.StandardSampleRatesHz),
            "非法当前采样率被安全忽略");
    }

    private static void SampleRateFormatAndEqualityChecks()
    {
        Assert(AudioFormat.FormatSampleRate(44100) == "44.1 kHz"
            && AudioFormat.FormatSampleRate(48000) == "48 kHz"
            && AudioFormat.FormatSampleRate(88200) == "88.2 kHz"
            && AudioFormat.FormatSampleRate(96000) == "96 kHz"
            && AudioFormat.FormatSampleRate(176400) == "176.4 kHz"
            && AudioFormat.FormatSampleRate(192000) == "192 kHz"
            && AudioFormat.FormatSampleRate(352800) == "352.8 kHz"
            && AudioFormat.FormatSampleRate(384000) == "384 kHz"
            && AudioFormat.FormatSampleRate(0) == "? kHz",
            "采样率文本按不变区域格式化为 kHz");

        var f96_32 = new AudioFormat(96000, 32, 32, 2, 3);
        var f96_24packed = new AudioFormat(96000, 24, 24, 2, 3);
        var f96_24in32 = new AudioFormat(96000, 32, 24, 2, 3);
        var f96_16 = new AudioFormat(96000, 16, 16, 2, 3);
        var f96_mix = new AudioFormat(96000, 32, 32, 2, 3, IsFloat: true, IsMixFormatFallback: true);
        var f96_51 = new AudioFormat(96000, 32, 32, 6, 0x3F);
        Assert(f96_24in32.Label == "24-bit, 96 kHz", "24-in-32 按有效位深展示为 24-bit, 96 kHz");
        Assert(AudioFormatSelector.IsActiveFormat(f96_32, f96_32) && AudioFormatSelector.IsSameDeviceFormat(f96_32, f96_32),
            "相同采样率与位深识别为当前激活格式");
        Assert(AudioFormatSelector.IsActiveFormat(f96_24packed, f96_24in32)
            && AudioFormatSelector.IsSameDeviceFormat(f96_24packed, f96_24in32),
            "同采样率同24-bit有效位深但容器宽度不同(24/24 vs 32/24)仍识别为已激活并避免冗余重写");
        Assert(!AudioFormatSelector.IsActiveFormat(f96_32, f96_16) && !AudioFormatSelector.IsSameDeviceFormat(f96_32, f96_16),
            "同采样率但当前位深更低时不视为已激活，允许升级到高位深");
        Assert(!AudioFormatSelector.IsActiveFormat(f96_32, f96_24in32), "区分 32/32 与 24/32 有效位深");
        Assert(AudioFormatSelector.IsActiveFormat(f96_32, f96_mix) && !AudioFormatSelector.IsSameDeviceFormat(f96_32, f96_mix),
            "MixFormat 回退模式勾选同采样率但仍允许显式写入 DeviceFormat");
        Assert(AudioFormatSelector.IsCompatibleChannelLayout(f96_32, f96_24in32)
            && !AudioFormatSelector.IsCompatibleChannelLayout(f96_32, f96_51)
            && !AudioFormatSelector.IsCompatibleChannelLayout(f96_51, f96_51 with { ChannelMask = 0x60F }),
            "声道数或声道掩码不匹配时拒绝跨布局覆盖");

        var defaultDepths = AudioFormatSelector.BuildCandidateBitDepths(f96_32);
        var prefer24In32Depths = AudioFormatSelector.BuildCandidateBitDepths(f96_24in32);
        Assert(defaultDepths[0] == (32, 32, false) && defaultDepths[1] == (32, 32, true)
            && defaultDepths[2] == (24, 24, false) && defaultDepths[3] == (32, 24, false),
            "默认探测顺序包含32-bit Float并优先紧打包24-bit");
        Assert(prefer24In32Depths[2] == (32, 24, false) && prefer24In32Depths[3] == (24, 24, false),
            "当前设备运行于24-in-32时优先保留24-in-32容器对齐");

        var mutableList = new List<AudioFormat> { f96_32 };
        var snapshotA = new SampleRateSnapshot(f96_32, mutableList, SampleRateProbeStatus.Ready);
        mutableList.Add(f96_16);
        var snapshotB = new SampleRateSnapshot(f96_32, [f96_32], SampleRateProbeStatus.Ready);
        var snapshotC = new SampleRateSnapshot(f96_16, [f96_32], SampleRateProbeStatus.Ready);
        Assert(snapshotA.SupportedFormats.Count == 1 && snapshotA == snapshotB
            && new DeviceState(DeviceAvailability.Installed, "DAC", "id", SampleRates: snapshotA)
               == new DeviceState(DeviceAvailability.Installed, "DAC", "id", SampleRates: snapshotB),
            "SampleRateSnapshot 复制隔离且支持值语义相等");
        Assert(snapshotA != snapshotC, "当前格式变更破坏值相等以便触发刷新");
    }

    private static void AudioInteropBinaryChecks()
    {
        Assert(Marshal.SizeOf<PropVariant>() == 24
            && Marshal.OffsetOf<PropVariant>(nameof(PropVariant.Blob)) == 8
            && Marshal.OffsetOf<PropVariantBlob>(nameof(PropVariantBlob.Data)) == (nint.Size == 8 ? 8 : 4),
            "PropVariant BLOB 布局与 Windows 64/32 位内存对齐一致");
        Assert(AudioFormatInterop.WaveFormatExSize == 18 && AudioFormatInterop.WaveFormatExtensibleSize == 40,
            "WAVEFORMATEX 与 WAVEFORMATEXTENSIBLE 紧打包字节长度正确");

        nint buffer = Marshal.AllocHGlobal(AudioFormatInterop.WaveFormatExtensibleSize);
        try
        {
            AudioFormat[] roundTrips =
            [
                new(96000, 32, 32, 2, 0x3),
                new(192000, 32, 24, 2, 0x3),
                new(48000, 24, 24, 6, 0x60F),
                new(44100, 16, 16, 2, 0x3, UseLegacyPcmHeader: true),
                new(384000, 32, 32, 2, 0x3, IsFloat: true)
            ];
            foreach (var expected in roundTrips)
            {
                AudioFormatInterop.WriteEndpointFormat(expected, buffer);
                int bytes = expected.UseLegacyPcmHeader ? AudioFormatInterop.WaveFormatExSize : AudioFormatInterop.WaveFormatExtensibleSize;
                bool ok = AudioFormatInterop.TryParseWaveFormat(buffer, bytes, false, out var parsed);
                Assert(ok && parsed == expected, "WaveFormat 二进制序列化与反序列化保真：" + expected.Label);
            }

            AudioFormatInterop.WriteMixFormat(new AudioFormat(176400, 32, 24, 6, 0x60F), buffer);
            Assert(AudioFormatInterop.TryParseWaveFormat(buffer, AudioFormatInterop.WaveFormatExtensibleSize, true, out var parsedMix)
                && parsedMix is { SampleRateHz: 176400, BitsPerSample: 32, ValidBitsPerSample: 32, Channels: 6, ChannelMask: 0x60F, IsFloat: true, IsMixFormatFallback: true },
                "MixFormat 始终生成与目标采样率和声道掩码一致的 32-bit IEEE Float");

            Assert(!AudioFormatInterop.TryParseWaveFormat(buffer, 17, false, out _), "拒绝截断的 WAVEFORMATEX 缓冲区");
            Assert(!AudioFormatInterop.TryParseWaveFormat(buffer, 30, false, out _), "拒绝截断的 WAVEFORMATEXTENSIBLE 缓冲区");
            Assert(!AudioFormatInterop.TryParseWaveFormat(0, 40, false, out _), "拒绝空指针缓冲区");

            var unknownSubformat = Marshal.PtrToStructure<WaveFormatExtensible>(buffer);
            unknownSubformat.SubFormat = Guid.NewGuid();
            Marshal.StructureToPtr(unknownSubformat, buffer, false);
            Assert(!AudioFormatInterop.TryParseWaveFormat(buffer, 40, false, out _), "拒绝非 PCM/IEEE Float 扩展子格式");

            var badBits = new WaveFormatEx { FormatTag = 1, Channels = 2, SamplesPerSec = 48000, BitsPerSample = 12, BlockAlign = 3, AvgBytesPerSec = 144000 };
            Marshal.StructureToPtr(badBits, buffer, false);
            Assert(!AudioFormatInterop.TryParseWaveFormat(buffer, 18, false, out _), "拒绝非 8 位对齐的损坏位深");
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    private static void PropertyFilterAndProbeCacheChecks()
    {
        Assert(WindowsDeviceStateSource.IsRelevantProperty(AudioFormatInterop.DeviceFriendlyNameKey)
            && WindowsDeviceStateSource.IsRelevantProperty(AudioFormatInterop.AudioEngineDeviceFormatKey)
            && WindowsDeviceStateSource.IsRelevantProperty(AudioFormatInterop.AudioEngineOemFormatKey)
            && WindowsDeviceStateSource.IsRelevantProperty(new PropertyKey { Format = AudioFormatInterop.FxPropertyFormat, Id = 5 }),
            "设备名称、格式与 APO 槽位属性变更会触发刷新");
        Assert(!WindowsDeviceStateSource.IsRelevantProperty(new PropertyKey { Format = Guid.NewGuid(), Id = 1 })
            && !WindowsDeviceStateSource.IsRelevantProperty(new PropertyKey { Format = AudioFormatInterop.FxPropertyFormat, Id = 9 }),
            "音量或无关属性变更被过滤，不会误触发能力探测");

        var cache = new SampleRateProbeCache(deviceInUseCooldownMs: 30_000, unavailableCooldownMs: 60_000, userRetryCooldownMs: 2_000);
        var keyStereo = new ProbeCacheKey("{0.0.0.00000000}.{11111111-1111-1111-1111-111111111111}", 2, 0x3);
        var keyStereoUpper = new ProbeCacheKey("{0.0.0.00000000}.{11111111-1111-1111-1111-111111111111}".ToUpperInvariant(), 2, 0x3);
        var keySurround = new ProbeCacheKey(keyStereo.EndpointId, 6, 0x3F);
        var keyUnavailable = new ProbeCacheKey("{0.0.0.00000000}.{22222222-2222-2222-2222-222222222222}", 2, 0x3);
        var f48 = new AudioFormat(48000, 32, 32, 2, 0x3);
        var f96 = new AudioFormat(96000, 32, 32, 2, 0x3);
        var f96_51 = new AudioFormat(96000, 32, 32, 6, 0x3F);

        var first = cache.Resolve(keyStereo, f96, nowMs: 1000, out bool start1);
        Assert(start1 && first.Status == SampleRateProbeStatus.Probing, "首次未命中触发后台探测且不阻塞");
        var second = cache.Resolve(keyStereo, f96, nowMs: 1050, out bool start2);
        Assert(!start2 && second.Status == SampleRateProbeStatus.Probing, "探测进行中不重复启动并发探测");

        cache.CompleteDeviceInUse(keyStereo, nowMs: 1100);
        var inUseDuringPassivePoll = cache.Resolve(keyStereo, f96, nowMs: 6100, out bool startPassivePoll);
        Assert(!startPassivePoll && inUseDuringPassivePoll.Status == SampleRateProbeStatus.DeviceInUse,
            "独占占用失败在5秒定时轮询期间不反复重探测");
        var inUseEarlyUserBlocked = cache.Resolve(keyStereo, f96, nowMs: 2500, out bool startTooSoon, allowEarlyRetry: true);
        Assert(!startTooSoon && inUseEarlyUserBlocked.Status == SampleRateProbeStatus.DeviceInUse,
            "用户主动重试在最小保护窗口内也不抖动");
        var inUseUserRetry = cache.Resolve(keyStereo, f96, nowMs: 3500, out bool startUserRetry, allowEarlyRetry: true);
        Assert(startUserRetry && inUseUserRetry.Status == SampleRateProbeStatus.Probing,
            "独占释放后用户打开菜单可提前重试恢复探测");

        cache.CompleteDeviceInUse(keyStereo, nowMs: 4000);
        var retryAfterCooldown = cache.Resolve(keyStereo, f96, nowMs: 35000, out bool startRetry);
        Assert(startRetry && retryAfterCooldown.Status == SampleRateProbeStatus.Probing, "冷却期过后可重新探测独占恢复的设备");

        cache.CompleteSuccess(keyStereo, [f48, f96], nowMs: 35100);
        var hit = cache.Resolve(keyStereoUpper, f48, nowMs: 35200, out bool startHit);
        Assert(!startHit && hit.Status == SampleRateProbeStatus.Ready && hit.SupportedFormats.Count == 2 && hit.Current == f48,
            "命中端点缓存时立即返回并同步最新当前格式，忽略端点ID大小写差异");

        cache.CompleteDeviceInUse(keyStereo, nowMs: 36000);
        var preserved = cache.Resolve(keyStereo, f96, nowMs: 36100, out bool startAfterInUse);
        Assert(!startAfterInUse && preserved.Status == SampleRateProbeStatus.Ready && preserved.SupportedFormats.Count == 2,
            "设备进入 AUDCLNT_E_DEVICE_IN_USE 后保留已有采样率缓存");

        var channelChanged = cache.Resolve(keySurround, f96_51, nowMs: 36200, out bool startSurround);
        Assert(startSurround && channelChanged.Status == SampleRateProbeStatus.Probing,
            "同一端点声道布局变化时重新探测，不复用旧声道缓存");

        _ = cache.Resolve(keyUnavailable, f96, nowMs: 1000, out _);
        cache.CompleteFailure(keyUnavailable, nowMs: 1100);
        var unavailableUserMenu = cache.Resolve(keyUnavailable, f96, nowMs: 10_000, out bool startUnavailable, allowEarlyRetry: true);
        Assert(!startUnavailable && unavailableUserMenu.Status == SampleRateProbeStatus.Unavailable,
            "不可用设备在长冷却期内不因打开菜单反复重探测");

        var notSupportedError = WindowsDeviceStateSource.CreateFormatSwitchException(AudioFormatInterop.HrNotSupported);
        Assert(notSupportedError is IOException && notSupportedError.Message.Contains("不支持"),
            "ERROR_NOT_SUPPORTED (0x80070032) 映射为清晰的不支持格式提示");
        var accessError = WindowsDeviceStateSource.CreateFormatSwitchException(AudioFormatInterop.HrAccessDenied);
        Assert(accessError is UnauthorizedAccessException, "权限不足错误保留 UnauthorizedAccessException 类型");
    }

    private static void SampleRateMenuChecks()
    {
        var f48 = new AudioFormat(48000, 32, 32, 2, 3);
        var f96 = new AudioFormat(96000, 32, 32, 2, 3);
        var f384_24 = new AudioFormat(384000, 32, 24, 2, 3);
        AudioFormat? chosen = null;
        var ready = new SampleRateSnapshot(f96, [f48, f96, f384_24], SampleRateProbeStatus.Ready);
        var installed = new DeviceState(DeviceAvailability.Installed, "SMSL USB DAC", "ep-1", SampleRates: ready);

        static int SampleRateHeaderIndex(IReadOnlyList<MenuEntry> items)
        {
            for (int i = 0; i < items.Count; i++)
            {
                if (items[i].Text == "采样率") return i;
            }
            return -1;
        }

        var menu = TrayMenuBuilder.Build(installed, null, "配置缺失", null, false, false,
            _ => { }, _ => false, () => { }, () => { }, () => { }, () => { }, format => chosen = format);
        var rateHeaderIdx = SampleRateHeaderIndex(menu);
        Assert(rateHeaderIdx > 0 && rateHeaderIdx + 2 < menu.Count
            && menu[rateHeaderIdx - 1].Text == "-" && menu[rateHeaderIdx + 2].Text == "-"
            && !menu[rateHeaderIdx].Enabled && menu[rateHeaderIdx].Children is null,
            "采样率分组以上下分隔线独立显示，标题灰色不可点击");
        var rateMenu = menu[rateHeaderIdx + 1];
        Assert(rateMenu.Text == "32-bit, 96 kHz" && rateMenu.Enabled && rateMenu.Children!.Count == 3,
            "已安装APO设备展示当前采样率与支持列表，且不受配置缺失阻止");
        Assert(rateMenu.Children![0].Text == "32-bit, 48 kHz" && !rateMenu.Children[0].Checked
            && rateMenu.Children[1].Text == "32-bit, 96 kHz" && rateMenu.Children[1].Checked
            && rateMenu.Children[2].Text == "24-bit, 384 kHz" && !rateMenu.Children[2].Checked,
            "采样率子菜单正确标记激活项并展示各采样率实际最高位深");
        rateMenu.Children[2].Action!.Invoke();
        Assert(chosen == f384_24, "点击子菜单项传递精确的 AudioFormat");

        var lowBitCurrent = new DeviceState(DeviceAvailability.Installed, "SMSL USB DAC", "ep-1",
            SampleRates: new SampleRateSnapshot(new AudioFormat(48000, 16, 16, 2, 3), [f48, f96], SampleRateProbeStatus.Ready));
        var lowBitMenu = TrayMenuBuilder.Build(lowBitCurrent, null, null, null, false, false,
            _ => { }, _ => false, () => { }, () => { }, () => { }, () => { }, _ => { });
        var lowBitRate = lowBitMenu[SampleRateHeaderIndex(lowBitMenu) + 1];
        Assert(lowBitRate.Text == "16-bit, 48 kHz" && lowBitRate.Enabled && lowBitRate.Children!.All(c => !c.Checked),
            "当前运行于低位深时显示实际位深，且高位深项未勾选以便点击升级");

        var containerDiffCurrent = new DeviceState(DeviceAvailability.Installed, "Senary Audio", "ep-2",
            SampleRates: new SampleRateSnapshot(
                new AudioFormat(96000, 32, 24, 2, 3),
                [new AudioFormat(48000, 24, 24, 2, 3), new AudioFormat(96000, 24, 24, 2, 3)],
                SampleRateProbeStatus.Ready));
        var containerDiffMenu = TrayMenuBuilder.Build(containerDiffCurrent, null, null, null, false, false,
            _ => { }, _ => false, () => { }, () => { }, () => { }, () => { }, _ => { });
        var containerDiffRate = containerDiffMenu[SampleRateHeaderIndex(containerDiffMenu) + 1];
        Assert(containerDiffRate.Text == "24-bit, 96 kHz"
            && containerDiffRate.Children![1].Text == "24-bit, 96 kHz" && containerDiffRate.Children[1].Checked,
            "当前为 32/24 容器且选项为 24/24 时仍正确勾选 24-bit, 96 kHz，无标题矛盾");

        var mixFallbackCurrent = new DeviceState(DeviceAvailability.Installed, "DAC", "ep-1",
            SampleRates: new SampleRateSnapshot(
                new AudioFormat(96000, 32, 32, 2, 3, IsFloat: true, IsMixFormatFallback: true),
                [f48, f96], SampleRateProbeStatus.Ready));
        var mixFallbackMenu = TrayMenuBuilder.Build(mixFallbackCurrent, null, null, null, false, false,
            _ => { }, _ => false, () => { }, () => { }, () => { }, () => { }, _ => { });
        var mixFallbackRate = mixFallbackMenu[SampleRateHeaderIndex(mixFallbackMenu) + 1];
        Assert(mixFallbackRate.Text == "96 kHz" && mixFallbackRate.Enabled,
            "MixFormat 回退时当前采样率行仅显示 kHz");

        var nullCurrent = new DeviceState(DeviceAvailability.Installed, "DAC", "ep-1",
            SampleRates: new SampleRateSnapshot(null, null, SampleRateProbeStatus.Unavailable));
        var nullCurrentMenu = TrayMenuBuilder.Build(nullCurrent, null, null, null, false, false,
            _ => { }, _ => false, () => { }, () => { }, () => { }, () => { }, _ => { });
        var nullCurrentRate = nullCurrentMenu[SampleRateHeaderIndex(nullCurrentMenu) + 1];
        Assert(nullCurrentRate.Text == "未检测到采样率" && nullCurrentRate.Enabled
            && nullCurrentRate.Children!.Single().Text == "未检测到可切换的采样率",
            "未检测到当前格式时显示占位文本");

        var probing = new DeviceState(DeviceAvailability.Installed, "DAC", "ep-1",
            SampleRates: new SampleRateSnapshot(f96, null, SampleRateProbeStatus.Probing));
        var probingMenu = TrayMenuBuilder.Build(probing, null, null, null, false, false,
            _ => { }, _ => false, () => { }, () => { }, () => { }, () => { }, _ => { });
        var probingRate = probingMenu[SampleRateHeaderIndex(probingMenu) + 1];
        Assert(probingRate.Text == "32-bit, 96 kHz" && probingRate.Children!.Single().Text == "正在检测支持的采样率…",
            "后台探测期间菜单不阻塞并显示检测中占位项");

        var deviceInUse = new DeviceState(DeviceAvailability.Installed, "DAC", "ep-1",
            SampleRates: new SampleRateSnapshot(f96, null, SampleRateProbeStatus.DeviceInUse));
        var inUseMenu = TrayMenuBuilder.Build(deviceInUse, null, null, null, false, false,
            _ => { }, _ => false, () => { }, () => { }, () => { }, () => { }, _ => { });
        var inUseRate = inUseMenu[SampleRateHeaderIndex(inUseMenu) + 1];
        Assert(inUseRate.Text == "32-bit, 96 kHz" && inUseRate.Children!.Single().Text == "设备正被独占使用，暂无法检测",
            "独占占用且无缓存时显示明确提示");

        foreach (var unavailable in new[] { DeviceAvailability.NotInstalled, DeviceAvailability.NoDevice, DeviceAvailability.Error })
        {
            var expectedState = new DeviceState(unavailable, "蓝牙耳机", SampleRates: ready);
            var disabledMenu = TrayMenuBuilder.Build(expectedState, null, null, null,
                false, false, _ => { }, _ => false, () => { }, () => { }, () => { }, () => { }, _ => { });
            var disabledIdx = SampleRateHeaderIndex(disabledMenu);
            Assert(disabledIdx > 0 && !disabledMenu[disabledIdx].Enabled && disabledMenu[disabledIdx].Children is null,
                "未安装APO或不可用设备仍展示灰色采样率标题：" + unavailable);
            var disabledRate = disabledMenu[disabledIdx + 1];
            Assert(!disabledRate.Enabled && disabledRate.Text == expectedState.StatusText,
                "未安装APO或不可用设备禁用采样率子菜单：" + unavailable);
        }
    }
}
