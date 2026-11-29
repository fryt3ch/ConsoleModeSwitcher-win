using System.Runtime.InteropServices;

namespace ConsoleModeSwitcher.Services;

internal static class DisplayConfigNative
{
    public const uint QdcAllPaths = 0x00000001;
    public const uint QdcOnlyActivePaths = 0x00000002;
    public const uint QdcVirtualModeAware = 0x00000010;

    public const uint SdcUseSuppliedDisplayConfig = 0x00000020;
    public const uint SdcApply = 0x00000080;
    public const uint SdcNoOptimization = 0x00000100;
    public const uint SdcSaveToDatabase = 0x00000200;
    public const uint SdcAllowChanges = 0x00000400;

    public const int ErrorSuccess = 0;
    public const int ErrorInsufficientBuffer = 122;

    public const uint ModeInfoTypeSource = 1;
    public const uint ModeInfoTypeTarget = 2;
    public const uint PathActive = 0x00000001;
    public const uint ModeIdxInvalid = 0xFFFFFFFF;

    private const uint DeviceInfoGetTargetName = 2;
    private const uint DeviceInfoGetAdvancedColorInfo = 9;
    private const uint DeviceInfoSetAdvancedColorState = 10;
    private const uint DeviceInfoGetAdvancedColorInfo2 = 15;
    private const uint DeviceInfoSetHdrState = 16;

    private const uint AdvancedColorSupportedMask = 1u << 0;
    private const uint AdvancedColorEnabledMask = 1u << 1;
    private const uint HdrSupportedMask = 1u << 4;
    private const uint HdrUserEnabledMask = 1u << 5;
    private const uint ActiveColorModeHdr = 2;

    [StructLayout(LayoutKind.Sequential)]
    public struct Luid
    {
        public uint LowPart;
        public uint HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Rational
    {
        public uint Numerator;
        public uint Denominator;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Region2D
    {
        public uint Cx;
        public uint Cy;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct PathSourceInfo
    {
        public Luid AdapterId;
        public uint Id;
        public uint ModeInfoIdx;
        public uint StatusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct PathTargetInfo
    {
        public Luid AdapterId;
        public uint Id;
        public uint ModeInfoIdx;
        public uint OutputTechnology;
        public uint Rotation;
        public uint Scaling;
        public Rational RefreshRate;
        public uint ScanLineOrdering;
        [MarshalAs(UnmanagedType.Bool)]
        public bool TargetAvailable;
        public uint StatusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct PathInfo
    {
        public PathSourceInfo SourceInfo;
        public PathTargetInfo TargetInfo;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct VideoSignalInfo
    {
        public ulong PixelRate;
        public Rational HSyncFreq;
        public Rational VSyncFreq;
        public Region2D ActiveSize;
        public Region2D TotalSize;
        public uint VideoStandard;
        public uint ScanLineOrdering;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct TargetMode
    {
        public VideoSignalInfo TargetVideoSignalInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct PointL
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct SourceMode
    {
        public uint Width;
        public uint Height;
        public uint PixelFormat;
        public PointL Position;
    }

    [StructLayout(LayoutKind.Explicit)]
    public struct ModeInfo
    {
        [FieldOffset(0)]
        public uint InfoType;

        [FieldOffset(4)]
        public uint Id;

        [FieldOffset(8)]
        public Luid AdapterId;

        [FieldOffset(16)]
        public TargetMode TargetMode;

        [FieldOffset(16)]
        public SourceMode SourceMode;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct DeviceInfoHeader
    {
        public uint Type;
        public uint Size;
        public Luid AdapterId;
        public uint Id;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct TargetDeviceName
    {
        public DeviceInfoHeader Header;
        public uint Flags;
        public uint OutputTechnology;
        public ushort EdidManufactureId;
        public ushort EdidProductCodeId;
        public uint ConnectorInstance;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string MonitorFriendlyDeviceName;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string MonitorDevicePath;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct GetAdvancedColorInfo
    {
        public DeviceInfoHeader Header;
        public uint Value;
        public uint ColorEncoding;
        public uint BitsPerColorChannel;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct GetAdvancedColorInfo2
    {
        public DeviceInfoHeader Header;
        public uint Value;
        public uint ColorEncoding;
        public uint BitsPerColorChannel;
        public uint ActiveColorMode;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct SetAdvancedColorState
    {
        public DeviceInfoHeader Header;
        public uint Value;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct SetHdrState
    {
        public DeviceInfoHeader Header;
        public uint Value;
    }

    public readonly record struct HdrState(bool Supported, bool Enabled, bool Active, bool Legacy);

    [DllImport("user32.dll")]
    private static extern int GetDisplayConfigBufferSizes(
        uint flags,
        out uint numPathArrayElements,
        out uint numModeInfoArrayElements);

    [DllImport("user32.dll")]
    private static extern int QueryDisplayConfig(
        uint flags,
        ref uint numPathArrayElements,
        [Out] PathInfo[] pathInfoArray,
        ref uint numModeInfoArrayElements,
        [Out] ModeInfo[] modeInfoArray,
        IntPtr currentTopologyId);

    [DllImport("user32.dll")]
    private static extern int SetDisplayConfig(
        uint numPathArrayElements,
        [In] PathInfo[] pathArray,
        uint numModeInfoArrayElements,
        [In] ModeInfo[] modeInfoArray,
        uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int DisplayConfigGetDeviceInfo(ref TargetDeviceName deviceName);

    [DllImport("user32.dll")]
    private static extern int DisplayConfigGetDeviceInfo(ref GetAdvancedColorInfo info);

    [DllImport("user32.dll")]
    private static extern int DisplayConfigGetDeviceInfo(ref GetAdvancedColorInfo2 info);

    [DllImport("user32.dll")]
    private static extern int DisplayConfigSetDeviceInfo(ref SetAdvancedColorState state);

    [DllImport("user32.dll")]
    private static extern int DisplayConfigSetDeviceInfo(ref SetHdrState state);

    public static bool TryQuery(uint flags, out PathInfo[] paths, out ModeInfo[] modes, out int error)
    {
        paths = Array.Empty<PathInfo>();
        modes = Array.Empty<ModeInfo>();
        error = 0;

        for (var attempt = 0; attempt < 3; attempt++)
        {
            error = GetDisplayConfigBufferSizes(flags, out var pathCount, out var modeCount);
            if (error != ErrorSuccess)
            {
                return false;
            }

            var pathArray = new PathInfo[pathCount];
            var modeArray = new ModeInfo[modeCount];
            var localPathCount = pathCount;
            var localModeCount = modeCount;

            error = QueryDisplayConfig(
                flags,
                ref localPathCount,
                pathArray,
                ref localModeCount,
                modeArray,
                IntPtr.Zero);

            if (error == ErrorSuccess)
            {
                if (localPathCount < pathArray.Length)
                {
                    Array.Resize(ref pathArray, (int)localPathCount);
                }

                if (localModeCount < modeArray.Length)
                {
                    Array.Resize(ref modeArray, (int)localModeCount);
                }

                paths = pathArray;
                modes = modeArray;
                return true;
            }

            if (error != ErrorInsufficientBuffer)
            {
                return false;
            }

            Thread.Sleep(50);
        }

        return false;
    }

    public static bool TrySet(PathInfo[] paths, ModeInfo[] modes, out int error)
    {
        var flags = SdcApply | SdcUseSuppliedDisplayConfig | SdcSaveToDatabase | SdcNoOptimization;

        error = SetDisplayConfig((uint)paths.Length, paths, (uint)modes.Length, modes, flags);
        if (error == ErrorSuccess)
        {
            return true;
        }

        AppLogger.Warn($"SetDisplayConfig failed ({error}); retrying with SDC_ALLOW_CHANGES.");

        error = SetDisplayConfig(
            (uint)paths.Length,
            paths,
            (uint)modes.Length,
            modes,
            flags | SdcAllowChanges);

        return error == ErrorSuccess;
    }

    public static TargetDeviceName? TryGetTargetName(Luid adapterId, uint targetId)
    {
        var name = new TargetDeviceName
        {
            Header = new DeviceInfoHeader
            {
                Type = DeviceInfoGetTargetName,
                Size = (uint)Marshal.SizeOf<TargetDeviceName>(),
                AdapterId = adapterId,
                Id = targetId,
            },
            MonitorFriendlyDeviceName = string.Empty,
            MonitorDevicePath = string.Empty,
        };

        return DisplayConfigGetDeviceInfo(ref name) == ErrorSuccess ? name : null;
    }

    public static HdrState? TryGetHdrState(Luid adapterId, uint targetId)
    {
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
        {
            var info2 = new GetAdvancedColorInfo2
            {
                Header = CreateDeviceInfoHeader(
                    DeviceInfoGetAdvancedColorInfo2,
                    (uint)Marshal.SizeOf<GetAdvancedColorInfo2>(),
                    adapterId,
                    targetId),
            };

            if (DisplayConfigGetDeviceInfo(ref info2) == ErrorSuccess)
            {
                var supported = (info2.Value & HdrSupportedMask) != 0;
                var enabled = (info2.Value & HdrUserEnabledMask) != 0;
                var active = info2.ActiveColorMode == ActiveColorModeHdr;
                return new HdrState(supported, enabled, active, Legacy: false);
            }
        }

        var legacy = new GetAdvancedColorInfo
        {
            Header = CreateDeviceInfoHeader(
                DeviceInfoGetAdvancedColorInfo,
                (uint)Marshal.SizeOf<GetAdvancedColorInfo>(),
                adapterId,
                targetId),
        };

        if (DisplayConfigGetDeviceInfo(ref legacy) != ErrorSuccess)
        {
            return null;
        }

        var legacySupported = (legacy.Value & AdvancedColorSupportedMask) != 0;
        var legacyEnabled = (legacy.Value & AdvancedColorEnabledMask) != 0;
        return new HdrState(legacySupported, legacyEnabled, legacyEnabled, Legacy: true);
    }

    public static bool TrySetHdrState(Luid adapterId, uint targetId, bool enabled, out int error)
    {
        error = 0;

        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
        {
            var setHdr = new SetHdrState
            {
                Header = CreateDeviceInfoHeader(
                    DeviceInfoSetHdrState,
                    (uint)Marshal.SizeOf<SetHdrState>(),
                    adapterId,
                    targetId),
                Value = enabled ? 1u : 0u,
            };

            error = DisplayConfigSetDeviceInfo(ref setHdr);
            if (error == ErrorSuccess)
            {
                return true;
            }
        }

        var legacy = new SetAdvancedColorState
        {
            Header = CreateDeviceInfoHeader(
                DeviceInfoSetAdvancedColorState,
                (uint)Marshal.SizeOf<SetAdvancedColorState>(),
                adapterId,
                targetId),
            Value = enabled ? 1u : 0u,
        };

        error = DisplayConfigSetDeviceInfo(ref legacy);
        return error == ErrorSuccess;
    }

    private static DeviceInfoHeader CreateDeviceInfoHeader(
        uint type,
        uint size,
        Luid adapterId,
        uint targetId) => new()
        {
            Type = type,
            Size = size,
            AdapterId = adapterId,
            Id = targetId,
        };
}
