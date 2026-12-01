using System;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;

namespace Lyrious.UILib.Setlists
{
	/// <summary>
	/// The media player's state on this device, kept over the app's restarts (with the device: its sound files
	/// are the device's): whether it's on, the sound file each song plays (when it has several), and the speed
	/// and pitch the sound files play at.
	/// </summary>
	public static class MediaState
	{
		// The sound files picked, kept for this many songs at most (the latest picked).
		private const int MaxPicked = 500;

		/// <summary>Whether the media player is on (for every song): off unless it was turned on.</summary>
		public static bool On
		{
			get => App.Settings.Get(SettingKeys.MediaOn) == "true";
			set => App.Settings.Set(SettingKeys.MediaOn, value ? "true" : null);
		}

		/// <summary>The id of the sound file picked last for the song; null when none was.</summary>
		public static string? Picked(Guid songId)
			=> Read()[songId.ToString()] is JsonValue value && value.TryGetValue(out string? id) ? id : null;

		/// <summary>Keeps the sound file picked for the song.</summary>
		public static void Pick(Guid songId, string soundId)
		{
			var picked = Read();
			// The latest last: the oldest go first when there are too many.
			picked.Remove(songId.ToString());
			picked[songId.ToString()] = soundId;
			while (picked.Count > MaxPicked)
			{
				picked.Remove(picked.First().Key);
			}

			App.Settings.Set(SettingKeys.MediaPicked, picked.ToJsonString());
		}

		/// <summary>Keeps the speed and pitch the sound files play at now.</summary>
		public static void SaveTuning(ISoundStore sounds)
		{
			App.Settings.Set(SettingKeys.MediaSpeed, sounds.Speed == 1 ? null : sounds.Speed.ToString(CultureInfo.InvariantCulture));
			App.Settings.Set(SettingKeys.MediaPitch, sounds.Pitch == 0 ? null : sounds.Pitch.ToString(CultureInfo.InvariantCulture));
		}

		/// <summary>The speed and pitch kept, set on the sound files again (where they can be changed), e.g. when the app starts.</summary>
		public static void RestoreTuning(ISoundStore sounds)
		{
			if (sounds.CanChangeSpeed && double.TryParse(App.Settings.Get(SettingKeys.MediaSpeed), NumberStyles.Float, CultureInfo.InvariantCulture, out var speed))
			{
				sounds.Speed = Math.Clamp(speed, SoundTuning.MinSpeed, SoundTuning.MaxSpeed);
			}

			if (sounds.CanChangePitch && double.TryParse(App.Settings.Get(SettingKeys.MediaPitch), NumberStyles.Float, CultureInfo.InvariantCulture, out var pitch))
			{
				sounds.Pitch = Math.Clamp(pitch, SoundTuning.MinPitch, SoundTuning.MaxPitch);
			}
		}

		private static JsonObject Read()
		{
			try
			{
				return JsonNode.Parse(App.Settings.Get(SettingKeys.MediaPicked) ?? "{}") as JsonObject ?? [];
			}
			catch (System.Text.Json.JsonException)
			{
				return [];
			}
		}
	}
}
