using System.Runtime.InteropServices;

namespace ConsoleModeSwitcher.Services;

[Flags]
public enum AudioDeviceState
{
    Active = 0x1,
    Disabled = 0x2,
    NotPresent = 0x4,
    Unplugged = 0x8,
}

public sealed class AudioDeviceInfo
{
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public AudioDeviceState State { get; init; }
    public bool IsDefault { get; init; }
}

internal static class AudioDeviceNative
{
    private const uint ClsCtxAll = 0x17;
    private const uint StgmRead = 0;
    private const uint AllDeviceStates = 0x0F;
    private const ushort VtLpwstr = 31;

    private const int EDataFlowRender = 0;
    private const int ERoleConsole = 0;
    private const int ERoleMultimedia = 1;
    private const int ERoleCommunications = 2;

    private static readonly Guid MMDeviceEnumeratorClsid = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    private static readonly Guid MMDeviceEnumeratorIid = new("A95664D2-9614-4F35-A746-DE8DB63617E6");
    private static readonly Guid PolicyConfigClientClsid = new("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9");
    private static readonly Guid PolicyConfigIid = new("F8679F50-850A-41CF-9C72-430F290290C8");

    private static readonly PropertyKey FriendlyNameKey = new()
    {
        FormatId = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"),
        PropertyId = 14,
    };

    public static IReadOnlyList<AudioDeviceInfo> EnumerateRenderDevices()
    {
        var result = new List<AudioDeviceInfo>();
        var enumerator = IntPtr.Zero;
        var collection = IntPtr.Zero;

        try
        {
            enumerator = CreateInstance(MMDeviceEnumeratorClsid, MMDeviceEnumeratorIid);
            if (enumerator == IntPtr.Zero)
            {
                return result;
            }

            var defaultIds = GetDefaultIds(enumerator);

            var enumAudioEndpoints = GetMethod<EnumAudioEndpointsDelegate>(enumerator, 3);
            if (enumAudioEndpoints(enumerator, EDataFlowRender, AllDeviceStates, out collection) != 0 ||
                collection == IntPtr.Zero)
            {
                return result;
            }

            var getCount = GetMethod<GetCountDelegate>(collection, 3);
            var getItem = GetMethod<ItemDelegate>(collection, 4);

            if (getCount(collection, out var count) != 0)
            {
                return result;
            }

            for (uint i = 0; i < count; i++)
            {
                if (getItem(collection, i, out var device) != 0 || device == IntPtr.Zero)
                {
                    continue;
                }

                try
                {
                    var id = GetDeviceId(device);
                    if (string.IsNullOrWhiteSpace(id))
                    {
                        continue;
                    }

                    result.Add(new AudioDeviceInfo
                    {
                        Id = id,
                        Name = GetFriendlyName(device),
                        State = GetStateValue(device),
                        IsDefault = defaultIds.Contains(id),
                    });
                }
                finally
                {
                    ComRelease(device);
                }
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("Failed to enumerate audio output devices", ex);
        }
        finally
        {
            ComRelease(collection);
            ComRelease(enumerator);
        }

        return result
            .OrderByDescending(device => device.IsDefault)
            .ThenBy(device => StateOrder(device.State))
            .ThenBy(device => device.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static int StateOrder(AudioDeviceState state) => state switch
    {
        AudioDeviceState.Active => 0,
        AudioDeviceState.Unplugged => 1,
        AudioDeviceState.Disabled => 2,
        _ => 3,
    };

    public static AudioEndpointRef? GetDefaultOutput()
    {
        var enumerator = IntPtr.Zero;

        try
        {
            enumerator = CreateInstance(MMDeviceEnumeratorClsid, MMDeviceEnumeratorIid);
            if (enumerator == IntPtr.Zero)
            {
                return null;
            }

            var getDefault = GetMethod<GetDefaultAudioEndpointDelegate>(enumerator, 4);
            if (getDefault(enumerator, EDataFlowRender, ERoleMultimedia, out var device) != 0 ||
                device == IntPtr.Zero)
            {
                return null;
            }

            try
            {
                var id = GetDeviceId(device);
                return string.IsNullOrWhiteSpace(id)
                    ? null
                    : new AudioEndpointRef { Id = id, Name = GetFriendlyName(device) };
            }
            finally
            {
                ComRelease(device);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("Failed to read the default audio device", ex);
            return null;
        }
        finally
        {
            ComRelease(enumerator);
        }
    }

    public static AudioDeviceState GetDeviceState(string deviceId)
    {
        var enumerator = IntPtr.Zero;

        try
        {
            enumerator = CreateInstance(MMDeviceEnumeratorClsid, MMDeviceEnumeratorIid);
            if (enumerator == IntPtr.Zero)
            {
                return AudioDeviceState.NotPresent;
            }

            var getDevice = GetMethod<GetDeviceDelegate>(enumerator, 5);
            if (getDevice(enumerator, deviceId, out var device) != 0 || device == IntPtr.Zero)
            {
                return AudioDeviceState.NotPresent;
            }

            try
            {
                return GetStateValue(device);
            }
            finally
            {
                ComRelease(device);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("Failed to read the audio device state", ex);
            return AudioDeviceState.NotPresent;
        }
        finally
        {
            ComRelease(enumerator);
        }
    }

    public static bool SetDefaultDevice(string deviceId, out int error)
    {
        error = 0;
        var policy = IntPtr.Zero;

        try
        {
            policy = CreateInstance(PolicyConfigClientClsid, PolicyConfigIid);
            if (policy == IntPtr.Zero)
            {
                error = Marshal.GetHRForLastWin32Error();
                AppLogger.Error("Failed to create the audio policy config object.");
                return false;
            }

            var setDefault = GetMethod<SetDefaultEndpointDelegate>(policy, 13);

            foreach (var role in new[] { ERoleConsole, ERoleMultimedia, ERoleCommunications })
            {
                var hr = setDefault(policy, deviceId, role);
                if (hr != 0 && error == 0)
                {
                    error = hr;
                }
            }

            return error == 0;
        }
        catch (Exception ex)
        {
            AppLogger.Error("Failed to set the default audio device", ex);
            error = ex.HResult;
            return false;
        }
        finally
        {
            ComRelease(policy);
        }
    }

    private static HashSet<string> GetDefaultIds(IntPtr enumerator)
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var getDefault = GetMethod<GetDefaultAudioEndpointDelegate>(enumerator, 4);

        foreach (var role in new[] { ERoleConsole, ERoleMultimedia, ERoleCommunications })
        {
            if (getDefault(enumerator, EDataFlowRender, role, out var device) != 0 ||
                device == IntPtr.Zero)
            {
                continue;
            }

            try
            {
                var id = GetDeviceId(device);
                if (!string.IsNullOrWhiteSpace(id))
                {
                    ids.Add(id);
                }
            }
            finally
            {
                ComRelease(device);
            }
        }

        return ids;
    }

    private static string GetFriendlyName(IntPtr device)
    {
        var store = IntPtr.Zero;

        try
        {
            var openPropertyStore = GetMethod<OpenPropertyStoreDelegate>(device, 4);
            if (openPropertyStore(device, StgmRead, out store) != 0 || store == IntPtr.Zero)
            {
                return string.Empty;
            }

            var getValue = GetMethod<GetValueDelegate>(store, 5);
            var key = FriendlyNameKey;

            if (getValue(store, ref key, out var value) != 0)
            {
                return string.Empty;
            }

            try
            {
                return value.VarType == VtLpwstr && value.PointerValue != IntPtr.Zero
                    ? Marshal.PtrToStringUni(value.PointerValue) ?? string.Empty
                    : string.Empty;
            }
            finally
            {
                PropVariantClear(ref value);
            }
        }
        catch
        {
            return string.Empty;
        }
        finally
        {
            ComRelease(store);
        }
    }

    private static string GetDeviceId(IntPtr device)
    {
        var getId = GetMethod<GetIdDelegate>(device, 5);
        if (getId(device, out var idPointer) != 0 || idPointer == IntPtr.Zero)
        {
            return string.Empty;
        }

        try
        {
            return Marshal.PtrToStringUni(idPointer) ?? string.Empty;
        }
        finally
        {
            Marshal.FreeCoTaskMem(idPointer);
        }
    }

    private static AudioDeviceState GetStateValue(IntPtr device)
    {
        var getState = GetMethod<GetStateDelegate>(device, 6);
        return getState(device, out var state) == 0
            ? (AudioDeviceState)state
            : AudioDeviceState.NotPresent;
    }

    private static IntPtr CreateInstance(Guid clsid, Guid iid)
    {
        var hr = CoCreateInstance(ref clsid, IntPtr.Zero, ClsCtxAll, ref iid, out var instance);
        if (hr != 0)
        {
            AppLogger.Warn($"CoCreateInstance failed for {clsid} ({hr}).");
            return IntPtr.Zero;
        }

        return instance;
    }

    private static T GetMethod<T>(IntPtr instance, int slot) where T : Delegate
    {
        var vtable = Marshal.ReadIntPtr(instance);
        var method = Marshal.ReadIntPtr(vtable, slot * IntPtr.Size);
        return Marshal.GetDelegateForFunctionPointer<T>(method);
    }

    private static void ComRelease(IntPtr instance)
    {
        if (instance == IntPtr.Zero)
        {
            return;
        }

        try
        {
            var release = GetMethod<ReleaseDelegate>(instance, 2);
            release(instance);
        }
        catch
        {
            // Ignore release failures.
        }
    }

    [DllImport("ole32.dll")]
    private static extern int CoCreateInstance(
        ref Guid rclsid,
        IntPtr pUnkOuter,
        uint dwClsContext,
        ref Guid riid,
        out IntPtr ppv);

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PropVariant pvar);

    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyKey
    {
        public Guid FormatId;
        public uint PropertyId;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct PropVariant
    {
        [FieldOffset(0)]
        public ushort VarType;

        [FieldOffset(8)]
        public IntPtr PointerValue;
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate uint ReleaseDelegate(IntPtr self);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int EnumAudioEndpointsDelegate(IntPtr self, int dataFlow, uint stateMask, out IntPtr devices);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int GetDefaultAudioEndpointDelegate(IntPtr self, int dataFlow, int role, out IntPtr device);

    [UnmanagedFunctionPointer(CallingConvention.Winapi, CharSet = CharSet.Unicode)]
    private delegate int GetDeviceDelegate(
        IntPtr self,
        [MarshalAs(UnmanagedType.LPWStr)] string id,
        out IntPtr device);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int GetCountDelegate(IntPtr self, out uint count);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int ItemDelegate(IntPtr self, uint index, out IntPtr device);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int OpenPropertyStoreDelegate(IntPtr self, uint stgmAccess, out IntPtr store);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int GetValueDelegate(IntPtr self, ref PropertyKey key, out PropVariant value);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int GetIdDelegate(IntPtr self, out IntPtr id);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int GetStateDelegate(IntPtr self, out uint state);

    [UnmanagedFunctionPointer(CallingConvention.Winapi, CharSet = CharSet.Unicode)]
    private delegate int SetDefaultEndpointDelegate(
        IntPtr self,
        [MarshalAs(UnmanagedType.LPWStr)] string deviceId,
        int role);
}
