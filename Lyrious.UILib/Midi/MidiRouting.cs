using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace Lyrious.UILib
{
	/// <summary>
	/// A MIDI input or output: its name, and where it's connected (e.g. its USB socket, as the device tells
	/// it), which tells devices with the same name apart; null when that isn't known.
	/// </summary>
	public sealed record MidiPort(string Name, string? Location = null);

	/// <summary>A route of MIDI from an input to an output.</summary>
	public sealed record MidiRoute(MidiPort Input, MidiPort Output);

	/// <summary>The MIDI inputs and outputs on this device now.</summary>
	public sealed record MidiDevices(IReadOnlyList<MidiPort> Inputs, IReadOnlyList<MidiPort> Outputs);

	/// <summary>
	/// Routes MIDI on this device: everything coming in on an input is sent on the outputs routed from it
	/// (as it came, notes, controls, clock and all). Set by hosts that can (with <see cref="App.Midi"/>,
	/// which then implements it too).
	/// </summary>
	public interface IMidiRouter
	{
		/// <summary>The MIDI inputs and outputs there are now (the browser may ask the user first); none when MIDI isn't available.</summary>
		Task<MidiDevices> GetDevicesAsync();

		/// <summary>
		/// Routes MIDI so (replacing the routes before); none stops routing. Each route's devices are found as
		/// <see cref="MidiRouting.Find"/> finds them; routes of devices that aren't there are left out. Never throws.
		/// </summary>
		void SetRoutes(IReadOnlyList<MidiRoute> routes);
	}

	/// <summary>
	/// The member's MIDI routing (see <see cref="IMidiRouter"/>): which inputs go to which outputs, kept with
	/// the user (the same on all their devices; on each, the devices with those names are routed, those in
	/// the same places first). Routed while MIDI is on (see <see cref="MidiModule"/>), and again whenever it's
	/// changed, here or on another device.
	/// </summary>
	public static class MidiRouting
	{
		private static bool watching;

		/// <summary>Raised when the router page is asked for (from the play toolbar's MIDI popup), for the app to show it.</summary>
		public static event Action? OpenRequested;

		/// <summary>Whether MIDI can be routed on this device.</summary>
		public static bool Available => App.Midi is IMidiRouter;

		/// <summary>Asks the app to show the router page.</summary>
		public static void Open() => OpenRequested?.Invoke();

		/// <summary>
		/// The device of a route among those there are: the one with its name in the same place; else, when the
		/// place isn't known (or the device was moved to another socket), the only one with its name. Null when
		/// it isn't there, or there are several with its name and none in its place (which one is unclear).
		/// </summary>
		public static MidiPort? Find(MidiPort wanted, IReadOnlyList<MidiPort> present)
		{
			var named = present.Where(port => port.Name == wanted.Name).ToList();
			return named.FirstOrDefault(port => wanted.Location != null && port.Location == wanted.Location)
			       ?? (named.Count == 1 ? named[0] : null);
		}

		/// <summary>
		/// How a device is named on the router page: its name, and when several have it, its number among them
		/// ("Keyboard (2)", by where they're connected).
		/// </summary>
		public static string Label(MidiPort port, IReadOnlyList<MidiPort> all)
		{
			var named = all.Where(other => other.Name == port.Name).Distinct().OrderBy(other => other.Location, StringComparer.Ordinal).ToList();
			return named.Count > 1 ? $"{port.Name} ({named.IndexOf(port) + 1})" : port.Name;
		}

		/// <summary>The member's routes, in the order made; none unless they've made some.</summary>
		public static IReadOnlyList<MidiRoute> Routes
		{
			get
			{
				var routes = new List<MidiRoute>();
				try
				{
					if (JsonNode.Parse(App.Settings.Get(SettingKeys.MidiRoutes) ?? "[]") is JsonArray array)
					{
						foreach (var item in array.OfType<JsonObject>())
						{
							if ((string?)item["in"] is { Length: > 0 } input && (string?)item["out"] is { Length: > 0 } output)
							{
								routes.Add(new MidiRoute(new MidiPort(input, (string?)item["inAt"]), new MidiPort(output, (string?)item["outAt"])));
							}
						}
					}
				}
				catch (System.Text.Json.JsonException)
				{
					// Damaged: no routes (as before any were made).
				}

				return routes.Distinct().ToList();
			}
			set
			{
				var array = new JsonArray(value.Distinct().Select(route =>
				{
					var item = new JsonObject { ["in"] = route.Input.Name, ["out"] = route.Output.Name };
					if (route.Input.Location != null)
					{
						item["inAt"] = route.Input.Location;
					}

					if (route.Output.Location != null)
					{
						item["outAt"] = route.Output.Location;
					}

					return (JsonNode)item;
				}).ToArray());
				App.Settings.Set(SettingKeys.MidiRoutes, array.Count == 0 ? null : array.ToJsonString());
				// Kept with the user: sent to the server too.
				UserSettings.ChangedHere();
				Apply();
			}
		}

		/// <summary>Routes MIDI as the member's routes say while MIDI is on; none while it's off.</summary>
		public static void Apply()
		{
			if (App.Midi is IMidiRouter router)
			{
				router.SetRoutes(MidiModule.Enabled ? Routes : []);
			}
		}

		/// <summary>Routes now, and again whenever MIDI is turned on or off or the routes change (here or on another device).</summary>
		public static void Watch()
		{
			if (!watching && Available)
			{
				watching = true;
				MidiModule.EnabledChanged += Apply;
				UserSettings.Changed += Apply;
			}

			Apply();
		}
	}
}
