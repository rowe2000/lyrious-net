using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Lyrious.Api.Controllers;

/// <summary>
/// The pages of the song sites the app's "Find online" reads (Ultimate Guitar's search and its chords and
/// tabs, Lyrics.com's search and its songs' lyrics), fetched here for the web app: a browser doesn't let a
/// page read another site, so the web app reads them through its own server, as the other apps read them
/// straight. Only those pages; anything else is refused.
/// </summary>
[ApiController]
[Route("api/online")]
[AllowAnonymous]
public class OnlinePageController : ControllerBase
{
	private static readonly HttpClient Sites = CreateClient();

	private static HttpClient CreateClient()
	{
		var client = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
		// Says who it is, as the app does to these sites.
		client.DefaultRequestHeaders.UserAgent.ParseAdd("Lyrious/1.0");
		return client;
	}

	/// <summary>
	/// The page at <paramref name="url"/> as the site answers it: its HTML and its status (e.g. 404 when
	/// Ultimate Guitar finds nothing). 400 for an address that isn't one of the pages "Find online" reads.
	/// </summary>
	[HttpGet("page")]
	public async Task<IActionResult> Page([FromQuery] string url, CancellationToken cancellationToken)
	{
		if (!Uri.TryCreate(url, UriKind.Absolute, out var address) || !IsAllowed(address))
		{
			return BadRequest("Only Ultimate Guitar's and Lyrics.com's search and song pages can be read.");
		}

		try
		{
			using var response = await Sites.GetAsync(address, cancellationToken);
			var page = await response.Content.ReadAsStringAsync(cancellationToken);
			return new ContentResult { StatusCode = (int)response.StatusCode, Content = page, ContentType = "text/html; charset=utf-8" };
		}
		catch (HttpRequestException ex)
		{
			return StatusCode(StatusCodes.Status502BadGateway, ex.Message);
		}
		catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
		{
			return StatusCode(StatusCodes.Status504GatewayTimeout, "The site didn't answer in time.");
		}
	}

	/// <summary>Whether the address is one of the pages "Find online" reads (see the class).</summary>
	private static bool IsAllowed(Uri address)
	{
		if (address.Scheme != Uri.UriSchemeHttps || !address.IsDefaultPort)
		{
			return false;
		}

		var path = address.AbsolutePath;
		return address.Host.ToLowerInvariant() switch
		{
			"www.ultimate-guitar.com" => path.Equals("/search.php", StringComparison.OrdinalIgnoreCase),
			"tabs.ultimate-guitar.com" => path.StartsWith("/tab/", StringComparison.OrdinalIgnoreCase),
			"www.lyrics.com" => path.Equals("/serp.php", StringComparison.OrdinalIgnoreCase)
				|| path.StartsWith("/lyric/", StringComparison.OrdinalIgnoreCase)
				|| path.StartsWith("/lyric-lf/", StringComparison.OrdinalIgnoreCase)
				|| path.StartsWith("/sublyric/", StringComparison.OrdinalIgnoreCase),
			_ => false,
		};
	}
}
