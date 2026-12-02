using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Lyrious.UILib;
using Melanchall.DryWetMidi.Common;
using Melanchall.DryWetMidi.Core;
using Melanchall.DryWetMidi.Multimedia;

namespace Lyrious.Desktop;

/// <summary>
/// Sends MIDI on every MIDI output of this computer (Windows and macOS, through DryWetMIDI). The
/// outputs are looked up at each send, so one plugged in since is used too. Sent in the background,
/// one batch after the other in the order asked for; an output that fails is skipped. Also routes MIDI
/// from inputs to outputs (see <see cref="IMidiRouter"/>): each routed input is connected to its outputs,
/// which get everything that comes in on it. And listens to every input (see <see cref="IMidiListener"/>),
/// the routed ones through the routing (an input may be opened only once, on Windows).
/// </summary>
internal sealed class DesktopMidiOutput : IMidiOutput, IMidiRequester, IMidiRouter, IMidiListener
{
    // Listening: who's given what comes in, the inputs opened for it (those not routed), and a look for
    // inputs plugged in or out every few seconds.
    private Action<byte[]>? listener;
    private readonly List<InputDevice> listenedInputs = [];
    private readonly HashSet<int> routedIndices = [];
    private System.Threading.Timer? listenWatch;
    private int listenedCount = -1;

    // The routing now: the inputs listened to, their connections, and the outputs held open for them.
    private readonly List<InputDevice> routedInputs = [];
    private readonly List<DevicesConnector> connectors = [];
    // (by their index, as DryWetMIDI lists them)
    private readonly Dictionary<int, OutputDevice> routedOutputs = [];

    public Task<MidiDevices> GetDevicesAsync() => Task.FromResult(new MidiDevices(Inputs(), Outputs()));

    /// <summary>The inputs there are now, by their index: their names and where they're connected.</summary>
    private static List<MidiPort> Inputs()
    {
        var ports = new List<MidiPort>();
        try
        {
            for (var index = 0; index < InputDevice.GetDevicesCount(); index++)
            {
                using var device = InputDevice.GetByIndex(index);
                ports.Add(new MidiPort(device.Name, MidiPortLocations.Input(index)));
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"MIDI isn't available: {ex.Message}");
        }

        return ports;
    }

    /// <summary>The outputs there are now, by their index: their names and where they're connected.</summary>
    private static List<MidiPort> Outputs()
    {
        var ports = new List<MidiPort>();
        try
        {
            for (var index = 0; index < OutputDevice.GetDevicesCount(); index++)
            {
                using var device = OutputDevice.GetByIndex(index);
                ports.Add(new MidiPort(device.Name, MidiPortLocations.Output(index)));
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"MIDI isn't available: {ex.Message}");
        }

        return ports;
    }

    public void Listen(Action<byte[]>? received)
    {
        lock (gate)
        {
            listener = received;
            RestartListening();
            listenWatch?.Dispose();
            listenWatch = received == null ? null : new System.Threading.Timer(_ =>
            {
                // Inputs plugged in or out: listened to again.
                try
                {
                    if (InputDevice.GetDevicesCount() != Volatile.Read(ref listenedCount))
                    {
                        lock (gate)
                        {
                            RestartListening();
                        }
                    }
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"MIDI isn't available: {ex.Message}");
                }
            }, null, TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(3));
        }
    }

    /// <summary>The inputs not routed opened (again) for listening, while listening (the routed ones are heard through the routing).</summary>
    private void RestartListening()
    {
        foreach (var input in listenedInputs)
        {
            try
            {
                input.StopEventsListening();
            }
            catch (Exception)
            {
                // Unplugged meanwhile.
            }

            input.EventReceived -= OnInputEvent;
            input.Dispose();
        }

        listenedInputs.Clear();
        listenedCount = -1;
        if (listener == null)
        {
            return;
        }

        try
        {
            var count = InputDevice.GetDevicesCount();
            for (var index = 0; index < count; index++)
            {
                if (routedIndices.Contains(index))
                {
                    continue;
                }

                try
                {
                    var input = InputDevice.GetByIndex(index);
                    input.EventReceived += OnInputEvent;
                    input.StartEventsListening();
                    listenedInputs.Add(input);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"Couldn't listen to MIDI input {index}: {ex.Message}");
                }
            }

            listenedCount = count;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"MIDI isn't available: {ex.Message}");
        }
    }

    /// <summary>A program or control change in on an input: given to the listener (the other messages aren't needed).</summary>
    private void OnInputEvent(object? sender, MidiEventReceivedEventArgs e)
    {
        byte[]? message = e.Event switch
        {
            ProgramChangeEvent program => [(byte)(0xC0 | program.Channel), program.ProgramNumber],
            ControlChangeEvent control => [(byte)(0xB0 | control.Channel), control.ControlNumber, control.ControlValue],
            _ => null,
        };
        if (message != null)
        {
            listener?.Invoke(message);
        }
    }

    public void SetRoutes(IReadOnlyList<MidiRoute> routes)
    {
        lock (gate)
        {
            StopRouting();
            SetRoutesNow(routes);
            // The inputs routed now are heard through the routing; the others are opened for listening.
            RestartListening();
        }
    }

    private void SetRoutesNow(IReadOnlyList<MidiRoute> routes)
    {
        {
            if (routes.Count == 0)
            {
                return;
            }

            // Each route's devices among those there are (by name, those in the same place first), by index.
            var inputs = Inputs();
            var outputs = Outputs();
            var found = routes
                .Select(route => (Input: MidiRouting.Find(route.Input, inputs), Output: MidiRouting.Find(route.Output, outputs)))
                .Where(route => route.Input != null && route.Output != null)
                .Distinct();
            foreach (var byInput in found.GroupBy(route => route.Input!))
            {
                try
                {
                    var inputIndex = inputs.IndexOf(byInput.Key);
                    var input = InputDevice.GetByIndex(inputIndex);
                    var targets = new List<IOutputDevice>();
                    foreach (var (_, port) in byInput)
                    {
                        try
                        {
                            var index = outputs.IndexOf(port!);
                            if (!routedOutputs.TryGetValue(index, out var output))
                            {
                                output = OutputDevice.GetByIndex(index);
                                output.PrepareForEventsSending();
                                routedOutputs[index] = output;
                            }

                            targets.Add(output);
                        }
                        catch (Exception ex)
                        {
                            // Unplugged meanwhile: left out.
                            System.Diagnostics.Debug.WriteLine($"Couldn't route to {port!.Name}: {ex.Message}");
                        }
                    }

                    if (targets.Count == 0)
                    {
                        input.Dispose();
                        continue;
                    }

                    var connector = new DevicesConnector(input, targets.ToArray());
                    connector.Connect();
                    input.EventReceived += OnInputEvent;
                    input.StartEventsListening();
                    connectors.Add(connector);
                    routedInputs.Add(input);
                    routedIndices.Add(inputIndex);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"Couldn't route from {byInput.Key.Name}: {ex.Message}");
                }
            }
        }
    }

    /// <summary>Lets go of the routing: the inputs stop being listened to, and the outputs are let go.</summary>
    private void StopRouting()
    {
        foreach (var connector in connectors)
        {
            try
            {
                connector.Disconnect();
            }
            catch (Exception)
            {
                // Unplugged meanwhile.
            }
        }

        foreach (var input in routedInputs)
        {
            try
            {
                input.StopEventsListening();
            }
            catch (Exception)
            {
                // Unplugged meanwhile.
            }

            input.EventReceived -= OnInputEvent;
            input.Dispose();
        }

        foreach (var output in routedOutputs.Values)
        {
            output.Dispose();
        }

        connectors.Clear();
        routedInputs.Clear();
        routedIndices.Clear();
        routedOutputs.Clear();
    }

    /// <summary>
    /// Listens on every MIDI input for System Exclusive messages, sends the request on every output,
    /// and gives back what came until the last of the answer (or the time ran out).
    /// </summary>
    public async Task<IReadOnlyList<byte[]>> RequestAsync(byte[] request, int lastIndex, byte lastValue, TimeSpan timeout)
    {
        var received = new List<byte[]>();
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var inputs = new List<InputDevice>();

        void OnEvent(object? sender, MidiEventReceivedEventArgs e)
        {
            if (e.Event is not NormalSysExEvent sysEx)
            {
                return;
            }

            // Its bytes after F0 (with the F7): F0 first, as it was sent.
            var message = new byte[sysEx.Data.Length + 1];
            message[0] = 0xF0;
            sysEx.Data.CopyTo(message, 1);
            lock (received)
            {
                received.Add(message);
            }

            if (message.Length > lastIndex && message[lastIndex] == lastValue)
            {
                done.TrySetResult();
            }
        }

        try
        {
            foreach (var input in InputDevice.GetAll())
            {
                try
                {
                    input.EventReceived += OnEvent;
                    input.StartEventsListening();
                    inputs.Add(input);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"Couldn't listen to {input.Name}: {ex.Message}");
                    input.EventReceived -= OnEvent;
                    input.Dispose();
                }
            }

            Send([request]);
            await Task.WhenAny(done.Task, Task.Delay(timeout));
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"MIDI isn't available: {ex.Message}");
        }
        finally
        {
            foreach (var input in inputs)
            {
                try
                {
                    input.StopEventsListening();
                }
                catch (Exception)
                {
                    // Unplugged meanwhile.
                }

                input.EventReceived -= OnEvent;
                input.Dispose();
            }
        }

        lock (received)
        {
            return received.ToList();
        }
    }

    private readonly object gate = new();

    // The batches waiting, each sent after the one before.
    private Task queue = Task.CompletedTask;

    public void Send(IReadOnlyList<byte[]> messages)
    {
        var events = new List<MidiEvent>();
        foreach (var message in messages)
        {
            if (ToEvent(message) is { } midiEvent)
            {
                events.Add(midiEvent);
            }
        }

        if (events.Count == 0)
        {
            return;
        }

        lock (gate)
        {
            queue = queue.ContinueWith(_ => SendNow(events), TaskScheduler.Default);
        }
    }

    private void SendNow(IReadOnlyList<MidiEvent> events)
    {
        int count;
        try
        {
            count = OutputDevice.GetDevicesCount();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"MIDI isn't available: {ex.Message}");
            return;
        }

        for (var index = 0; index < count; index++)
        {
            // One the routing holds open: sent through it (a device may be opened only once, on Windows).
            OutputDevice? routed;
            lock (gate)
            {
                routed = routedOutputs.GetValueOrDefault(index);
            }

            OutputDevice? opened = null;
            try
            {
                var device = routed ?? (opened = OutputDevice.GetByIndex(index));
                foreach (var midiEvent in events)
                {
                    device.SendEvent(midiEvent);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Couldn't send MIDI to output {index}: {ex.Message}");
            }
            finally
            {
                opened?.Dispose();
            }
        }
    }

    /// <summary>A program change, control change or System Exclusive message as an event; null for anything else.</summary>
    private static MidiEvent? ToEvent(byte[] message)
    {
        if (message.Length < 2)
        {
            return null;
        }

        // System Exclusive (e.g. a Yamaha parameter change): its bytes after F0, up to and with the F7.
        if (message[0] == 0xF0)
        {
            return message[^1] == 0xF7 ? new NormalSysExEvent(message[1..]) : null;
        }

        var channel = (FourBitNumber)(message[0] & 0x0F);
        return (message[0] & 0xF0) switch
        {
            0xC0 => new ProgramChangeEvent((SevenBitNumber)(message[1] & 0x7F)) { Channel = channel },
            0xB0 when message.Length >= 3 => new ControlChangeEvent((SevenBitNumber)(message[1] & 0x7F), (SevenBitNumber)(message[2] & 0x7F)) { Channel = channel },
            _ => null,
        };
    }
}
