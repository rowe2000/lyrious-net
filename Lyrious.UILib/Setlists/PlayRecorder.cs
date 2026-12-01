using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Concentus;
using Concentus.Enums;
using Concentus.Oggfile;
using Lyrious.UILib.Localization;

namespace Lyrious.UILib.Setlists
{
	/// <summary>
	/// Records the band's session, when this device records (a device setting, see
	/// <see cref="PlaybackSettings.RecordPlays"/>): from logging in (or turning it on) until logging out
	/// (or turning it off), the device's sound input in two channels (see <see cref="IAudioRecorder"/>),
	/// in one OGG file (Opus). Each song played keeps where it is in that file (from play until it
	/// stops) with the play in the band's playlog, so Sessions plays it from there. After a song the
	/// file is kept in Sound files on this device, and sent to the server for the band's other devices
	/// (see <see cref="SoundSync"/>). A file without any song played in it isn't kept. A new file is
	/// begun for another band or day (another session), and before a file gets too big to be kept.
	/// </summary>
	public sealed class PlayRecorder(ISetlistService service, Action<string> notice)
	{
		// Shorter than this, a song is taken for a slip (play pressed and stopped again): no recording with its play.
		private static readonly TimeSpan Shortest = TimeSpan.FromSeconds(3);

		// As long as a play's recording link may be (Play.MaxRecordingLength on the server).
		private const int MaxRecordingLength = 300;

		// Between songs a new file is begun once the file is this big; during a song only once it can't grow any more.
		private const long FullSize = MediaLinks.MaxSoundSize - 16L * 1024 * 1024;
		private const long LargestSize = MediaLinks.MaxSoundSize - 2L * 1024 * 1024;

		// A file is sent to the server after a song at most this often (each time it's sent whole); always when it ends.
		private static readonly TimeSpan SendEvery = TimeSpan.FromMinutes(10);

		// Everything below is shared with the device's sound thread.
		private readonly object gate = new();
		// Whether the device is recording, or starting to.
		private bool recording;
		// Changes each time recording starts, so sound from an earlier start is left out.
		private int run;
		private int? sampleRate;
		// The sound before the file was begun (until the sample rate is known).
		private readonly List<short[]> waiting = [];
		private Session? session;
		// The song being recorded now; null between songs.
		private Take? take;

		/// <summary>Whether this device can record (it has a sound input and keeps sound files).</summary>
		public static bool IsSupported => App.AudioRecorder != null && App.SoundStore != null;

		/// <summary>Starts recording, when this device records and it isn't yet (on logging in, or turning it on).</summary>
		public void Begin()
		{
			int thisRun;
			lock (gate)
			{
				if (!PlaybackSettings.RecordPlays || !IsSupported || recording)
				{
					return;
				}

				recording = true;
				thisRun = ++run;
				sampleRate = null;
				waiting.Clear();
			}

			_ = StartDeviceAsync(thisRun);
		}

		/// <summary>
		/// Stops recording (on logging out, the app closing, or turning it off): a song being recorded
		/// gets its recording, and the file is kept as it ends (if a song was played in it).
		/// </summary>
		public async Task EndAsync()
		{
			lock (gate)
			{
				if (!recording)
				{
					return;
				}

				recording = false;
				run++;
			}

			try
			{
				await App.AudioRecorder!.StopAsync();
			}
			catch (Exception ex)
			{
				System.Diagnostics.Debug.WriteLine($"Couldn't stop recording: {ex.Message}");
			}

			await StopAsync();
			Session? ended;
			lock (gate)
			{
				ended = session;
				session = null;
				waiting.Clear();
			}

			if (ended != null)
			{
				await FinishAsync(ended);
			}
		}

		/// <summary>A song starts: from here it's the song's part of the file (recording now if it isn't yet).</summary>
		/// <param name="play">The play, as it's being added to the playlog (null when it couldn't be).</param>
		public void Start(Guid groupId, Guid songId, string songName, Task<Guid?> play)
		{
			Begin();
			Session? ended = null;
			lock (gate)
			{
				if (!recording || take != null)
				{
					return;
				}

				// Another band's song, another day, or a full file: a session (or part) of its own, in a file of its own.
				if (session is { } current && (current.GroupId is { } band && band != groupId || current.Started.Date != DateTime.Today || current.Output.Length >= FullSize))
				{
					ended = current;
					session = NewSession();
				}

				take = new Take(songId, songName, play);
				if (session is { } file)
				{
					file.Played(groupId, songId);
					take.Session = file;
					take.FirstSample = file.Samples;
				}
				else
				{
					// Begun once the sound input's rate is known (see Write).
					take.GroupId = groupId;
				}
			}

			if (ended != null)
			{
				_ = FinishAsync(ended);
			}
		}

		/// <summary>The song stops (or is left): the play gets where it is in the file, and the file is kept.</summary>
		public async Task StopAsync()
		{
			Take? stopped;
			Session? file;
			double start = 0, stop = 0;
			byte[]? content = null;
			var send = false;
			lock (gate)
			{
				stopped = take;
				take = null;
				file = stopped?.Session;
				if (stopped == null || file == null)
				{
					return;
				}

				start = file.Seconds(stopped.FirstSample);
				stop = file.Seconds(stopped.LastSample ?? file.Samples);
				if (stop - start >= Shortest.TotalSeconds)
				{
					lock (file)
					{
						content = file.Output.ToArray();
						// A file that has ended (its last song with it) is sent now; one still recorded now and then.
						send = file.Ended || DateTime.UtcNow - file.SentAt >= SendEvery;
					}

					if (send)
					{
						file.SentAt = DateTime.UtcNow;
					}
				}
			}

			if (content == null)
			{
				return;
			}

			try
			{
				await App.SoundStore!.SaveAsync(file.SoundId, new MemoryStream(content));
				if (await stopped.Play is { } playId)
				{
					var sound = new SoundFile(file.SoundId, file.Name, start, stop);
					await service.SetPlayRecordingAsync(playId, MediaLinks.SoundLink(sound, MaxRecordingLength));
				}

				if (send)
				{
					SoundSync.Upload(stopped.SongId, file.SoundId);
				}

				notice(L.T("Recorded {0}: it's in Sound files and the playlog", stopped.SongName));
			}
			catch (Exception ex)
			{
				notice(L.T("The recording couldn't be kept. {0}", ex.Message));
			}
		}

		/// <summary>Starts the device recording; when it can't, says why (as a notice) and stops trying until the next login.</summary>
		private async Task StartDeviceAsync(int thisRun)
		{
			try
			{
				var rate = await App.AudioRecorder!.StartAsync(PlaybackSettings.RecordingInput, (samples, count) => Write(thisRun, samples, count));
				lock (gate)
				{
					if (run == thisRun)
					{
						sampleRate = rate;
					}
				}

				// What came before the rate was known.
				Write(thisRun, [], 0);
			}
			catch (Exception ex)
			{
				lock (gate)
				{
					if (run == thisRun)
					{
						recording = false;
						take = null;
					}
				}

				notice(L.T("Couldn't record the song. {0}", ex.Message));
			}
		}

		/// <summary>New sound from the device (any thread): added to the file, encoded as it comes.</summary>
		private void Write(int fromRun, short[] samples, int count)
		{
			Session? ended = null;
			lock (gate)
			{
				if (fromRun != run)
				{
					return;
				}

				if (session == null)
				{
					if (count > 0)
					{
						waiting.Add(samples[..count]);
					}

					if (sampleRate == null)
					{
						return;
					}

					session = NewSession();
					if (take is { Session: null } first)
					{
						first.Session = session;
						first.FirstSample = 0;
						session.Played(first.GroupId!.Value, first.SongId);
					}

					foreach (var early in waiting)
					{
						session.Write(early, early.Length);
					}

					waiting.Clear();
					return;
				}

				// Another day, or too big: a new file, between songs when it can be.
				var current = session;
				var idle = take == null;
				if (current.Output.Length >= LargestSize || idle && (current.Output.Length >= FullSize || current.Started.Date != DateTime.Today))
				{
					ended = current;
					session = NewSession();
					if (take is { } playing)
					{
						// The song's recording ends where its file does.
						playing.LastSample = current.Samples;
					}
				}

				session.Write(samples, count);
			}

			if (ended != null)
			{
				_ = FinishAsync(ended);
			}
		}

		/// <summary>A new file for the session, from now (with the sound input's rate).</summary>
		private Session NewSession()
		{
			var started = DateTime.Now;
			var name = L.T("Session {0}", started.ToString("yyyy-MM-dd HH.mm", System.Globalization.CultureInfo.InvariantCulture)) + ".ogg";
			return new Session(started, name, sampleRate ?? 48000);
		}

		/// <summary>Ends a file (no more sound goes into it): kept as it ends and sent to the server, if a song was played in it; otherwise let go.</summary>
		private static async Task FinishAsync(Session ended)
		{
			byte[] content;
			Guid songId;
			lock (ended)
			{
				ended.Ended = true;
				if (ended.SongId is not { } played)
				{
					return;
				}

				songId = played;
				ended.Ogg.Finish();
				content = ended.Output.ToArray();
			}

			try
			{
				await App.SoundStore!.SaveAsync(ended.SoundId, new MemoryStream(content));
				SoundSync.Upload(songId, ended.SoundId);
			}
			catch (Exception ex)
			{
				System.Diagnostics.Debug.WriteLine($"Couldn't keep the session's recording: {ex.Message}");
			}
		}

		/// <summary>A song being recorded: the song, its play, and where it is in the session's file.</summary>
		private sealed class Take(Guid songId, string songName, Task<Guid?> play)
		{
			public Guid SongId { get; } = songId;
			public string SongName { get; } = songName;
			public Task<Guid?> Play { get; } = play;
			// The band, until the file is begun (the sound input's rate not known yet).
			public Guid? GroupId { get; set; }
			public Session? Session { get; set; }
			public long FirstSample { get; set; }
			// Where it ends when its file ended during it; null: where the file is when it stops.
			public long? LastSample { get; set; }
		}

		/// <summary>A session's file being recorded: the band it's for (once a song is played), and the file it's becoming.</summary>
		private sealed class Session
		{
			private static readonly TimeSpan PageLength = TimeSpan.FromMilliseconds(250);

			public Session(DateTime started, string name, int sampleRate)
			{
				Started = started;
				Name = name;
				SoundId = MediaLinks.NewSoundId(name);
				SampleRate = sampleRate;
				var encoder = OpusCodecFactory.CreateEncoder(48000, 2, OpusApplication.OPUS_APPLICATION_AUDIO);
				// As much compressed as chosen in Settings (128 kbit/s unless changed).
				encoder.Bitrate = PlaybackSettings.RecordingBitrate * 1000;
				var tags = new OpusTags();
				tags.Fields[OpusTagName.Title] = System.IO.Path.GetFileNameWithoutExtension(name);
				// Any sample rate: the writer makes it Opus's 48 kHz itself.
				Ogg = new OpusOggWriteStream(encoder, Output, tags, sampleRate)
				{
					// Short pages: the file kept after a song has (almost) all of that song in it.
					MaxAudioLengthPerPage = PageLength,
				};
			}

			public DateTime Started { get; }
			public string Name { get; }
			public string SoundId { get; }
			public int SampleRate { get; }
			public MemoryStream Output { get; } = new();
			public OpusOggWriteStream Ogg { get; }
			public long Samples { get; private set; }
			// The band, and a song of it (for sending the file to the band's folder on the server); null until a song is played.
			public Guid? GroupId { get; private set; }
			public Guid? SongId { get; private set; }
			// Whether it has ended: no more sound goes into it.
			public bool Ended { get; set; }
			public DateTime SentAt { get; set; } = DateTime.MinValue;

			public void Played(Guid groupId, Guid songId)
			{
				GroupId = groupId;
				SongId = songId;
			}

			public void Write(short[] samples, int count)
			{
				if (count > 0)
				{
					lock (this)
					{
						Ogg.WriteSamples(samples, 0, count);
						Samples += count;
					}
				}
			}

			/// <summary>Where a sample is in the file, in seconds from its start.</summary>
			public double Seconds(long sample) => (double)sample / 2 / SampleRate;
		}
	}
}
