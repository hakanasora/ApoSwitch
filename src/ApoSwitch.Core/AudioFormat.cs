using System.Globalization;

namespace ApoSwitch.Core;

public enum SampleRateProbeStatus
{
    Idle,
    Probing,
    Ready,
    DeviceInUse,
    Unavailable
}

public sealed record AudioFormat(
    int SampleRateHz,
    int BitsPerSample,
    int ValidBitsPerSample,
    int Channels,
    uint ChannelMask,
    bool IsFloat = false,
    bool UseLegacyPcmHeader = false,
    bool IsMixFormatFallback = false)
{
    public string SampleRateLabel => FormatSampleRate(SampleRateHz);
    public string Label => $"{ValidBitsPerSample}-bit, {SampleRateLabel}";

    public static string FormatSampleRate(int sampleRateHz)
    {
        if (sampleRateHz <= 0) return "? kHz";
        if (sampleRateHz % 1000 == 0) return string.Create(CultureInfo.InvariantCulture, $"{sampleRateHz / 1000} kHz");
        if (sampleRateHz % 100 == 0) return string.Create(CultureInfo.InvariantCulture, $"{sampleRateHz / 1000.0:0.0} kHz");
        return string.Create(CultureInfo.InvariantCulture, $"{sampleRateHz / 1000.0:0.###} kHz");
    }

    public static uint DefaultChannelMask(int channels) => channels switch
    {
        1 => 0x4u,
        2 => 0x3u,
        4 => 0x33u,
        6 => 0x3Fu,
        8 => 0x63Fu,
        _ => 0u
    };
}

public sealed class SampleRateSnapshot : IEquatable<SampleRateSnapshot>
{
    public static SampleRateSnapshot Empty { get; } = new(null, null, SampleRateProbeStatus.Idle);

    public AudioFormat? Current { get; }
    public IReadOnlyList<AudioFormat> SupportedFormats { get; }
    public SampleRateProbeStatus Status { get; }

    public SampleRateSnapshot(AudioFormat? current, IReadOnlyList<AudioFormat>? supportedFormats, SampleRateProbeStatus status)
    {
        Current = current;
        SupportedFormats = supportedFormats is null || supportedFormats.Count == 0
            ? Array.Empty<AudioFormat>()
            : [.. supportedFormats];
        Status = status;
    }

    public bool Equals(SampleRateSnapshot? other)
    {
        if (ReferenceEquals(this, other)) return true;
        if (other is null) return false;
        return Status == other.Status
            && EqualityComparer<AudioFormat?>.Default.Equals(Current, other.Current)
            && SupportedFormats.SequenceEqual(other.SupportedFormats);
    }

    public override bool Equals(object? obj) => Equals(obj as SampleRateSnapshot);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Status);
        hash.Add(Current);
        foreach (var format in SupportedFormats) hash.Add(format);
        return hash.ToHashCode();
    }

    public static bool operator ==(SampleRateSnapshot? left, SampleRateSnapshot? right) =>
        EqualityComparer<SampleRateSnapshot?>.Default.Equals(left, right);

    public static bool operator !=(SampleRateSnapshot? left, SampleRateSnapshot? right) => !(left == right);
}

public static class AudioFormatSelector
{
    public static readonly int[] StandardSampleRatesHz =
    [
        8000, 11025, 16000, 22050, 32000,
        44100, 48000, 88200, 96000, 176400, 192000, 352800, 384000
    ];

    public static readonly (int BitsPerSample, int ValidBitsPerSample, bool IsFloat)[] CandidateBitDepths =
    [
        (32, 32, false),
        (32, 32, true),
        (24, 24, false),
        (32, 24, false),
        (16, 16, false)
    ];

    private static readonly (int BitsPerSample, int ValidBitsPerSample, bool IsFloat)[] CandidateBitDepthsPrefer24In32 =
    [
        (32, 32, false),
        (32, 32, true),
        (32, 24, false),
        (24, 24, false),
        (16, 16, false)
    ];

    public static (int BitsPerSample, int ValidBitsPerSample, bool IsFloat)[] BuildCandidateBitDepths(AudioFormat? currentFormat) =>
        currentFormat is { BitsPerSample: 32, ValidBitsPerSample: 24, IsFloat: false }
            ? CandidateBitDepthsPrefer24In32
            : CandidateBitDepths;

    public static int[] BuildCandidateRates(int? currentSampleRateHz)
    {
        if (currentSampleRateHz is not > 0 || Array.IndexOf(StandardSampleRatesHz, currentSampleRateHz.Value) >= 0)
            return StandardSampleRatesHz;
        int[] rates = new int[StandardSampleRatesHz.Length + 1];
        Array.Copy(StandardSampleRatesHz, rates, StandardSampleRatesHz.Length);
        rates[^1] = currentSampleRateHz.Value;
        Array.Sort(rates);
        return rates;
    }

    /// <summary>
    /// Keeps the single highest-precision format for each sample rate, sorted ascending by sample rate.
    /// Non-rectangular devices keep every supported sample rate at its own best bit depth.
    /// </summary>
    public static IReadOnlyList<AudioFormat> SelectHighestBitDepthPerSampleRate(IEnumerable<AudioFormat> candidates)
    {
        var bestByRate = new SortedDictionary<int, AudioFormat>();
        foreach (var candidate in candidates)
        {
            if (candidate.SampleRateHz <= 0 || candidate.BitsPerSample <= 0 || candidate.ValidBitsPerSample <= 0 || candidate.Channels <= 0)
                continue;
            if (!bestByRate.TryGetValue(candidate.SampleRateHz, out var existing) || IsPreferredOver(candidate, existing))
                bestByRate[candidate.SampleRateHz] = candidate;
        }
        return [.. bestByRate.Values];
    }

    public static bool IsActiveFormat(AudioFormat option, AudioFormat? current)
    {
        if (current is null || option.SampleRateHz != current.SampleRateHz || option.Channels != current.Channels)
            return false;
        if (current.IsMixFormatFallback)
            return true;
        return option.ValidBitsPerSample == current.ValidBitsPerSample;
    }

    public static bool IsSameDeviceFormat(AudioFormat option, AudioFormat? current)
    {
        if (current is null || current.IsMixFormatFallback)
            return false;
        return option.SampleRateHz == current.SampleRateHz
            && option.ValidBitsPerSample == current.ValidBitsPerSample
            && option.Channels == current.Channels;
    }

    public static bool IsCompatibleChannelLayout(AudioFormat option, AudioFormat? current)
    {
        if (current is null) return true;
        if (option.Channels != current.Channels) return false;
        return option.ChannelMask == 0 || current.ChannelMask == 0 || option.ChannelMask == current.ChannelMask;
    }

    private static bool IsPreferredOver(AudioFormat candidate, AudioFormat existing)
    {
        if (candidate.ValidBitsPerSample != existing.ValidBitsPerSample)
            return candidate.ValidBitsPerSample > existing.ValidBitsPerSample;
        if (candidate.BitsPerSample != existing.BitsPerSample)
            return candidate.BitsPerSample < existing.BitsPerSample;
        if (candidate.UseLegacyPcmHeader != existing.UseLegacyPcmHeader)
            return !candidate.UseLegacyPcmHeader;
        if (candidate.IsFloat != existing.IsFloat)
            return !candidate.IsFloat;
        return false;
    }
}
