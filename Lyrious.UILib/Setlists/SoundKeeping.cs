using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Platform.Storage;

namespace Lyrious.UILib.Setlists
{
	/// <summary>
	/// Keeps each sound once on this device. Every sound file here has a fingerprint of its data (its
	/// hash, whatever its name), kept with its size. A file added with the same data as files already
	/// here isn't kept again: one of them is used, every song of the member's bands that links any of
	/// them links that one instead (once per song, with its start and stop), and the others are deleted.
	/// </summary>
	internal static class SoundKeeping
	{
		// "<id> <size> <hash>" per line: the fingerprints of the sound files on this device.
		private const string HashesKey = "sound-hashes";

		// One fingerprinting at a time (the files can be large).
		private static readonly SemaphoreSlim Hashing = new(1, 1);

		/// <summary>
		/// A sound file added: the file its song links to (its own name, the id of the one kept), and the ids
		/// of the other files on this device that had the same sound (to replace, see
		/// <see cref="ReplaceSameAsync"/>); whether it was too big to keep.
		/// </summary>
		public sealed record Kept(SoundFile? Sound, IReadOnlyCollection<string> SameIds, bool TooBig);

		/// <summary>
		/// Keeps the file on this device, unless files with the same data are there already: then the first
		/// of them is used (under its id, with the new file's name). Too big a file isn't kept.
		/// </summary>
		public static async Task<Kept> KeepAsync(ISoundStore sounds, IStorageFile file)
		{
			using var data = new MemoryStream();
			await using (var content = await file.OpenReadAsync())
			{
				if (content.CanSeek && content.Length > MediaLinks.MaxSoundSize)
				{
					return new Kept(null, [], TooBig: true);
				}

				await content.CopyToAsync(data);
			}

			if (data.Length > MediaLinks.MaxSoundSize)
			{
				return new Kept(null, [], TooBig: true);
			}

			var hash = Convert.ToHexString(SHA256.HashData(data.GetBuffer().AsSpan(0, (int)data.Length)));
			var same = (await HashesAsync(sounds))
				.Where(entry => entry.Value.Hash == hash && entry.Value.Size == data.Length)
				.Select(entry => entry.Key)
				.OrderBy(id => id, StringComparer.Ordinal)
				.ToList();
			if (same.Count > 0)
			{
				return new Kept(new SoundFile(same[0], file.Name), same.Skip(1).ToList(), false);
			}

			var sound = new SoundFile(MediaLinks.NewSoundId(file.Name), file.Name);
			data.Position = 0;
			await sounds.SaveAsync(sound.Id, data);
			Remember(sound.Id, data.Length, hash);
			return new Kept(sound, [], false);
		}

		/// <summary>
		/// The song's media link field with the sound linked once: its links to the same sound (the kept
		/// file or one with the same data) become one link to the kept file, where the first was, with its
		/// start and stop and the new name; without any, the sound is added after the other links. Null with
		/// the reason when there's no room for it.
		/// </summary>
		public static string? Linked(string? mediaLink, SoundFile sound, IReadOnlyCollection<string> sameIds, int maxLength, out string? problem)
		{
			problem = null;
			return Relinked(mediaLink, sound, sameIds, maxLength)
				?? MediaLinks.With(mediaLink, MediaLinks.SoundLink(sound, maxLength), maxLength, out problem);
		}

		/// <summary>
		/// After a file was added: the songs of the member's bands (other than <paramref name="exceptSongId"/>)
		/// that link a file with the same sound link the kept one instead, and the files with the same sound
		/// are deleted from this device. What can't be changed is left as it is. Returns how many files were
		/// replaced (deleted).
		/// </summary>
		public static async Task<int> ReplaceSameAsync(ISoundStore sounds, Kept kept, Guid exceptSongId, int maxLength)
		{
			if (kept.Sound is not { } sound || kept.SameIds.Count == 0)
			{
				return 0;
			}

			var service = App.SetlistService;
			try
			{
				foreach (var group in await service.GetGroupsAsync())
				{
					foreach (var song in await service.GetSongbookSongsAsync(group.Id))
					{
						if (song.Id != exceptSongId && Relinked(song.MediaLink, sound, kept.SameIds, maxLength) is { } field && field != song.MediaLink)
						{
							var saved = await service.UpdateSongAsync(song with { MediaLink = field });
							SoundSync.Upload(saved.Id, sound.Id);
						}
					}
				}
			}
			catch (Exception ex)
			{
				// The other copies stay then, so no song loses its sound.
				System.Diagnostics.Debug.WriteLine($"Couldn't link the songs to the kept sound file: {ex.Message}");
				return 0;
			}

			var replaced = 0;
			foreach (var id in kept.SameIds)
			{
				try
				{
					await sounds.DeleteAsync(id);
					Forget(id);
					replaced++;
				}
				catch (Exception ex)
				{
					System.Diagnostics.Debug.WriteLine($"Couldn't delete the copy {id}: {ex.Message}");
				}
			}

			return replaced;
		}

		/// <summary>Fingerprints the sound files on this device that haven't one yet (or have changed since), e.g. after logging in.</summary>
		public static async Task FillHashesAsync(ISoundStore sounds)
		{
			try
			{
				await HashesAsync(sounds);
			}
			catch (Exception ex)
			{
				System.Diagnostics.Debug.WriteLine($"Couldn't fingerprint the sound files: {ex.Message}");
			}
		}

		/// <summary>
		/// The media link field with its links to any of the files (the kept one or those with the same
		/// sound) made one link to the kept file; null when it links none of them.
		/// </summary>
		private static string? Relinked(string? mediaLink, SoundFile sound, IReadOnlyCollection<string> sameIds, int maxLength)
		{
			var links = MediaLinks.Split(mediaLink).ToList();
			var first = links.FindIndex(link => IsSame(link, sound, sameIds));
			if (first < 0)
			{
				return null;
			}

			var was = MediaLinks.SoundOf(links[first])!;
			var result = new List<string>();
			for (var i = 0; i < links.Count; i++)
			{
				if (i == first)
				{
					// The kept file, with the new name, where the song starts and stops in it as before.
					result.Add(MediaLinks.SoundLink(sound with { Start = was.Start, Stop = was.Stop }, maxLength));
				}
				else if (!IsSame(links[i], sound, sameIds))
				{
					result.Add(links[i]);
				}
			}

			return MediaLinks.Join(result);
		}

		private static bool IsSame(string link, SoundFile sound, IReadOnlyCollection<string> sameIds)
			=> MediaLinks.SoundOf(link) is { } linked && (linked.Id == sound.Id || sameIds.Contains(linked.Id));

		/// <summary>
		/// The fingerprints of the sound files on this device, by id: those missing (or of a file whose size
		/// changed, e.g. a session's recording that grew) made now; those of files gone forgotten.
		/// </summary>
		private static async Task<Dictionary<string, (long Size, string Hash)>> HashesAsync(ISoundStore sounds)
		{
			await Hashing.WaitAsync();
			try
			{
				var known = Load();
				var stored = await sounds.ListAsync();
				var result = new Dictionary<string, (long Size, string Hash)>();
				var changed = false;
				foreach (var sound in stored)
				{
					if (known.TryGetValue(sound.Id, out var entry) && entry.Size == sound.Size)
					{
						result[sound.Id] = entry;
						continue;
					}

					try
					{
						await using var content = await sounds.OpenAsync(sound.Id);
						if (content != null)
						{
							result[sound.Id] = (sound.Size, Convert.ToHexString(await SHA256.HashDataAsync(content)));
							changed = true;
						}
					}
					catch (Exception ex)
					{
						// One that can't be read gets no fingerprint (tried again next time).
						System.Diagnostics.Debug.WriteLine($"Couldn't read the sound file {sound.Id}: {ex.Message}");
					}
				}

				if (changed || result.Count != known.Count)
				{
					Save(result);
				}

				return result;
			}
			finally
			{
				Hashing.Release();
			}
		}

		private static void Remember(string id, long size, string hash)
		{
			lock (HashesKey)
			{
				var known = Load();
				known[id] = (size, hash);
				Save(known);
			}
		}

		private static void Forget(string id)
		{
			lock (HashesKey)
			{
				var known = Load();
				if (known.Remove(id))
				{
					Save(known);
				}
			}
		}

		private static Dictionary<string, (long Size, string Hash)> Load()
		{
			var known = new Dictionary<string, (long Size, string Hash)>();
			foreach (var line in (App.Settings.Get(HashesKey) ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
			{
				var parts = line.Split(' ');
				if (parts.Length == 3 && long.TryParse(parts[1], out var size))
				{
					known[parts[0]] = (size, parts[2]);
				}
			}

			return known;
		}

		private static void Save(Dictionary<string, (long Size, string Hash)> known)
			=> App.Settings.Set(HashesKey, known.Count == 0 ? null : string.Join("\n", known.Select(entry => $"{entry.Key} {entry.Value.Size} {entry.Value.Hash}")));
	}
}
