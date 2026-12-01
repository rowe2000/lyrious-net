using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Lyrious.UILib.Localization;
using Lyrious.UILib.Setlists;
using Path = Avalonia.Controls.Shapes.Path;

namespace Lyrious.UILib
{
	/// <summary>
	/// The MIDI router (see <see cref="MidiRouting"/>): this device's MIDI inputs at the left and outputs at
	/// the right, each with a dot on the side facing the other, and a line between each input and output
	/// routed: MIDI coming in on the input goes out on the output. A route is made by dragging from an input
	/// to an output (or the other way), or by tapping one and then the other; tapping a routed pair again,
	/// or clicking its line, takes it away. The routes are kept with the user at once. Devices with the same
	/// name are told apart by where they're connected (numbered, "Keyboard (2)"). Devices of routes that
	/// aren't plugged in now are listed dimmed, with their lines, so routes made elsewhere stay; so are the
	/// devices seen here before that are gone (unplugged meanwhile, or not there at start), until they're back
	/// or forgotten. The list follows devices plugged in or out while it's open.
	/// </summary>
	public sealed class MidiRouterView : UserControl
	{
		// The routes as they're shown and kept.
		private readonly List<MidiRoute> routes = MidiRouting.Routes.ToList();

		// The inputs and outputs listed: their items and their dots.
		private readonly Dictionary<MidiPort, (Border Item, Ellipse Dot)> inputs = [];
		private readonly Dictionary<MidiPort, (Border Item, Ellipse Dot)> outputs = [];

		private readonly StackPanel inputList = new() { Spacing = 8 };
		private readonly StackPanel outputList = new() { Spacing = 8 };
		// Behind the lists, the lines between them (only the lines take presses).
		private readonly Canvas lines = new();
		private readonly Grid board;
		private readonly TextBlock status = new() { Opacity = 0.7, TextWrapping = TextWrapping.Wrap };

		// A drag from a device (its side and name), and the line following the pointer meanwhile.
		private (bool Input, MidiPort Port)? dragFrom;
		private Point dragStart;
		private bool dragged;
		private Path? dragLine;

		// The device tapped first (for a route by two taps), highlighted until the second tap.
		private (bool Input, MidiPort Port)? picked;

		// The devices seen on this device before (kept on it), listed dimmed while they're gone.
		private const string KnownKey = "midi-known-devices";
		private readonly List<MidiPort> knownInputs = [];
		private readonly List<MidiPort> knownOutputs = [];

		// While open: devices plugged in or out are looked for every few seconds.
		private readonly Avalonia.Threading.DispatcherTimer watch = new() { Interval = TimeSpan.FromSeconds(2) };
		private bool looking;

		public MidiRouterView()
		{
			board = new Grid
			{
				ColumnDefinitions = new ColumnDefinitions("*,64,*"),
				Children = { lines, inputList, outputList },
			};
			Grid.SetColumnSpan(lines, 3);
			Grid.SetColumn(outputList, 2);
			board.LayoutUpdated += (_, _) => DrawLines();
			board.PointerMoved += OnPointerMoved;
			board.PointerReleased += OnPointerReleased;

			var refresh = new Button { Content = L.T("Look for devices again"), HorizontalAlignment = HorizontalAlignment.Left };
			refresh.Click += (_, _) => _ = LoadAsync();

			var help = new TextBlock
			{
				Text = L.T("Drag from an input to an output (or tap one, then the other) to send what comes in on the input out on the output. Click a line to take it away. Yours on all your devices."),
				Opacity = 0.7,
				TextWrapping = TextWrapping.Wrap,
			};
			var headings = new Grid
			{
				ColumnDefinitions = new ColumnDefinitions("*,64,*"),
				Children = { Heading(L.T("Inputs"), 0), Heading(L.T("Outputs"), 2) },
			};
			var body = new ScrollViewer
			{
				Content = new StackPanel { Spacing = 12, Children = { help, status, headings, board, refresh } },
			};
			Content = PageLayout.Page(L.T("MIDI routing"), body, closable: true, icon: AppIcons.Midi);
			ReadKnown();
			watch.Tick += (_, _) => _ = LoadAsync(quietly: true);
			AttachedToVisualTree += (_, _) =>
			{
				_ = LoadAsync();
				watch.Start();
			};
			DetachedFromVisualTree += (_, _) => watch.Stop();
		}

		private static TextBlock Heading(string text, int column)
		{
			var heading = new TextBlock { Text = text, FontWeight = FontWeight.SemiBold };
			Grid.SetColumn(heading, column);
			return heading;
		}

		/// <summary>
		/// Lists the inputs and outputs there are now (and those gone: seen before, or of routes), and draws the
		/// routes. Quietly (looking again while open): only when they've changed, and then MIDI is routed again,
		/// so a device plugged back in gets its routes.
		/// </summary>
		private async Task LoadAsync(bool quietly = false)
		{
			if (looking)
			{
				return;
			}

			looking = true;
			try
			{
				if (!quietly)
				{
					status.Text = L.T("Looking for MIDI devices…");
				}

				var devices = App.Midi is IMidiRouter router ? await router.GetDevicesAsync() : new MidiDevices([], []);
				var changed = !devices.Inputs.SequenceEqual(presentInputs) || !devices.Outputs.SequenceEqual(presentOutputs);
				if (quietly && !changed)
				{
					return;
				}

				presentInputs = devices.Inputs;
				presentOutputs = devices.Outputs;
				Remember();
				Show();
				status.Text = devices.Inputs.Count == 0 && devices.Outputs.Count == 0
					? L.T("No MIDI inputs or outputs were found on this device.")
					: !MidiModule.Enabled ? L.T("MIDI is off (Settings): the routes are used once it's on.") : "";
				status.IsVisible = status.Text.Length > 0;
				if (quietly)
				{
					MidiRouting.Apply();
				}
			}
			finally
			{
				looking = false;
			}
		}

		/// <summary>Both sides listed again (the devices there now, and those gone), and the routes drawn.</summary>
		private void Show()
		{
			if (picked is { } p && !(p.Input ? presentInputs : presentOutputs).Contains(p.Port))
			{
				picked = null;
			}

			List(inputList, inputs, presentInputs, routes.Select(route => route.Input).Concat(knownInputs), input: true);
			List(outputList, outputs, presentOutputs, routes.Select(route => route.Output).Concat(knownOutputs), input: false);
			drawn = "";
			DrawLines();
		}

		// The devices there are now, for finding a route's (see MidiRouting.Find).
		private IReadOnlyList<MidiPort> presentInputs = [];
		private IReadOnlyList<MidiPort> presentOutputs = [];

		/// <summary>The devices seen on this device before, as kept.</summary>
		private void ReadKnown()
		{
			try
			{
				if (System.Text.Json.Nodes.JsonNode.Parse(App.Settings.Get(KnownKey) ?? "{}") is System.Text.Json.Nodes.JsonObject kept)
				{
					foreach (var (side, known) in new[] { ("inputs", knownInputs), ("outputs", knownOutputs) })
					{
						foreach (var item in (kept[side] as System.Text.Json.Nodes.JsonArray ?? []).OfType<System.Text.Json.Nodes.JsonObject>())
						{
							if ((string?)item["name"] is { Length: > 0 } name)
							{
								known.Add(new MidiPort(name, (string?)item["at"]));
							}
						}
					}
				}
			}
			catch (System.Text.Json.JsonException)
			{
				// Damaged: none known (as at first).
			}
		}

		/// <summary>The devices there now added to those known (one that's the same device as a known one, see MidiRouting.Find, takes its place), and kept.</summary>
		private void Remember()
		{
			foreach (var (present, known) in new[] { (presentInputs, knownInputs), (presentOutputs, knownOutputs) })
			{
				known.RemoveAll(port => MidiRouting.Find(port, present) != null);
				known.InsertRange(0, present);
			}

			SaveKnown();
		}

		private void SaveKnown()
		{
			System.Text.Json.Nodes.JsonArray Array(List<MidiPort> known) => new(known.Distinct().Select(port =>
			{
				var item = new System.Text.Json.Nodes.JsonObject { ["name"] = port.Name };
				if (port.Location != null)
				{
					item["at"] = port.Location;
				}

				return (System.Text.Json.Nodes.JsonNode)item;
			}).ToArray());
			App.Settings.Set(KnownKey, new System.Text.Json.Nodes.JsonObject { ["inputs"] = Array(knownInputs), ["outputs"] = Array(knownOutputs) }.ToJsonString());
		}

		/// <summary>
		/// The devices of one side as items: those there now, then those gone (seen before, or of routes), dimmed
		/// and disabled (nothing can be routed to them until they're back); one that no route names can be forgotten.
		/// </summary>
		private void List(StackPanel list, Dictionary<MidiPort, (Border Item, Ellipse Dot)> items, IReadOnlyList<MidiPort> present, IEnumerable<MidiPort> gone, bool input)
		{
			list.Children.Clear();
			items.Clear();
			var all = present.Concat(gone.Where(port => MidiRouting.Find(port, present) == null)).Distinct().ToList();
			foreach (var port in all)
			{
				var connected = present.Contains(port);
				var name = MidiRouting.Label(port, all);
				var dot = new Ellipse { Width = 12, Height = 12, VerticalAlignment = VerticalAlignment.Center };
				dot.Bind(Shape.FillProperty, dot.GetResourceObservable("SystemAccentColor", value => value is Color color ? new SolidColorBrush(color) : Brushes.Gray));
				DockPanel.SetDock(dot, input ? Dock.Right : Dock.Left);
				var text = new TextBlock
				{
					Text = connected ? name : L.T("{0} (not connected)", name),
					TextTrimming = TextTrimming.CharacterEllipsis,
					VerticalAlignment = VerticalAlignment.Center,
					Margin = input ? new Thickness(0, 0, 8, 0) : new Thickness(8, 0, 0, 0),
				};
				var row = new DockPanel { Children = { dot } };
				var routed = routes.Any(route => (input ? route.Input : route.Output) == port);
				if (!connected && !routed)
				{
					// Gone, and in no route: it can be forgotten (it's listed again if it comes back).
					var forget = PageLayout.CancelButton(L.T("Forget this device"));
					forget.VerticalAlignment = VerticalAlignment.Center;
					DockPanel.SetDock(forget, input ? Dock.Left : Dock.Right);
					forget.Click += (_, _) =>
					{
						(input ? knownInputs : knownOutputs).RemoveAll(known => known == port);
						SaveKnown();
						Show();
					};
					row.Children.Add(forget);
				}

				row.Children.Add(text);
				var item = new Border
				{
					Padding = new Thickness(12, 10),
					CornerRadius = new CornerRadius(6),
					Opacity = connected ? 1 : 0.5,
					Cursor = connected ? new Cursor(StandardCursorType.Hand) : Cursor.Default,
					Child = row,
				};
				item.Bind(Border.BackgroundProperty, item.GetResourceObservable(LyriousTheme.CardBrush));
				var tip = !connected ? L.T("{0} isn't connected now: plug it in to route it", name)
					: input ? L.T("Drag to an output to route {0} to it", name) : L.T("Drag to an input to route it to {0}", name);
				// Where it's connected, when that tells it apart from another of the same name.
				ToolTip.SetTip(item, port.Location != null && name != port.Name ? $"{tip}\n{L.T("Connected at {0}", port.Location)}" : tip);
				var side = (input, port);
				if (connected)
				{
					item.PointerPressed += (_, e) =>
					{
						dragFrom = side;
						dragStart = e.GetPosition(board);
						dragged = false;
						e.Pointer.Capture(board);
						e.Handled = true;
					};
				}

				items[port] = (item, dot);
				list.Children.Add(item);
			}

			ShowPicked();
		}

		private void OnPointerMoved(object? sender, PointerEventArgs e)
		{
			if (dragFrom is not { } from || DotCenter(from) is not { } start)
			{
				return;
			}

			var at = e.GetPosition(board);
			if (!dragged && Math.Abs(at.X - dragStart.X) + Math.Abs(at.Y - dragStart.Y) < 6)
			{
				return;
			}

			dragged = true;
			if (dragLine == null)
			{
				dragLine = LinePath(2, 0.6);
				dragLine.IsHitTestVisible = false;
				lines.Children.Add(dragLine);
			}

			dragLine.Data = Curve(start, at);
		}

		private void OnPointerReleased(object? sender, PointerReleasedEventArgs e)
		{
			if (dragFrom is not { } from)
			{
				return;
			}

			dragFrom = null;
			e.Pointer.Capture(null);
			if (dragLine != null)
			{
				lines.Children.Remove(dragLine);
				dragLine = null;
			}

			var at = e.GetPosition(board);
			var target = DeviceAt(at);
			if (dragged)
			{
				// Dropped on a device of the other side: routed (as it is when it's routed already).
				if (target is { } to && to.Input != from.Input)
				{
					AddRoute(from, to);
				}

				return;
			}

			// A tap: the first picks a device, the second (of the other side) routes the two, or takes their route away.
			if (picked is { } first && first.Input != from.Input)
			{
				var route = Route(first, from);
				if (Existing(route) is { } existing)
				{
					routes.Remove(existing);
					Save();
				}
				else
				{
					AddRoute(first, from);
				}

				picked = null;
			}
			else
			{
				picked = picked == from ? null : from;
			}

			ShowPicked();
		}

		private static MidiRoute Route((bool Input, MidiPort Port) a, (bool Input, MidiPort Port) b)
			=> a.Input ? new MidiRoute(a.Port, b.Port) : new MidiRoute(b.Port, a.Port);

		private void AddRoute((bool Input, MidiPort Port) a, (bool Input, MidiPort Port) b)
		{
			var route = Route(a, b);
			if (Existing(route) == null)
			{
				routes.Add(route);
				Save();
			}
		}

		/// <summary>
		/// The route kept for these two devices: the same, or one (e.g. made on another device) whose devices are
		/// found to be these (see MidiRouting.Find); null when there's none.
		/// </summary>
		private MidiRoute? Existing(MidiRoute route)
			=> routes.FirstOrDefault(kept =>
				(kept.Input == route.Input || MidiRouting.Find(kept.Input, presentInputs) == route.Input)
				&& (kept.Output == route.Output || MidiRouting.Find(kept.Output, presentOutputs) == route.Output));

		/// <summary>Keeps the routes (with the user) and routes MIDI so at once; the lines again.</summary>
		private void Save()
		{
			MidiRouting.Routes = routes.ToList();
			DrawLines();
		}

		/// <summary>The device tapped first, highlighted (its border in the highlight colour).</summary>
		private void ShowPicked()
		{
			foreach (var (input, items) in new[] { (true, inputs), (false, outputs) })
			{
				foreach (var (port, (item, _)) in items)
				{
					var isPicked = picked is { } p && p.Input == input && p.Port == port;
					item.BorderThickness = new Thickness(isPicked ? 2 : 0);
					if (isPicked)
					{
						item.Bind(Border.BorderBrushProperty, item.GetResourceObservable("SystemAccentColor", value => value is Color color ? new SolidColorBrush(color) : Brushes.Gray));
					}
				}
			}
		}

		/// <summary>The device connected now under a point on the board; null when none is (or it isn't connected).</summary>
		private (bool Input, MidiPort Port)? DeviceAt(Point at)
		{
			foreach (var (input, items) in new[] { (true, inputs), (false, outputs) })
			{
				foreach (var (port, (item, _)) in items)
				{
					if ((input ? presentInputs : presentOutputs).Contains(port)
					    && item.TranslatePoint(new Point(0, 0), board) is { } topLeft && new Rect(topLeft, item.Bounds.Size).Contains(at))
					{
						return (input, port);
					}
				}
			}

			return null;
		}

		/// <summary>
		/// The middle of a device's dot, on the board: the device listed as it is, or (a route's) the one there now
		/// that it is (see MidiRouting.Find); null when it isn't listed (or laid out).
		/// </summary>
		private Point? DotCenter((bool Input, MidiPort Port) device)
		{
			var items = device.Input ? inputs : outputs;
			var port = items.ContainsKey(device.Port) ? device.Port : MidiRouting.Find(device.Port, device.Input ? presentInputs : presentOutputs);
			return port != null && items.TryGetValue(port, out var listed)
				? listed.Dot.TranslatePoint(new Point(listed.Dot.Bounds.Width / 2, listed.Dot.Bounds.Height / 2), board)
				: null;
		}

		// The lines' places when last drawn, so a layout pass that moved nothing doesn't draw them again.
		private string drawn = "";

		/// <summary>A line between each routed input and output (its wide, unseen twin takes the click that takes it away).</summary>
		private void DrawLines()
		{
			var shown = routes
				.Select(route => (Route: route, From: DotCenter((true, route.Input)), To: DotCenter((false, route.Output))))
				.Where(line => line.From != null && line.To != null)
				.ToList();
			var key = string.Join(";", shown.Select(line => $"{line.From}{line.To}"));
			if (key == drawn)
			{
				return;
			}

			drawn = key;
			foreach (var old in lines.Children.Where(child => child != dragLine).ToList())
			{
				lines.Children.Remove(old);
			}

			foreach (var (route, from, to) in shown)
			{
				var curve = Curve(from!.Value, to!.Value);
				var line = LinePath(2.5, 1);
				line.Data = curve;
				line.IsHitTestVisible = false;
				var hit = new Path
				{
					Data = curve,
					Stroke = Brushes.Transparent,
					StrokeThickness = 16,
					Cursor = new Cursor(StandardCursorType.Hand),
				};
				ToolTip.SetTip(hit, L.T("Click to take away the route from {0} to {1}", route.Input.Name, route.Output.Name));
				hit.PointerPressed += (_, e) =>
				{
					e.Handled = true;
					routes.Remove(route);
					Save();
				};
				lines.Children.Add(line);
				lines.Children.Add(hit);
			}
		}

		/// <summary>A line in the highlight colour.</summary>
		private static Path LinePath(double thickness, double opacity)
		{
			var path = new Path { StrokeThickness = thickness, Opacity = opacity, StrokeLineCap = PenLineCap.Round };
			path.Bind(Shape.StrokeProperty, path.GetResourceObservable("SystemAccentColor", value => value is Color color ? new SolidColorBrush(color) : Brushes.Gray));
			return path;
		}

		/// <summary>A gentle S from one point to another, leaving and arriving level.</summary>
		private static Geometry Curve(Point from, Point to)
		{
			var bend = Math.Max(24, Math.Abs(to.X - from.X) / 2);
			var direction = to.X >= from.X ? 1 : -1;
			var figure = new PathFigure { StartPoint = from, IsClosed = false, IsFilled = false };
			figure.Segments!.Add(new BezierSegment
			{
				Point1 = new Point(from.X + bend * direction, from.Y),
				Point2 = new Point(to.X - bend * direction, to.Y),
				Point3 = to,
			});
			return new PathGeometry { Figures = { figure } };
		}
	}
}
