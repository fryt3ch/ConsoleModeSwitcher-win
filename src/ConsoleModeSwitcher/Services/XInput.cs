using System.Runtime.InteropServices;

namespace ConsoleModeSwitcher.Services;

[StructLayout(LayoutKind.Sequential)]
public struct XINPUT_GAMEPAD
{
    public ushort wButtons;
    public byte bLeftTrigger;
    public byte bRightTrigger;
    public short sThumbLX;
    public short sThumbLY;
    public short sThumbRX;
    public short sThumbRY;
}

[StructLayout(LayoutKind.Sequential)]
public struct XINPUT_STATE
{
    public uint dwPacketNumber;
    public XINPUT_GAMEPAD Gamepad;
}

public static class XInput
{
    private delegate uint GetStateDelegate(uint dwUserIndex, ref XINPUT_STATE pState);

    private static GetStateDelegate? _getState;
    private static bool _resolved;

    private const ushort GuideButtonMask = 0x0400;

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadLibrary(string lpFileName);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Ansi)]
    private static extern IntPtr GetProcAddress(IntPtr hModule, string lpProcName);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GetProcAddress(IntPtr hModule, IntPtr lpProcName);

    private static void Resolve()
    {
        if (_resolved)
        {
            return;
        }

        _resolved = true;
        var dlls = new[] { "xinput1_4.dll", "xinput1_3.dll", "xinput9_1_0.dll" };

        foreach (var dll in dlls)
        {
            var module = LoadLibrary(dll);
            if (module == IntPtr.Zero)
            {
                continue;
            }

            var ordinal = GetProcAddress(module, (IntPtr)100);
            if (ordinal != IntPtr.Zero)
            {
                _getState = Marshal.GetDelegateForFunctionPointer<GetStateDelegate>(ordinal);
                return;
            }

            var named = GetProcAddress(module, "XInputGetState");
            if (named != IntPtr.Zero)
            {
                _getState = Marshal.GetDelegateForFunctionPointer<GetStateDelegate>(named);
                return;
            }
        }

        AppLogger.Warn("XInputGetState could not be resolved.");
    }

    public static uint GetState(uint userIndex, ref XINPUT_STATE state)
    {
        if (!_resolved)
        {
            Resolve();
        }

        return _getState is not null ? _getState(userIndex, ref state) : 0x8007007E;
    }

    public static int GetConnectedControllerCount()
    {
        var count = 0;

        for (uint i = 0; i < 4; i++)
        {
            var state = new XINPUT_STATE();
            if (GetState(i, ref state) == 0)
            {
                count++;
            }
        }

        return count;
    }

    public static bool IsControllerConnected() => GetConnectedControllerCount() > 0;

    public static bool IsGuideButtonPressed()
    {
        for (uint i = 0; i < 4; i++)
        {
            var state = new XINPUT_STATE();
            if (GetState(i, ref state) == 0 && (state.Gamepad.wButtons & GuideButtonMask) != 0)
            {
                return true;
            }
        }

        return false;
    }
}

public static class NativeKeys
{
    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    private const int VkLWin = 0x5B;
    private const int VkRWin = 0x5C;

    public static bool IsWinHeld()
    {
        var left = GetAsyncKeyState(VkLWin);
        var right = GetAsyncKeyState(VkRWin);
        return ((left & 0x8000) != 0) || ((right & 0x8000) != 0);
    }
}
