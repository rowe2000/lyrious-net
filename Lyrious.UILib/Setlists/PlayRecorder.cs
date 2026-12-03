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
	/// in one OGG file (Opus). The file is kept with the band's session (see
	/// <see cref="ISetlistService.KeepSessionRecordingAsync"/>) with when it started, so every song played
	/// in the session (by this member or another, on this device or another) is found in it by its time.
	/// A song this member plays also keeps where it is in the file with its play. After a song (played
	/// here or followed with band sync) the file is kept in Sound files on this device, and sent to the
	/// server for the band's other devices (see <see cref="SoundSync"/>). A file without any song played
	/// in it isn't kept. A new file is begun for another band or day (another session), and before a
	/// file gets too big to be kept.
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
		// A song followed (band sync) before the file was begun: its band and song, for the file once it is.
		private (Guid GroupId, Guid SongId)? playedBeforeFile;

		// The recorder recording on this device now (one at a time: the logged-in member's); null when none records.
		private static PlayRecorder? active;

		/// <summary>Whether this device is recording the band's session now (see Sessions' red recording mark).</summary>
		public static bool IsRecordingNow => active is { } recorder && recorder.recording;

		/// <summary>Raised (on any thread) when this device starts or stops recording: see <see cref="IsRecordingNow"/>.</summary>
		public static event Action? RecordingChanged;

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
				active = this;
				thisRun = ++run;
				sampleRate = null;
				waiting.Clear();
			}

			RecordingChanged?.Invoke();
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
				if (active == this)
				{
					active = null;
				}

				run++;
			}

			RecordingChanged?.Invoke();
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
				if (session is { } current && (current.GroupId is { } group && group != groupId || current.Started.Date != DateTime.Today || current.Output.Length >= FullSize))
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

		/// <summary>
		/// A song of the band plays here (also one followed with band sync, played by another member): the file
		/// is the band's session's, and is kept (see <see cref="SongStoppedAsync"/>).
		/// </summary>
		public void SongPlaying(Guid groupId, Guid songId)
		{
			Begin();
			Session? ended = null;
			lock (gate)
			{
				if (!recording)
				{
					return;
				}

				if (session is not { } current)
				{
					playedBeforeFile = (groupId, songId);
					return;
				}

				// Another band's song: a session of its own, in a file of its own.
				if (current.GroupId is { } group && group != groupId)
				{
					ended = current;
					session = NewSession();
				}

				session.Played(groupId, songId);
			}

			if (ended != null)
			{
				_ = FinishAsync(ended);
			}
		}

		/// <summary>A song stops here that wasn't this member's own play (followed with band sync): the file is kept as it is now.</summary>
		public async Task SongStoppedAsync()
		{
			Session? file;
			lock (gate)
			{
				file = take == null ? session : null;
			}

			if (file?.SongId != null)
			{
				await KeepAsync(file, final: false);
			}
		}

		/// <summary>The song stops (or is left): the play gets where it is in the file, and the file is kept.</summary>
		public async Task StopAsync()
		{
			Take? stopped;
			Session? file;
			double start = 0, stop = 0;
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
			}

			if (stop - start < Shortest.TotalSeconds)
			{
				return;
			}

			if (!await KeepAsync(file, final: false))
			{
				return;
			}

			try
			{
				// Where the song is in this file, with its play too (as older versions of the app find it).
				if (await stopped.Play is { } playId)
				{
					var sound = new SoundFile(file.SoundId, file.Name, start, stop);
					await service.SetPlayRecordingAsync(playId, MediaLinks.SoundLink(sound, MaxRecordingLength));
				}

				notice(L.T("Recorded {0}: it's in Sound files and the playlog", stopped.SongName));
			}
			catch (Exception ex)
			{
				notice(L.T("The recording couldn't be kept. {0}", ex.Message));
			}
		}

		/// <summary>
		/// Keeps the file as it is now on this device, with the band's session (where it started and how long
		/// it is), and sends it to the server: at most every few minutes while it's recorded, always when it has
		/// ended (<paramref name="final"/>: it's finished first). False (and why, as a notice) when it couldn't be kept.
		/// </summary>
		private async Task<bool> KeepAsync(Session file, bool final)
		{
			// One keeping of a file at a time: it's registered with the session once.
			await file.Keeping.WaitAsync();
			try
			{
				return await KeepNowAsync(file, final);
			}
			finally
			{
				file.Keeping.Release();
			}
		}

		private async Task<bool> KeepNowAsync(Session file, bool final)
		{
			byte[] content;
			bool send;
			Guid groupId, songId;
			TimeSpan length;
			lock (file)
			{
				if (file.GroupId is not { } group || file.SongId is not { } song)
				{
					return false;
				}

				groupId = group;
				songId = song;
				if (final && !file.Finished)
				{
					file.Ogg.Finish();
					file.Finished = true;
				}

				content = file.Output.ToArray();
				length = TimeSpan.FromSeconds(file.Seconds(file.Samples));
				// A file that has ended is sent now; one still recorded now and then.
				send = final || file.Ended || DateTime.UtcNow - file.SentAt >= SendEvery;
				if (send)
				{
					file.SentAt = DateTime.UtcNow;
				}
			}

			try
			{
				await App.SoundStore!.SaveAsync(file.SoundId, new MemoryStream(content));
				file.RecordingId = await service.KeepSessionRecordingAsync(file.RecordingId, groupId,
					MediaLinks.SoundLink(new SoundFile(file.SoundId, file.Name), MaxRecordingLength), file.Started, length);
				if (send)
				{
					SoundSync.Upload(songId, file.SoundId);
				}

				return true;
			}
			catch (Exception ex)
			{
				notice(L.T("The recording couldn't be kept. {0}", ex.Message));
				return false;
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

				RecordingChanged?.Invoke();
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

					// It started with the first sound waiting, a little before now.
					long waited = 0;
					foreach (var early in waiting)
					{
						waited += early.Length;
					}

					session = NewSession(DateTime.Now - TimeSpan.FromSeconds((double)waited / 2 / sampleRate.Value));
					if (take is { Session: null } first)
					{
						first.Session = session;
						first.FirstSample = 0;
						session.Played(first.GroupId!.Value, first.SongId);
					}
					else if (playedBeforeFile is { } played)
					{
						session.Played(played.GroupId, played.SongId);
					}

					playedBeforeFile = null;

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

		/// <summary>A new file for the session, from now (or when its first sound was, <paramref name="startedAt"/>), with the sound input's rate.</summary>
		private Session NewSession(DateTime? startedAt = null)
		{
			var started = startedAt ?? DateTime.Now;
			var name = L.T("Session {0}", started.ToString("yyyy-MM-dd HH.mm", System.Globalization.CultureInfo.InvariantCulture)) + ".ogg";
			return new Session(started, name, sampleRate ?? 48000);
		}

		/// <summary>Ends a file (no more sound goes into it): kept as it ends and sent to the server, if a song was played in it; otherwise let go.</summary>
		private async Task FinishAsync(Session ended)
		{
			lock (ended)
			{
				ended.Ended = true;
				if (ended.SongId == null)
				{
					return;
				}
			}

			await KeepAsync(ended, final: true);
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
			// Whether it has ended: no more sound goes into it; and whether its end has been written.
			public bool Ended { get; set; }
			public bool Finished { get; set; }
			// Its record with the band's session, once it's kept (see KeepSessionRecordingAsync), and one keeping at a time.
			public Guid? RecordingId { get; set; }
			public System.Threading.SemaphoreSlim Keeping { get; } = new(1, 1);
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
