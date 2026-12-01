using System;
using System.Runtime.InteropServices;

namespace Lyrious.Desktop;

/// <summary>
/// Where this computer's MIDI inputs and outputs are connected, by their index (as DryWetMIDI lists them),
/// so devices with the same name can be told apart: on macOS a USB device's location (its socket, as
/// CoreMIDI tells it; for one that isn't USB, its unique id), on Windows the port's device path (which
/// for a USB device without a serial number holds the socket it's in). Null when it can't be told.
/// </summary>
internal static class MidiPortLocations
{
    public static string? Input(int index)
    {
        try
        {
            return OperatingSystem.IsMacOS() ? Mac.Location(source: true, index)
                : OperatingSystem.IsWindows() ? Windows.Location(input: true, index)
                : null;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Couldn't tell where MIDI input {index} is: {ex.Message}");
            return null;
        }
    }

    public static string? Output(int index)
    {
        try
        {
            return OperatingSystem.IsMacOS() ? Mac.Location(source: false, index)
                : OperatingSystem.IsWindows() ? Windows.Location(input: false, index)
                : null;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Couldn't tell where MIDI output {index} is: {ex.Message}");
            return null;
        }
    }

    /// <summary>CoreMIDI: an endpoint's device's USB location, else (a virtual or network port, with no device) the endpoint's unique id.</summary>
    private static class Mac
    {
        private const string CoreMidi = "/System/Library/Frameworks/CoreMIDI.framework/CoreMIDI";

        [DllImport(CoreMidi)] private static extern nuint MIDIGetNumberOfSources();
        [DllImport(CoreMidi)] private static extern uint MIDIGetSource(nuint index);
        [DllImport(CoreMidi)] private static extern nuint MIDIGetNumberOfDestinations();
        [DllImport(CoreMidi)] private static extern uint MIDIGetDestination(nuint index);
        [DllImport(CoreMidi)] private static extern int MIDIEndpointGetEntity(uint endpoint, out uint entity);
        [DllImport(CoreMidi)] private static extern int MIDIEntityGetDevice(uint entity, out uint device);
        [DllImport(CoreMidi)] private static extern int MIDIObjectGetIntegerProperty(uint obj, IntPtr propertyId, out int value);

        [DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
        private static extern IntPtr CFStringCreateWithCString(IntPtr allocator, string text, uint encoding);

        // The property names as CoreMIDI keys them (CFStrings, made once; "USBLocationID" isn't exported as a symbol).
        private const uint Utf8 = 0x08000100;
        private static readonly Lazy<(IntPtr UsbLocation, IntPtr UniqueId)> Properties = new(() =>
            (CFStringCreateWithCString(IntPtr.Zero, "USBLocationID", Utf8), CFStringCreateWithCString(IntPtr.Zero, "uniqueID", Utf8)));

        public static string? Location(bool source, int index)
        {
            var count = source ? MIDIGetNumberOfSources() : MIDIGetNumberOfDestinations();
            if (index < 0 || (nuint)index >= count)
            {
                return null;
            }

            var endpoint = source ? MIDIGetSource((nuint)index) : MIDIGetDestination((nuint)index);
            if (endpoint == 0)
            {
                return null;
            }

            var (usbLocation, uniqueId) = Properties.Value;
            if (MIDIEndpointGetEntity(endpoint, out var entity) == 0 && entity != 0
                && MIDIEntityGetDevice(entity, out var device) == 0 && device != 0
                && MIDIObjectGetIntegerProperty(device, usbLocation, out var location) == 0 && location != 0)
            {
                return $"usb:{location:X8}";
            }

            return MIDIObjectGetIntegerProperty(endpoint, uniqueId, out var id) == 0 ? $"id:{id}" : null;
        }
    }

    /// <summary>WinMM: a port's device interface path (without its interface class), asked of its driver.</summary>
    private static class Windows
    {
        // DRV_RESERVED + 12 and + 13 (mmddk.h): the port's device interface path, and its size in bytes.
        private const uint QueryDeviceInterface = 0x0800 + 12;
        private const uint QueryDeviceInterfaceSize = 0x0800 + 13;

        [DllImport("winmm.dll")] private static extern int midiInMessage(IntPtr device, uint message, IntPtr parameter1, IntPtr parameter2);
        [DllImport("winmm.dll")] private static extern int midiOutMessage(IntPtr device, uint message, IntPtr parameter1, IntPtr parameter2);

        public static string? Location(bool input, int index)
        {
            int Ask(uint message, IntPtr parameter1, IntPtr parameter2) => input
                ? midiInMessage(index, message, parameter1, parameter2)
                : midiOutMessage(index, message, parameter1, parameter2);

            var sizeHolder = Marshal.AllocHGlobal(sizeof(uint));
            try
            {
                if (Ask(QueryDeviceInterfaceSize, sizeHolder, IntPtr.Zero) != 0)
                {
                    return null;
                }

                var size = Marshal.ReadInt32(sizeHolder);
                if (size <= 2)
                {
                    return null;
                }

                var buffer = Marshal.AllocHGlobal(size);
                try
                {
                    if (Ask(QueryDeviceInterface, buffer, size) != 0)
                    {
                        return null;
                    }

                    // "\\?\USB#VID_0582&PID_012F&MI_01#7&2A7F5E3&0&0001#{guid}\global": the part between the
                    // first and the last '#', which names the device and where it's connected.
                    var path = Marshal.PtrToStringUni(buffer) ?? "";
                    var first = path.IndexOf('#');
                    var last = path.LastIndexOf('#');
                    return first >= 0 && last > first ? path[(first + 1)..last] : path.Length > 0 ? path : null;
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                }
            }
            finally
            {
                Marshal.FreeHGlobal(sizeHolder);
            }
        }
    }
}
