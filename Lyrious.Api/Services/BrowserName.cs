namespace Lyrious.Api.Services;

/// <summary>Tells which browser and system a web request comes from, in words a member knows.</summary>
public static class BrowserName
{
	// In this order: most browsers also name the ones they're built on.
	private static readonly (string Mark, string Name)[] Browsers =
	[
		("Edg", "Edge"), ("OPR/", "Opera"), ("SamsungBrowser", "Samsung Internet"),
		("Firefox", "Firefox"), ("FxiOS", "Firefox"), ("CriOS", "Chrome"), ("Chrome", "Chrome"), ("Safari", "Safari"),
	];

	private static readonly (string Mark, string Name)[] Systems =
	[
		("iPhone", "iPhone"), ("iPad", "iPad"), ("Android", "Android"), ("Windows", "Windows"),
		("CrOS", "ChromeOS"), ("Mac OS X", "macOS"), ("Linux", "Linux"),
	];

	/// <summary>E.g. "Chrome, Android"; empty when the user agent doesn't say.</summary>
	public static string From(string userAgent)
	{
		return string.Join(", ", new[] { Find(Browsers), Find(Systems) }.OfType<string>());

		string? Find((string Mark, string Name)[] known)
			=> known.FirstOrDefault(one => userAgent.Contains(one.Mark, StringComparison.Ordinal)).Name;
	}
}
