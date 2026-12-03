using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Lyrious.UILib.Localization;

namespace Lyrious.UILib.Setlists
{
	/// <summary>
	/// The user manual (from About): one section at a time, with the list of sections at the right to go to
	/// another (on a narrow screen, a dropdown above). Links in a section go to the section they name, or open
	/// a web page in the browser. The manual is in English.
	/// </summary>
	public sealed partial class ManualView : UserControl
	{
		private const double NarrowWidth = 640;

		private readonly ListBox list = new() { Width = 240, Margin = new Thickness(16, 0, 0, 0) };
		private readonly SettingComboBox choice = new() { HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 0, 0, 12) };
		private readonly ScrollViewer reader = new() { HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
		private readonly Grid layout;
		private readonly IReadOnlyList<(string File, string Title)> sections;
		private bool showing;

		/// <param name="back">Goes back to where the manual was opened from (About).</param>
		public ManualView(Action back)
		{
			sections = Sections();
			foreach (var (_, title) in sections)
			{
				list.Items.Add(new ListBoxItem { Content = title });
				choice.Items.Add(new ComboBoxItem { Content = title });
			}

			list.SelectionChanged += (_, _) => Choose(list.SelectedIndex);
			choice.SelectionChanged += (_, _) => Choose(choice.SelectedIndex);

			DockPanel.SetDock(choice, Dock.Top);
			var main = new DockPanel { Children = { choice, reader } };
			Grid.SetColumn(list, 1);
			layout = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { main, list } };
			// The list of sections at the right when there's room; else a dropdown above the section.
			SizeChanged += (_, e) => Fit(e.NewSize.Width);
			Fit(Bounds.Width);

			Content = PageLayout.Page(L.T("User manual"), layout, backText: L.T("About"), back: back, closable: true, icon: AppIcons.About);
			Show(0);
		}

		private void Fit(double width)
		{
			var narrow = width > 0 && width < NarrowWidth;
			list.IsVisible = !narrow;
			choice.IsVisible = narrow;
		}

		private void Choose(int index)
		{
			if (!showing && index >= 0)
			{
				Show(index);
			}
		}

		/// <summary>Shows a section (by its place in the list), at its top, chosen in both lists.</summary>
		private void Show(int index)
		{
			if (index < 0 || index >= sections.Count)
			{
				return;
			}

			showing = true;
			list.SelectedIndex = index;
			choice.SelectedIndex = index;
			showing = false;
			reader.Content = Markdown.Render(Read(sections[index].File), OpenLink);
			reader.Offset = default;
		}

		/// <summary>A link: to a section of the manual (its file), or a web page, opened in the browser.</summary>
		private void OpenLink(string target)
		{
			var file = target.Split('#')[0];
			var index = sections.ToList().FindIndex(section => string.Equals(section.File, file, StringComparison.OrdinalIgnoreCase));
			if (index >= 0)
			{
				Show(index);
			}
			else if (Uri.TryCreate(target, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" or "mailto")
			{
				_ = TopLevel.GetTopLevel(this)?.Launcher.LaunchUriAsync(uri);
			}
		}

		/// <summary>The manual's sections: its contents page first, then those its contents list ("1. [Title](file.md): …").</summary>
		private static IReadOnlyList<(string File, string Title)> Sections()
		{
			var sections = new List<(string File, string Title)> { ("README.md", L.T("Contents")) };
			foreach (Match entry in ContentsEntry().Matches(Read("README.md")))
			{
				sections.Add((entry.Groups["file"].Value, entry.Groups["title"].Value));
			}

			return sections;
		}

		/// <summary>A section's text, as built into the app (from docs/manual); empty when it isn't there.</summary>
		private static string Read(string file)
		{
			using var stream = typeof(ManualView).Assembly.GetManifestResourceStream($"Lyrious.UILib.Manual.{file}");
			if (stream == null)
			{
				return "";
			}

			using var reader = new System.IO.StreamReader(stream);
			return reader.ReadToEnd().Replace("\r\n", "\n");
		}

		[GeneratedRegex(@"^\d+\.\s+\[(?<title>[^\]]+)\]\((?<file>[^)]+\.md)\)", RegexOptions.Multiline)]
		private static partial Regex ContentsEntry();
	}

	/// <summary>
	/// Shows Markdown as the manual writes it: headings, paragraphs, lists, tables, code blocks, quotes,
	/// and in the text **bold**, _italic_, `code` and [links](target).
	/// </summary>
	public static partial class Markdown
	{
		private static readonly FontFamily Monospace = new("Cascadia Mono, Consolas, Menlo, monospace");

		/// <param name="openLink">Called with a link's target when it's clicked.</param>
		public static Control Render(string text, Action<string> openLink)
		{
			var blocks = new StackPanel { Spacing = 10, Margin = new Thickness(0, 0, 0, 24) };
			var lines = text.Split('\n');
			var paragraph = new List<string>();

			void EndParagraph()
			{
				if (paragraph.Count > 0)
				{
					blocks.Children.Add(Text(string.Join(' ', paragraph), openLink));
					paragraph.Clear();
				}
			}

			for (var at = 0; at < lines.Length; at++)
			{
				var line = lines[at].TrimEnd();
				if (line.Length == 0)
				{
					EndParagraph();
					continue;
				}

				if (line.StartsWith("```"))
				{
					EndParagraph();
					var code = new List<string>();
					while (++at < lines.Length && !lines[at].TrimStart().StartsWith("```"))
					{
						code.Add(lines[at].TrimEnd());
					}

					blocks.Children.Add(CodeBlock(string.Join('\n', code)));
					continue;
				}

				if (Heading().Match(line) is { Success: true } heading)
				{
					EndParagraph();
					blocks.Children.Add(HeadingText(heading.Groups["marks"].Length, heading.Groups["text"].Value, openLink));
					continue;
				}

				if (line.StartsWith('|'))
				{
					EndParagraph();
					var rows = new List<string>();
					for (; at < lines.Length && lines[at].TrimStart().StartsWith('|'); at++)
					{
						rows.Add(lines[at].Trim());
					}

					at--;
					blocks.Children.Add(Table(rows, openLink));
					continue;
				}

				if (line.StartsWith('>'))
				{
					EndParagraph();
					var quoted = new List<string>();
					for (; at < lines.Length && lines[at].StartsWith('>'); at++)
					{
						quoted.Add(lines[at].TrimStart('>').Trim());
					}

					at--;
					blocks.Children.Add(Quote(Render(string.Join('\n', quoted), openLink)));
					continue;
				}

				if (ListItem().Match(line) is { Success: true })
				{
					EndParagraph();
					var items = new List<(string Mark, string Text)>();
					for (; at < lines.Length; at++)
					{
						var next = lines[at].TrimEnd();
						if (ListItem().Match(next) is { Success: true } item)
						{
							var mark = item.Groups["mark"].Value;
							items.Add((mark is "-" or "*" ? "•" : mark, item.Groups["text"].Value));
						}
						else if (next.Length > 0 && char.IsWhiteSpace(next[0]) && items.Count > 0)
						{
							// A line of the item before, indented under it.
							items[^1] = (items[^1].Mark, items[^1].Text + " " + next.Trim());
						}
						else
						{
							break;
						}
					}

					at--;
					blocks.Children.Add(List(items, openLink));
					continue;
				}

				paragraph.Add(line.Trim());
			}

			EndParagraph();
			return blocks;
		}

		private static Control HeadingText(int level, string text, Action<string> openLink)
		{
			var heading = Text(text, openLink);
			heading.FontWeight = level <= 2 ? FontWeight.Bold : FontWeight.SemiBold;
			heading.FontSize = level switch { 1 => 26, 2 => 21, 3 => 18, _ => 16 };
			heading.Margin = new Thickness(0, level == 1 ? 0 : 10, 0, 0);
			return heading;
		}

		private static Control List(List<(string Mark, string Text)> items, Action<string> openLink)
		{
			var list = new StackPanel { Spacing = 4 };
			foreach (var (mark, text) in items)
			{
				var bullet = new TextBlock { Text = mark, MinWidth = 22, Margin = new Thickness(4, 0, 4, 0) };
				DockPanel.SetDock(bullet, Dock.Left);
				list.Children.Add(new DockPanel { Children = { bullet, Text(text, openLink) } });
			}

			return list;
		}

		/// <summary>A table: its first row the heading, the second (dashes) left out; the last column takes the room left.</summary>
		private static Control Table(List<string> rows, Action<string> openLink)
		{
			var cells = rows
				.Where(row => !TableSeparator().IsMatch(row))
				.Select(row => row.Trim('|').Split('|').Select(cell => cell.Trim()).ToList())
				.ToList();
			var columns = cells.Count == 0 ? 0 : cells.Max(row => row.Count);
			var grid = new Grid { HorizontalAlignment = HorizontalAlignment.Left };
			for (var column = 0; column < columns; column++)
			{
				grid.ColumnDefinitions.Add(new ColumnDefinition(column == columns - 1 ? GridLength.Star : GridLength.Auto));
			}

			for (var row = 0; row < cells.Count; row++)
			{
				grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
				for (var column = 0; column < cells[row].Count; column++)
				{
					var text = Text(cells[row][column], openLink);
					if (row == 0)
					{
						text.FontWeight = FontWeight.SemiBold;
					}

					var cell = new Border { Padding = new Thickness(0, 4, 16, 4), BorderThickness = new Thickness(0, 0, 0, 1), Child = text };
					cell.Bind(Border.BorderBrushProperty, cell.GetResourceObservable(LyriousTheme.CardBrush));
					Grid.SetRow(cell, row);
					Grid.SetColumn(cell, column);
					grid.Children.Add(cell);
				}
			}

			return grid;
		}

		private static Control CodeBlock(string code)
		{
			var block = new Border
			{
				CornerRadius = new CornerRadius(6),
				Padding = new Thickness(12, 8),
				Child = new ScrollViewer
				{
					HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
					VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
					Content = new TextBlock { Text = code, FontFamily = Monospace, FontSize = 14 },
				},
			};
			block.Bind(Border.BackgroundProperty, block.GetResourceObservable(LyriousTheme.CardBrush));
			return block;
		}

		private static Control Quote(Control content)
		{
			var quote = new Border { BorderThickness = new Thickness(3, 0, 0, 0), Padding = new Thickness(12, 0, 0, 0), Opacity = 0.85, Child = content };
			quote.Bind(Border.BorderBrushProperty, quote.GetResourceObservable("SystemAccentColor", value => value is Color color ? new SolidColorBrush(color) : Brushes.Gray));
			if (content is StackPanel panel)
			{
				panel.Margin = default;
			}

			return quote;
		}

		/// <summary>A line of text with its **bold**, _italic_, `code` and [links](target).</summary>
		private static TextBlock Text(string text, Action<string> openLink)
		{
			var block = new TextBlock { TextWrapping = TextWrapping.Wrap };
			block.Inlines ??= [];
			var at = 0;
			foreach (Match token in InlineToken().Matches(text))
			{
				if (token.Index > at)
				{
					block.Inlines.Add(new Run(text[at..token.Index]));
				}

				at = token.Index + token.Length;
				if (token.Groups["code"].Success)
				{
					var run = new Run(token.Groups["code"].Value) { FontFamily = Monospace };
					run.Bind(TextElement.BackgroundProperty, block.GetResourceObservable(LyriousTheme.CardBrush));
					block.Inlines.Add(run);
				}
				else if (token.Groups["bold"].Success)
				{
					block.Inlines.Add(new Run(token.Groups["bold"].Value) { FontWeight = FontWeight.Bold });
				}
				else if (token.Groups["italic"].Success)
				{
					block.Inlines.Add(new Run(token.Groups["italic"].Value) { FontStyle = FontStyle.Italic });
				}
				else
				{
					block.Inlines.Add(Link(token.Groups["label"].Value, token.Groups["target"].Value, openLink));
				}
			}

			if (at < text.Length)
			{
				block.Inlines.Add(new Run(text[at..]));
			}

			return block;
		}

		/// <summary>A link in the text: in the highlight colour, underlined, opening its target when clicked.</summary>
		private static Inline Link(string label, string target, Action<string> openLink)
		{
			var text = new TextBlock
			{
				Text = label,
				TextDecorations = TextDecorations.Underline,
				Cursor = new Cursor(StandardCursorType.Hand),
				Background = Brushes.Transparent,
			};
			text.Bind(TextBlock.ForegroundProperty, text.GetResourceObservable("SystemAccentColor", value => value is Color color ? new SolidColorBrush(color) : Brushes.Gray));
			ToolTip.SetTip(text, target.EndsWith(".md", StringComparison.OrdinalIgnoreCase) ? null : target);
			text.PointerReleased += (_, e) =>
			{
				e.Handled = true;
				openLink(target);
			};
			return new InlineUIContainer(text) { BaselineAlignment = BaselineAlignment.TextBottom };
		}

		[GeneratedRegex(@"^(?<marks>#{1,6})\s+(?<text>.*)$")]
		private static partial Regex Heading();

		[GeneratedRegex(@"^\s{0,3}(?<mark>[-*]|\d+\.)\s+(?<text>.*)$")]
		private static partial Regex ListItem();

		[GeneratedRegex(@"^\|?\s*:?-{3,}")]
		private static partial Regex TableSeparator();

		[GeneratedRegex(@"`(?<code>[^`]+)`|\*\*(?<bold>[^*]+)\*\*|(?<![\w])_(?<italic>[^_]+)_(?![\w])|\[(?<label>[^\]]+)\]\((?<target>[^)\s]+)\)")]
		private static partial Regex InlineToken();
	}
}
