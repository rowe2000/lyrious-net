using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices.JavaScript;
using System.Runtime.Versioning;
using Lyrious.UILib;

namespace Lyrious.Webapp;

/// <summary>
/// Sends MIDI on every MIDI output the browser offers, through the Web MIDI API (<c>lyriousMidi</c>
/// in wwwroot/main.js): Chromium browsers and Firefox, which ask the user the first time; Safari
/// has no Web MIDI, so nothing is sent there. Also routes MIDI from inputs to outputs (see
/// <see cref="IMidiRouter"/>, <c>lyriousMidi.route</c>).
/// </summary>
[SupportedOSPlatform("browser")]
internal sealed partial class BrowserMidiOutput : IMidiOutput, IMidiRequester, IMidiRouter, IMidiListener
{
    // Listening: each time it's turned on, a new round of taking what came in (the earlier one stops).
    private int listening;

    /// <summary>Listens to every input (see <c>lyriousMidi.listen</c>), and takes what came in a few times a second.</summary>
    public void Listen(System.Action<byte[]>? received)
    {
        var round = ++listening;
        _ = ListenAsync(received, round);
    }

    private async System.Threading.Tasks.Task ListenAsync(System.Action<byte[]>? received, int round)
    {
        try
        {
            await StartListening(received != null);
            while (received != null && round == listening)
            {
                await System.Threading.Tasks.Task.Delay(200);
                if (round != listening)
                {
                    break;
                }

                foreach (var message in Take().Split(';', System.StringSplitOptions.RemoveEmptyEntries))
                {
                    received(message.Split(' ', System.StringSplitOptions.RemoveEmptyEntries).Select(b => System.Convert.ToByte(b, 16)).ToArray());
                }
            }
        }
        catch (JSException ex)
        {
            System.Diagnostics.Debug.WriteLine($"Couldn't listen to MIDI: {ex.Message}");
        }
    }

    [JSImport("globalThis.lyriousMidi.listen")]
    private static partial System.Threading.Tasks.Task StartListening(bool on);

    [JSImport("globalThis.lyriousMidi.take")]
    private static partial string Take();
    public async System.Threading.Tasks.Task<MidiDevices> GetDevicesAsync()
    {
        try
        {
            var json = System.Text.Json.Nodes.JsonNode.Parse(await Devices());
            // Each port's name, and the browser's id for it as where it is (it tells ports with the same name apart).
            static List<MidiPort> Ports(System.Text.Json.Nodes.JsonNode? array)
                => array is System.Text.Json.Nodes.JsonArray items
                    ? items.OfType<System.Text.Json.Nodes.JsonObject>()
                        .Where(item => (string?)item["name"] is { Length: > 0 })
                        .Select(item => new MidiPort((string)item["name"]!, (string?)item["id"]))
                        .ToList()
                    : [];
            return new MidiDevices(Ports(json?["inputs"]), Ports(json?["outputs"]));
        }
        catch (System.Exception ex) when (ex is JSException or System.Text.Json.JsonException)
        {
            System.Diagnostics.Debug.WriteLine($"Couldn't list the MIDI devices: {ex.Message}");
            return new MidiDevices([], []);
        }
    }

    public void SetRoutes(IReadOnlyList<MidiRoute> routes) => _ = SetRoutesAsync(routes);

    /// <summary>Each route's ports among those there are (see MidiRouting.Find), routed by their ids.</summary>
    private async System.Threading.Tasks.Task SetRoutesAsync(IReadOnlyList<MidiRoute> routes)
    {
        try
        {
            var devices = routes.Count == 0 ? new MidiDevices([], []) : await GetDevicesAsync();
            var json = new System.Text.Json.Nodes.JsonArray(routes
                .Select(route => (Input: MidiRouting.Find(route.Input, devices.Inputs), Output: MidiRouting.Find(route.Output, devices.Outputs)))
                .Where(route => route.Input?.Location != null && route.Output?.Location != null)
                .Select(route => (System.Text.Json.Nodes.JsonNode)new System.Text.Json.Nodes.JsonObject { ["in"] = route.Input!.Location, ["out"] = route.Output!.Location })
                .ToArray());
            await Route(json.ToJsonString());
        }
        catch (JSException ex)
        {
            System.Diagnostics.Debug.WriteLine($"Couldn't route MIDI: {ex.Message}");
        }
    }

    [JSImport("globalThis.lyriousMidi.devices")]
    private static partial System.Threading.Tasks.Task<string> Devices();

    [JSImport("globalThis.lyriousMidi.route")]
    private static partial System.Threading.Tasks.Task Route(string routes);

    /// <summary>Sends the request on every output and gathers the System Exclusive answers on the inputs (see <c>lyriousMidi.request</c>).</summary>
    public async System.Threading.Tasks.Task<IReadOnlyList<byte[]>> RequestAsync(byte[] request, int lastIndex, byte lastValue, System.TimeSpan timeout)
    {
        try
        {
            // Messages as hex, split by ';' (as sent).
            var replies = await Request(string.Join(' ', request.Select(b => b.ToString("X2"))), lastIndex, lastValue, (int)timeout.TotalMilliseconds);
            return replies.Split(';', System.StringSplitOptions.RemoveEmptyEntries)
                .Select(message => message.Split(' ', System.StringSplitOptions.RemoveEmptyEntries).Select(b => System.Convert.ToByte(b, 16)).ToArray())
                .ToList();
        }
        catch (JSException ex)
        {
            System.Diagnostics.Debug.WriteLine($"Couldn't ask by MIDI: {ex.Message}");
            return [];
        }
    }

    [JSImport("globalThis.lyriousMidi.request")]
    private static partial System.Threading.Tasks.Task<string> Request(string message, int lastIndex, int lastValue, int timeoutMs);

    public void Send(IReadOnlyList<byte[]> messages)
    {
        if (messages.Count == 0)
        {
            return;
        }

        try
        {
            // "C0 14;CF 1": messages split by ';', their bytes (hex) by spaces.
            SendMessages(string.Join(';', messages.Select(message => string.Join(' ', message.Select(b => b.ToString("X2"))))));
        }
        catch (JSException ex)
        {
            System.Diagnostics.Debug.WriteLine($"Couldn't send MIDI: {ex.Message}");
        }
    }

    [JSImport("globalThis.lyriousMidi.send")]
    private static partial void SendMessages(string messages);
}
