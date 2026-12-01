using Lyrious.CoreLib;
using Lyrious.CoreLib.Models;

namespace Lyrious.Api.Controllers;

/// <summary>The recordings of the bands' sessions (api/sessionrecording), synced like the rest of a band's data.</summary>
public class SessionRecordingController(LyriousRepository repo) : Controller<SessionRecording>(repo);
