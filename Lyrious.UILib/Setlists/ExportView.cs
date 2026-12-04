using System;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Lyrious.UILib.Localization;

namespace Lyrious.UILib.Setlists
{
	/// <summary>The site manager's page for exporting all the server's data (left drawer → Site manager → Export).</summary>
	public sealed class ExportView : UserControl
	{
		private readonly ISetlistService service;

		public ExportView(ISetlistService service)
		{
			this.service = service;
			Content = PageLayout.Page(L.T("Export"), new StackPanel { Children = { ExportRow() } }, closable: true, icon: AppIcons.SiteManager);
		}

		/// <summary>
		/// "Export all data": all the server's data (members, bands, songbooks, setlists, songs, settings,
		/// sessions and release notes) as a JSON file or a SQLite database, saved where the site manager
		/// chooses; how it went shows beside the buttons.
		/// </summary>
		private Control ExportRow()
		{
			var json = new Button { Content = L.T("JSON…"), VerticalAlignment = VerticalAlignment.Center };
			var sqlite = new Button { Content = L.T("SQLite…"), VerticalAlignment = VerticalAlignment.Center };
			ToolTip.SetTip(json, L.T("All the data as one JSON file"));
			ToolTip.SetTip(sqlite, L.T("All the data as a SQLite database, a table for each kind"));
			var message = new TextBlock { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, IsVisible = false };

			async Task ExportAsync(bool asSqlite)
			{
				if (TopLevel.GetTopLevel(this)?.StorageProvider is not { CanSave: true } storage)
				{
					SiteManagerView.Show(message, L.T("Saving files isn't possible here."), error: true);
					return;
				}

				var stamp = DateTime.Now.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
				var file = await storage.SaveFilePickerAsync(new Avalonia.Platform.Storage.FilePickerSaveOptions
				{
					Title = L.T("Export all data"),
					SuggestedFileName = asSqlite ? $"lyrious-export-{stamp}.db" : $"lyrious-export-{stamp}.json",
					FileTypeChoices =
					[
						asSqlite
							? new Avalonia.Platform.Storage.FilePickerFileType(L.T("SQLite database")) { Patterns = ["*.db"] }
							: new Avalonia.Platform.Storage.FilePickerFileType(L.T("JSON file")) { Patterns = ["*.json"] },
					],
				});
				if (file == null)
				{
					return;
				}

				json.IsEnabled = sqlite.IsEnabled = false;
				SiteManagerView.Show(message, L.T("Exporting…"), error: false);
				try
				{
					var data = await service.ExportAllDataAsync(asSqlite);
					await using var stream = await file.OpenWriteAsync();
					await stream.WriteAsync(data);
					SiteManagerView.Show(message, L.T("Exported to {0}.", file.Name), error: false);
				}
				catch (Exception ex)
				{
					SiteManagerView.Show(message, L.T("Couldn't export. {0}", ex.Message), error: true);
				}
				finally
				{
					json.IsEnabled = sqlite.IsEnabled = true;
				}
			}

			json.Click += (_, _) => _ = ExportAsync(false);
			sqlite.Click += (_, _) => _ = ExportAsync(true);
			var label = new TextBlock { Text = L.T("Export all data:"), VerticalAlignment = VerticalAlignment.Center };
			ToolTip.SetTip(label, L.T("Members (without their passwords), groups, memberships, songbooks, songs, setlists, song settings, sessions and release notes, removed ones too."));
			return new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 8, LineSpacing = 6, Children = { label, json, sqlite, message } };
		}
	}
}
