using System.Runtime.InteropServices;

using Microsoft.Win32;

namespace Kautuka.Monitor;

internal static class HostPower
{
    private const string key = @"HKEY_CURRENT_USER\Software\Kautuka\Monitor";
    private const string value = "KeepAwakeOnPower";
    private static bool sleepRequestActive;

    public static bool Enabled => Registry.GetValue(key, value, 0) is 1;

    public static void SetEnabled(bool enabled)
        => Registry.SetValue(key, value, enabled ? 1 : 0);

    public static int Watch()
    {
        try
        {
            while (Enabled)
            {
                if (!Apply(true))
                    return 1;
                Thread.Sleep(TimeSpan.FromSeconds(5));
            }
            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return 1;
        }
        finally
        {
            _ = Apply(false);
        }
    }

    // The request belongs to the calling thread and is released when that thread exits.
    public static bool Apply(bool enabled)
    {
        const uint continuous = 0x80000000;
        const uint systemRequired = 1;
        bool onPower = enabled && GetSystemPowerStatus(out PowerStatus status) && status.AcLineStatus == 1;
        if (onPower == sleepRequestActive)
            return true;
        if (SetThreadExecutionState(onPower ? continuous | systemRequired : continuous) != 0)
            sleepRequestActive = onPower;
        else
            return false;
        return true;
    }

    [StructLayout(LayoutKind.Sequential, Size = 12)]
    private struct PowerStatus
    {
        public byte AcLineStatus;
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool GetSystemPowerStatus(out PowerStatus status);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint SetThreadExecutionState(uint flags);
}
