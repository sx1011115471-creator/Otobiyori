// BY @YUZUCREATION
using System.Runtime.InteropServices;

namespace Otobiyori;

internal static class WindowTransitions
{
    internal static void Apply(IntPtr handle, bool enabled)
    {
        if (handle == IntPtr.Zero) return;
        const int transitionsForcedDisabled = 3; // DWMWA_TRANSITIONS_FORCEDISABLED
        var disabled = enabled ? 0 : 1;
        DwmSetWindowAttribute(handle, transitionsForcedDisabled, ref disabled, sizeof(int));
    }

    [DllImport("dwmapi.dll", ExactSpelling = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
