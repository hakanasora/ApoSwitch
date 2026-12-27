using System.Runtime.InteropServices;
using ApoSwitch.Core;

namespace ApoSwitch;

[ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
internal class MMDeviceEnumeratorClass { }

[ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDeviceEnumerator
{
    [PreserveSig] int EnumAudioEndpoints(int flow, uint mask, out nint collection);
    [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
    [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
    [PreserveSig] int RegisterEndpointNotificationCallback(IMMNotificationClient callback);
    [PreserveSig] int UnregisterEndpointNotificationCallback(IMMNotificationClient callback);
}

[ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDevice
{
    [PreserveSig] int Activate(ref Guid iid, uint context, nint activation, out nint instance);
    [PreserveSig] int OpenPropertyStore(uint access, out IPropertyStore store);
    [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
    [PreserveSig] int GetState(out uint state);
}

[ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPropertyStore
{
    [PreserveSig] int GetCount(out uint count);
    [PreserveSig] int GetAt(uint index, out PropertyKey key);
    [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
    [PreserveSig] int SetValue(ref PropertyKey key, ref PropVariant value);
    [PreserveSig] int Commit();
}

[ComImport, Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioClient
{
    [PreserveSig] int Initialize(int shareMode, uint streamFlags, long bufferDuration, long periodicity, nint format, nint sessionGuid);
    [PreserveSig] int GetBufferSize(out uint numBufferFrames);
    [PreserveSig] int GetStreamLatency(out long latency);
    [PreserveSig] int GetCurrentPadding(out uint numPaddingFrames);
    [PreserveSig] int IsFormatSupported(int shareMode, nint format, nint closestMatch);
    [PreserveSig] int GetMixFormat(out nint deviceFormat);
}

[ComImport, Guid("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9")]
internal class PolicyConfigClientClass { }

[ComImport, Guid("F8679F50-850A-41CF-9C72-430F290290C8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPolicyConfig
{
    [PreserveSig] int GetMixFormat([MarshalAs(UnmanagedType.LPWStr)] string deviceId, out nint format);
    [PreserveSig] int GetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string deviceId, int defaultFormat, out nint format);
    [PreserveSig] int ResetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string deviceId);
    [PreserveSig] int SetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string deviceId, nint endpointFormat, nint mixFormat);
}

[StructLayout(LayoutKind.Sequential)]
internal struct PropertyKey : IEquatable<PropertyKey>
{
    public Guid Format;
    public uint Id;

    public bool Equals(PropertyKey other) => Format == other.Format && Id == other.Id;
    public override bool Equals(object? obj) => obj is PropertyKey other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(Format, Id);
    public static bool operator ==(PropertyKey left, PropertyKey right) => left.Equals(right);
    public static bool operator !=(PropertyKey left, PropertyKey right) => !left.Equals(right);
}

[StructLayout(LayoutKind.Sequential)]
internal struct PropVariantBlob
{
    public uint Size;
    public nint Data;
}

[StructLayout(LayoutKind.Explicit, Size = 24)]
internal struct PropVariant
{
    [FieldOffset(0)] public ushort Type;
    [FieldOffset(8)] public nint Pointer;
    [FieldOffset(8)] public PropVariantBlob Blob;
}

[StructLayout(LayoutKind.Sequential, Pack = 1)]
internal struct WaveFormatEx
{
    public ushort FormatTag;
    public ushort Channels;
    public uint SamplesPerSec;
    public uint AvgBytesPerSec;
    public ushort BlockAlign;
    public ushort BitsPerSample;
    public ushort ExtraSize;
}

[StructLayout(LayoutKind.Sequential, Pack = 1)]
internal struct WaveFormatExtensible
{
    public WaveFormatEx Format;
    public ushort ValidBitsPerSample;
    public uint ChannelMask;
    public Guid SubFormat;
}

[Guid("7991EEC9-7E89-4D85-8390-6C703CEC60C0"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown), ComVisible(true)]
internal interface IMMNotificationClient
{
    [PreserveSig] int OnDeviceStateChanged([MarshalAs(UnmanagedType.LPWStr)] string id, uint state);
    [PreserveSig] int OnDeviceAdded([MarshalAs(UnmanagedType.LPWStr)] string id);
    [PreserveSig] int OnDeviceRemoved([MarshalAs(UnmanagedType.LPWStr)] string id);
    [PreserveSig] int OnDefaultDeviceChanged(int flow, int role, [MarshalAs(UnmanagedType.LPWStr)] string? id);
    [PreserveSig] int OnPropertyValueChanged([MarshalAs(UnmanagedType.LPWStr)] string id, PropertyKey key);
}

internal static class AudioFormatInterop
{
    public const ushort WaveFormatPcm = 0x0001;
    public const ushort WaveFormatIeeeFloat = 0x0003;
    public const ushort WaveFormatExtensibleTag = 0xFFFE;
    public const ushort VariantTypeLpwstr = 31;
    public const ushort VariantTypeBlob = 65;

    public const int DataFlowRender = 0;
    public const int RoleMultimedia = 1;
    public const int ShareModeShared = 0;
    public const int ShareModeExclusive = 1;
    public const uint ClsCtxAll = 0x17;

    public const int HrNotFound = unchecked((int)0x80070490);
    public const int HrAccessDenied = unchecked((int)0x80070005);
    public const int HrNotSupported = unchecked((int)0x80070032);
    public const int HrInvalidArg = unchecked((int)0x80070057);
    public const int HrDeviceInvalidated = unchecked((int)0x88890004);
    public const int HrUnsupportedFormat = unchecked((int)0x88890008);
    public const int HrDeviceInUse = unchecked((int)0x8889000A);
    public const int HrExclusiveModeNotAllowed = unchecked((int)0x8889000E);

    public static readonly Guid AudioClientInterfaceId = new("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2");
    public static readonly Guid SubTypePcm = new("00000001-0000-0010-8000-00AA00389B71");
    public static readonly Guid SubTypeIeeeFloat = new("00000003-0000-0010-8000-00AA00389B71");

    public static readonly PropertyKey DeviceFriendlyNameKey = new()
    {
        Format = new("A45C254E-DF1C-4EFD-8020-67D146A850E0"),
        Id = 14
    };
    public static readonly PropertyKey AudioEngineDeviceFormatKey = new()
    {
        Format = new("F19F064D-082C-4E27-BC73-6882A1BB8E4C"),
        Id = 0
    };
    public static readonly PropertyKey AudioEngineOemFormatKey = new()
    {
        Format = new("E4870E26-3CC5-4CD2-BA46-CA0A9A70ED04"),
        Id = 3
    };
    public static readonly Guid FxPropertyFormat = new("D04E05A6-594B-4FB6-A80D-01AF5EED7D1D");

    public static int WaveFormatExSize => Marshal.SizeOf<WaveFormatEx>();
    public static int WaveFormatExtensibleSize => Marshal.SizeOf<WaveFormatExtensible>();

    public static bool TryParseCoTaskWaveFormat(nint pointer, bool isMixFormatFallback, out AudioFormat? format)
    {
        format = null;
        if (pointer == 0) return false;
        var header = Marshal.PtrToStructure<WaveFormatEx>(pointer);
        int totalSize = WaveFormatExSize + header.ExtraSize;
        return TryParseWaveFormat(pointer, totalSize, isMixFormatFallback, out format);
    }

    public static bool TryParseWaveFormat(nint pointer, int availableBytes, bool isMixFormatFallback, out AudioFormat? format)
    {
        format = null;
        if (pointer == 0 || availableBytes < WaveFormatExSize) return false;
        var header = Marshal.PtrToStructure<WaveFormatEx>(pointer);
        if (header.Channels == 0 || header.SamplesPerSec == 0 || header.BitsPerSample == 0
            || header.BitsPerSample % 8 != 0 || header.SamplesPerSec > int.MaxValue)
            return false;

        int sampleRate = (int)header.SamplesPerSec;
        int channels = header.Channels;
        int bitsPerSample = header.BitsPerSample;

        switch (header.FormatTag)
        {
            case WaveFormatPcm:
                format = new AudioFormat(
                    sampleRate,
                    bitsPerSample,
                    bitsPerSample,
                    channels,
                    AudioFormat.DefaultChannelMask(channels),
                    IsFloat: false,
                    UseLegacyPcmHeader: true,
                    IsMixFormatFallback: isMixFormatFallback);
                return true;

            case WaveFormatIeeeFloat:
                format = new AudioFormat(
                    sampleRate,
                    bitsPerSample,
                    bitsPerSample,
                    channels,
                    AudioFormat.DefaultChannelMask(channels),
                    IsFloat: true,
                    UseLegacyPcmHeader: false,
                    IsMixFormatFallback: isMixFormatFallback);
                return true;

            case WaveFormatExtensibleTag:
                if (availableBytes < WaveFormatExtensibleSize || header.ExtraSize < WaveFormatExtensibleSize - WaveFormatExSize)
                    return false;
                var extensible = Marshal.PtrToStructure<WaveFormatExtensible>(pointer);
                bool isFloat;
                if (extensible.SubFormat == SubTypePcm) isFloat = false;
                else if (extensible.SubFormat == SubTypeIeeeFloat) isFloat = true;
                else return false;

                int validBits = extensible.ValidBitsPerSample > 0 && extensible.ValidBitsPerSample <= bitsPerSample
                    ? extensible.ValidBitsPerSample
                    : bitsPerSample;
                uint channelMask = extensible.ChannelMask != 0
                    ? extensible.ChannelMask
                    : AudioFormat.DefaultChannelMask(channels);

                format = new AudioFormat(
                    sampleRate,
                    bitsPerSample,
                    validBits,
                    channels,
                    channelMask,
                    IsFloat: isFloat,
                    UseLegacyPcmHeader: false,
                    IsMixFormatFallback: isMixFormatFallback);
                return true;

            default:
                return false;
        }
    }

    public static void WriteEndpointFormat(AudioFormat format, nint buffer)
    {
        ValidateFormat(format);
        if (format.UseLegacyPcmHeader)
        {
            ClearFormatBuffer(buffer);
            var header = BuildHeader(WaveFormatPcm, format.Channels, format.SampleRateHz, format.BitsPerSample, extraSize: 0);
            Marshal.StructureToPtr(header, buffer, false);
            return;
        }

        uint channelMask = format.ChannelMask != 0
            ? format.ChannelMask
            : AudioFormat.DefaultChannelMask(format.Channels);
        var extensible = new WaveFormatExtensible
        {
            Format = BuildHeader(WaveFormatExtensibleTag, format.Channels, format.SampleRateHz, format.BitsPerSample,
                extraSize: (ushort)(WaveFormatExtensibleSize - WaveFormatExSize)),
            ValidBitsPerSample = (ushort)format.ValidBitsPerSample,
            ChannelMask = channelMask,
            SubFormat = format.IsFloat ? SubTypeIeeeFloat : SubTypePcm
        };
        Marshal.StructureToPtr(extensible, buffer, false);
    }

    public static void WriteMixFormat(AudioFormat format, nint buffer)
    {
        ValidateFormat(format);
        uint channelMask = format.ChannelMask != 0
            ? format.ChannelMask
            : AudioFormat.DefaultChannelMask(format.Channels);
        var mix = new WaveFormatExtensible
        {
            Format = BuildHeader(WaveFormatExtensibleTag, format.Channels, format.SampleRateHz, bitsPerSample: 32,
                extraSize: (ushort)(WaveFormatExtensibleSize - WaveFormatExSize)),
            ValidBitsPerSample = 32,
            ChannelMask = channelMask,
            SubFormat = SubTypeIeeeFloat
        };
        Marshal.StructureToPtr(mix, buffer, false);
    }

    private static void ClearFormatBuffer(nint buffer)
    {
        int size = WaveFormatExtensibleSize;
        for (int i = 0; i < size; i++) Marshal.WriteByte(buffer, i, 0);
    }

    private static void ValidateFormat(AudioFormat format)
    {
        if (format.SampleRateHz <= 0 || format.Channels <= 0
            || format.BitsPerSample <= 0 || format.BitsPerSample % 8 != 0
            || format.ValidBitsPerSample <= 0 || format.ValidBitsPerSample > format.BitsPerSample)
            throw new ArgumentOutOfRangeException(nameof(format), "无效的音频格式参数。");
    }

    private static WaveFormatEx BuildHeader(ushort formatTag, int channels, int sampleRateHz, int bitsPerSample, ushort extraSize)
    {
        ushort blockAlign = checked((ushort)(channels * (bitsPerSample / 8)));
        uint avgBytesPerSec = checked((uint)sampleRateHz * blockAlign);
        return new WaveFormatEx
        {
            FormatTag = formatTag,
            Channels = checked((ushort)channels),
            SamplesPerSec = checked((uint)sampleRateHz),
            AvgBytesPerSec = avgBytesPerSec,
            BlockAlign = blockAlign,
            BitsPerSample = checked((ushort)bitsPerSample),
            ExtraSize = extraSize
        };
    }
}
