using System;
using System.Runtime.InteropServices;

namespace Lyrious.Desktop;

/// <summary>
/// Keeps the computer's screen on while the app runs: it doesn't dim, lock or go to sleep when nobody touches
/// it, so the lyrics stay in sight on stage. On the Mac a power assertion (as a video player holds), on Windows
/// the thread's execution state; both end by themselves when the app quits. Elsewhere (Linux) nothing.
/// </summary>
internal static class ScreenAwake
{
    // The Mac's assertion, held as long as the app runs (released by the system when it quits).
    private static uint macAssertion;

    /// <summary>Keeps the screen on from now on, where the platform allows it (once, at start).</summary>
    public static void Keep()
    {
        try
        {
            if (OperatingSystem.IsMacOS())
            {
                var type = CFStringCreateWithCString(IntPtr.Zero, "PreventUserIdleDisplaySleep", CFStringEncodingUTF8);
                var reason = CFStringCreateWithCString(IntPtr.Zero, "Lyrious keeps the lyrics in sight", CFStringEncodingUTF8);
                try
                {
                    IOPMAssertionCreateWithName(type, AssertionLevelOn, reason, out macAssertion);
                }
                finally
                {
                    CFRelease(type);
                    CFRelease(reason);
                }
            }
            else if (OperatingSystem.IsWindows())
            {
                // Continuous: it stays so for this thread (the app's main one) until the app quits.
                SetThreadExecutionState(EsContinuous | EsDisplayRequired | EsSystemRequired);
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            System.Diagnostics.Debug.WriteLine($"Couldn't keep the screen on: {ex.Message}");
        }
    }

    private const uint AssertionLevelOn = 255;
    private const uint CFStringEncodingUTF8 = 0x08000100;
    private const uint EsContinuous = 0x80000000;
    private const uint EsSystemRequired = 0x00000001;
    private const uint EsDisplayRequired = 0x00000002;

    [DllImport("/System/Library/Frameworks/IOKit.framework/IOKit")]
    private static extern int IOPMAssertionCreateWithName(IntPtr type, uint level, IntPtr name, out uint id);

    [DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
    private static extern IntPtr CFStringCreateWithCString(IntPtr allocator, [MarshalAs(UnmanagedType.LPUTF8Str)] string text, uint encoding);

    [DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
    private static extern void CFRelease(IntPtr value);

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint flags);
}
