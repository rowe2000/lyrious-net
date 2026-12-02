using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Avalonia.Threading;

namespace Lyrious.UILib
{
	/// <summary>Listens to the MIDI coming in on every input; set by hosts that can (with <see cref="App.Midi"/>, which then implements it too).</summary>
	public interface IMidiListener
	{
		/// <summary>
		/// Gives each message coming in on any MIDI input (now and plugged in later) to <paramref name="received"/>,
		/// on any thread; null stops listening. Never throws.
		/// </summary>
		void Listen(Action<byte[]>? received);
	}

	/// <summary>
	/// Learning MIDI tags (from the MIDI popup in the play toolbar): while it's on, the sound chosen on a
	/// keyboard (its bank select and program change, and the control changes the member's MIDI expressions
	/// use) is written as a MIDI tag at the start of the open song's lyrics, with the expressions where they
	/// fit ("[midi: $MODX.0.20]"), so the song gets that sound whenever it's chosen. On this device only.
	/// </summary>
	public static class MidiLearning
	{
		private const string EnabledKey = "midi-learn";

		// The messages come in a burst (bank, bank, program): taken together once a short while has passed without more.
		private static readonly TimeSpan Quiet = TimeSpan.FromMilliseconds(800);
		private static readonly List<byte[]> pending = [];
		private static DispatcherTimer? timer;
		private static bool watching;

		/// <summary>Raised (on the UI thread) with the messages of a burst that came in, for the open song to learn them.</summary>
		public static event Action<IReadOnlyList<byte[]>>? Learned;

		/// <summary>Whether MIDI tags can be learned on this device (its MIDI inputs can be listened to).</summary>
		public static bool Available => App.Midi is IMidiListener;

		/// <summary>Whether learning is on (this device only).</summary>
		public static bool Enabled
		{
			get => App.Settings.Get(EnabledKey) == "true";
			set
			{
				App.Settings.Set(EnabledKey, value ? "true" : null);
				Apply();
			}
		}

		/// <summary>Listens now (while learning and MIDI are on), and again whenever MIDI is turned on or off.</summary>
		public static void Watch()
		{
			if (!watching && Available)
			{
				watching = true;
				MidiModule.EnabledChanged += Apply;
			}

			Apply();
		}

		/// <summary>Listens to the inputs while learning and MIDI are on; else not.</summary>
		private static void Apply()
		{
			if (App.Midi is IMidiListener listener)
			{
				listener.Listen(Enabled && MidiModule.Enabled ? Received : null);
			}
		}

		/// <summary>A message in: kept (program and control changes only) until the burst is over.</summary>
		private static void Received(byte[] message)
		{
			if (message.Length < 2 || (message[0] & 0xF0) is not (0xB0 or 0xC0))
			{
				return;
			}

			lock (pending)
			{
				pending.Add(message);
			}

			Dispatcher.UIThread.Post(() =>
			{
				if (timer == null)
				{
					timer = new DispatcherTimer { Interval = Quiet };
					timer.Tick += (_, _) =>
					{
						timer.Stop();
						List<byte[]> burst;
						lock (pending)
						{
							burst = pending.ToList();
							pending.Clear();
						}

						if (burst.Count > 0)
						{
							Learned?.Invoke(burst);
						}
					};
				}

				timer.Stop();
				timer.Start();
			});
		}
	}

	public static partial class Midi
	{
		/// <summary>
		/// The lyrics with the learned messages in the MIDI tag at their start: the commands of the tags at the
		/// start (see <see cref="SongStart"/>) with those of the messages put over them (the same program, bank or
		/// control on the same channel replaced, the others added), written with the expressions where they fit,
		/// in one tag on the first line; the tags there were taken away. Control changes are learned only for
		/// the bank select and those the expressions use (so a pedal or wheel isn't). The lyrics as they were
		/// when nothing would change.
		/// </summary>
		public static string WithLearned(string? lyrics, IReadOnlyList<byte[]> messages, IReadOnlyList<MidiExpression>? expressions)
		{
			expressions ??= [];
			lyrics ??= "";
			var learnedControls = LearnedControls(expressions);

			// What's set at the start now, and what isn't a command (e.g. a device's name, as SongbookPro writes them): kept as it is.
			var kept = new List<string>();
			var state = new List<byte[]>();
			foreach (var commands in StartTags(lyrics))
			{
				foreach (var token in Separators().Split(MidiPrefix().Replace(commands, " ")).Where(token => token.Length > 0))
				{
					var problems = new List<string>();
					var parsed = Parse(token, expressions, problems);
					if (problems.Count > 0 || parsed.Count == 0)
					{
						kept.Add(token);
					}
					else
					{
						parsed.ToList().ForEach(message => Set(state, message));
					}
				}
			}

			var changed = false;
			foreach (var message in messages)
			{
				var isProgram = (message[0] & 0xF0) == 0xC0;
				if (!isProgram && (message.Length < 3 || !learnedControls(message[1])))
				{
					continue;
				}

				changed |= Set(state, message);
			}

			if (!changed)
			{
				return lyrics;
			}

			var tokens = kept.Concat(Written(state, expressions)).ToList();
			return WithStartTag(lyrics, tokens.Count == 0 ? null : $"[midi: {string.Join(", ", tokens)}]");
		}

		/// <summary>Which control numbers are learned: the bank select (0 and 32) and those the expressions send; any when one sends a control given by a parameter.</summary>
		private static Func<int, bool> LearnedControls(IReadOnlyList<MidiExpression> expressions)
		{
			var numbers = new HashSet<int> { 0, 32 };
			var any = false;
			foreach (var expression in expressions)
			{
				foreach (var token in Separators().Split(expression.Output))
				{
					if (TemplateCommand().Match(token) is { Success: true } command && command.Groups["kind"].Value.Equals("CC", StringComparison.OrdinalIgnoreCase))
					{
						if (int.TryParse(command.Groups["number"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var number))
						{
							numbers.Add(number);
						}
						else
						{
							any = true;
						}
					}
				}
			}

			return number => any || numbers.Contains(number);
		}

		/// <summary>Puts a message in the state, over the one setting the same thing (program, or control number, on its channel); whether it changed anything.</summary>
		private static bool Set(List<byte[]> state, byte[] message)
		{
			var same = state.FindIndex(other => other[0] == message[0] && ((message[0] & 0xF0) == 0xC0 || other[1] == message[1]));
			if (same < 0)
			{
				state.Add(message);
				return true;
			}

			if (state[same].SequenceEqual(message))
			{
				return false;
			}

			state[same] = message;
			return true;
		}

		/// <summary>
		/// The state as commands, by channel: bank select, program, then the other controls; with the
		/// expressions where they send exactly some of them (those sending the most first).
		/// </summary>
		private static IEnumerable<string> Written(List<byte[]> state, IReadOnlyList<MidiExpression> expressions)
		{
			int Rank(byte[] message) => (message[0] & 0xF0) == 0xC0 ? 2 : message[1] == 0 ? 0 : message[1] == 32 ? 1 : 3 + message[1];
			var left = state.OrderBy(message => message[0] & 0x0F).ThenBy(Rank).ToList();
			var written = new List<(int At, string Text)>();

			foreach (var expression in expressions
				         .Where(expression => !expression.Output.Contains('$'))
				         .OrderByDescending(expression => Separators().Split(expression.Output).Count(token => token.Length > 0)))
			{
				while (Match(expression, left, out var used, out var text))
				{
					written.Add((left.IndexOf(used[0]), text));
					foreach (var message in used)
					{
						var at = left.IndexOf(message);
						left[at] = [];
					}
				}
			}

			for (var at = 0; at < left.Count; at++)
			{
				if (left[at].Length > 0)
				{
					written.Add((at, Command(left[at])));
				}
			}

			return written.OrderBy(item => item.At).Select(item => item.Text);
		}

		/// <summary>
		/// Whether the expression's output sends some of the messages (each of its commands one of them, its
		/// parameters' values read from them): the messages it sends and how it's written ("$MODX.0.20", the
		/// last values left out when they're the defaults).
		/// </summary>
		private static bool Match(MidiExpression expression, List<byte[]> messages, out List<byte[]> used, out string text)
		{
			var taken = new List<byte[]>();
			used = taken;
			text = "";
			var values = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
			foreach (var token in Separators().Split(expression.Output).Where(token => token.Length > 0))
			{
				if (TemplateCommand().Match(token) is not { Success: true } command)
				{
					return false;
				}

				var kind = command.Groups["kind"].Value.ToUpperInvariant();
				var number = command.Groups["number"].Value;
				var value = command.Groups["value"].Success ? command.Groups["value"].Value : null;
				var channel = command.Groups["channel"].Success ? command.Groups["channel"].Value : "1";
				// As a message: its status, its first data byte (or none), and its second.
				var (status, first, second) = kind switch
				{
					"PC" when value == null => (0xC0, number, (string?)null),
					"CC" when value != null => (0xB0, number, value),
					"MSB" when value == null => (0xB0, "0", number),
					"LSB" when value == null => (0xB0, "32", number),
					_ => (0, "", null),
				};
				if (status == 0)
				{
					return false;
				}

				var found = messages.FirstOrDefault(message =>
				{
					if (message.Length == 0 || taken.Contains(message) || (message[0] & 0xF0) != status)
					{
						return false;
					}

					var trial = new Dictionary<string, int>(values, StringComparer.OrdinalIgnoreCase);
					return Fits(channel, (message[0] & 0x0F) + 1, trial)
					       && Fits(first, message[1], trial)
					       && (second == null || (message.Length >= 3 && Fits(second, message[2], trial)));
				});
				if (found == null)
				{
					return false;
				}

				Fits(channel, (found[0] & 0x0F) + 1, values);
				Fits(first, found[1], values);
				if (second != null)
				{
					Fits(second, found[2], values);
				}

				used.Add(found);
			}

			if (used.Count == 0)
			{
				return false;
			}

			// Each parameter's value (one the output doesn't use: its default); the last ones left out when they're the defaults.
			var parts = new List<(int Value, bool IsDefault)>();
			foreach (var parameter in expression.Parameters)
			{
				if (values.TryGetValue(parameter.Name, out var value))
				{
					parts.Add((value, value == parameter.Default));
				}
				else if (parameter.Default is { } fallback)
				{
					parts.Add((fallback, true));
				}
				else
				{
					return false;
				}
			}

			while (parts.Count > 0 && parts[^1].IsDefault)
			{
				parts.RemoveAt(parts.Count - 1);
			}

			text = "$" + string.Join('.', new[] { expression.Name }.Concat(parts.Select(part => part.Value.ToString(CultureInfo.InvariantCulture))));
			return true;

			// A field of the output fits a number: the same number, or a parameter (with that value, or not yet one).
			static bool Fits(string field, int number, Dictionary<string, int> values)
			{
				if (field.StartsWith('{'))
				{
					var name = field[1..^1];
					if (values.TryGetValue(name, out var bound))
					{
						return bound == number;
					}

					values[name] = number;
					return true;
				}

				return int.TryParse(field, NumberStyles.None, CultureInfo.InvariantCulture, out var literal) && literal == number;
			}
		}

		/// <summary>A message as a command: "PC20", "MSB63", "LSB0", "CC7:100", with "@2" off channel 1.</summary>
		private static string Command(byte[] message)
		{
			var channel = (message[0] & 0x0F) + 1;
			var at = channel == 1 ? "" : "@" + channel.ToString(CultureInfo.InvariantCulture);
			return (message[0] & 0xF0) == 0xC0 ? $"PC{message[1]}{at}"
				: message[1] == 0 ? $"MSB{message[2]}{at}"
				: message[1] == 32 ? $"LSB{message[2]}{at}"
				: $"CC{message[1]}:{message[2]}{at}";
		}

		/// <summary>The lyrics without the MIDI tags at their start (lines left empty by that taken away), and the tag (if any) on a line of its own first.</summary>
		private static string WithStartTag(string lyrics, string? tag)
		{
			var lines = lyrics.Split('\n').ToList();
			for (var index = 0; index < lines.Count; index++)
			{
				var line = lines[index].Trim();
				if (line.Length == 0 || DirectiveLine().IsMatch(line))
				{
					continue;
				}

				// The hidden tags leading the line: the MIDI tags taken away, the time tags kept.
				var rest = new StringBuilder();
				var at = 0;
				var hadMidi = false;
				while (LeadingHiddenTag().Match(line, at) is { Success: true } hidden && hidden.Index == at)
				{
					if (hidden.Groups["midi"].Success)
					{
						hadMidi = true;
					}
					else
					{
						rest.Append(hidden.Value);
					}

					at = hidden.Index + hidden.Length;
				}

				var songStarts = at < line.Length;
				if (hadMidi)
				{
					var left = (rest + line[at..]).Trim();
					if (left.Length == 0)
					{
						lines.RemoveAt(index--);
					}
					else
					{
						lines[index] = left;
					}
				}

				if (songStarts)
				{
					break;
				}
			}

			var text = string.Join('\n', lines);
			return tag == null ? text : text.Trim().Length == 0 ? tag : tag + "\n" + text;
		}

		/// <summary>A command of an expression's output, its fields numbers or "{parameter}".</summary>
		[GeneratedRegex(@"^(?<kind>PC|CC|MSB|LSB)(?<number>\d+|\{\w+\})(?:[:.](?<value>\d+|\{\w+\}))?(?:@(?<channel>\d+|\{\w+\}))?$", RegexOptions.IgnoreCase)]
		private static partial Regex TemplateCommand();
	}
}
