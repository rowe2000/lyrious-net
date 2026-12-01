using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Lyrious.UILib.Setlists
{
	/// <summary>
	/// A part of an OGG (Opus) recording as a file of its own, e.g. one song of a session's recording to
	/// export: the sound is copied as it was recorded (not encoded again), so it's as good as the recording
	/// and quick to make even from a long one. It starts and ends at the very sample asked for.
	/// </summary>
	internal static class OggOpusCut
	{
		// Opus counts its samples at 48 kHz, whatever the sound was recorded at.
		private const int Rate = 48000;

		// Sound before the part that's decoded but not heard, so it starts cleanly (80 ms, as Opus advises).
		private const int Preroll = 3840;

		/// <summary>
		/// The part of <paramref name="source"/> from <paramref name="start"/> to <paramref name="stop"/>
		/// (seconds from its start; null: to its end) as an OGG file, its title tag <paramref name="title"/>.
		/// Fails when the source isn't an Opus OGG file.
		/// </summary>
		public static byte[] Cut(Stream source, double start, double? stop, string title)
		{
			using var packets = Packets(source).GetEnumerator();
			if (!packets.MoveNext() || !StartsWith(packets.Current, "OpusHead") || packets.Current.Length < 19)
			{
				throw new InvalidDataException("It isn't an Opus OGG file.");
			}

			var head = (byte[])packets.Current.Clone();
			int preSkip = BitConverter.ToUInt16(head, 10);
			// The tags: new ones are written (the title).
			if (!packets.MoveNext())
			{
				throw new InvalidDataException("The file has no sound.");
			}

			var first = (long)Math.Round(Math.Max(0, start) * Rate) + preSkip;
			var last = stop is { } end ? (long)Math.Round(end * Rate) + preSkip : long.MaxValue;

			// The sound's packets in the part, from a little before it (see Preroll), with how many samples each has.
			var kept = new List<byte[]>();
			long decoded = 0, keptFrom = -1, keptSamples = 0;
			while (packets.MoveNext())
			{
				var packet = packets.Current;
				var samples = SamplesIn(packet);
				if (decoded + samples > first - Preroll && decoded < last)
				{
					if (keptFrom < 0)
					{
						keptFrom = decoded;
					}

					kept.Add(packet);
					keptSamples += samples;
				}

				decoded += samples;
				if (decoded >= last)
				{
					break;
				}
			}

			if (kept.Count == 0)
			{
				throw new InvalidDataException("That part isn't in the recording.");
			}

			// Skipped when played: what comes before the part (the preroll, or the original's own skip).
			var newSkip = (int)Math.Clamp(first - keptFrom, 0, ushort.MaxValue);
			BitConverter.GetBytes((ushort)newSkip).CopyTo(head, 10);
			// The part's end, exactly: the last page says where the sound stops.
			var endGranule = Math.Min(keptSamples, last == long.MaxValue ? long.MaxValue : newSkip + (last - first));

			using var output = new MemoryStream();
			var writer = new PageWriter(output);
			writer.Write([head], 0, beginning: true);
			writer.Write([Tags(title)], 0);
			var page = new List<byte[]>();
			long granule = 0;
			var lacing = 0;
			for (var i = 0; i < kept.Count; i++)
			{
				page.Add(kept[i]);
				granule += SamplesIn(kept[i]);
				lacing += kept[i].Length / 255 + 1;
				var isLast = i == kept.Count - 1;
				// About a second a page, as recordings are written, and no more than a page can hold (255 lacing values).
				if (isLast || page.Count >= 50 || i + 1 < kept.Count && lacing + kept[i + 1].Length / 255 + 1 > 255)
				{
					writer.Write(page, isLast ? endGranule : granule, end: isLast);
					page.Clear();
					lacing = 0;
				}
			}

			return output.ToArray();
		}

		/// <summary>The tags packet: who made it and the title.</summary>
		private static byte[] Tags(string title)
		{
			using var tags = new MemoryStream();
			void Text(string text)
			{
				var bytes = Encoding.UTF8.GetBytes(text);
				tags.Write(BitConverter.GetBytes(bytes.Length));
				tags.Write(bytes);
			}

			tags.Write(Encoding.ASCII.GetBytes("OpusTags"));
			Text("Lyrious");
			tags.Write(BitConverter.GetBytes(1));
			Text("TITLE=" + title);
			return tags.ToArray();
		}

		/// <summary>How many samples (at 48 kHz) an Opus packet holds, from its first bytes.</summary>
		private static int SamplesIn(byte[] packet)
		{
			if (packet.Length == 0)
			{
				return 0;
			}

			var config = packet[0] >> 3;
			// Each frame's length in 48 kHz samples: SILK 10/20/40/60 ms, hybrid 10/20 ms, CELT 2.5/5/10/20 ms.
			var frame = config < 12 ? new[] { 480, 960, 1920, 2880 }[config & 3]
				: config < 16 ? new[] { 480, 960 }[config & 1]
				: new[] { 120, 240, 480, 960 }[config & 3];
			var frames = (packet[0] & 3) switch
			{
				0 => 1,
				1 or 2 => 2,
				_ => packet.Length > 1 ? packet[1] & 0x3F : 0,
			};
			return frame * frames;
		}

		private static bool StartsWith(byte[] packet, string magic)
			=> packet.Length >= magic.Length && Encoding.ASCII.GetString(packet, 0, magic.Length) == magic;

		/// <summary>The packets of the file's (first) stream, in order, put together from its pages.</summary>
		private static IEnumerable<byte[]> Packets(Stream source)
		{
			var header = new byte[27];
			var partial = new MemoryStream();
			int? serial = null;
			while (ReadFully(source, header, 27))
			{
				if (header[0] != 'O' || header[1] != 'g' || header[2] != 'g' || header[3] != 'S')
				{
					throw new InvalidDataException("It isn't an OGG file.");
				}

				var segments = new byte[header[26]];
				if (!ReadFully(source, segments, segments.Length))
				{
					yield break;
				}

				var size = 0;
				foreach (var segment in segments)
				{
					size += segment;
				}

				var body = new byte[size];
				if (!ReadFully(source, body, size))
				{
					// Cut short (a recording still being made): what's whole so far.
					yield break;
				}

				var pageSerial = BitConverter.ToInt32(header, 14);
				serial ??= pageSerial;
				if (pageSerial != serial)
				{
					continue;
				}

				var at = 0;
				foreach (var segment in segments)
				{
					partial.Write(body, at, segment);
					at += segment;
					// A segment shorter than 255 ends its packet.
					if (segment < 255)
					{
						yield return partial.ToArray();
						partial.SetLength(0);
					}
				}
			}
		}

		private static bool ReadFully(Stream source, byte[] buffer, int count)
		{
			var read = 0;
			while (read < count)
			{
				var n = source.Read(buffer, read, count - read);
				if (n <= 0)
				{
					return false;
				}

				read += n;
			}

			return true;
		}

		/// <summary>Writes OGG pages of one stream: the packets given, the page's position, its checksum.</summary>
		private sealed class PageWriter(Stream output)
		{
			private static readonly uint[] Crc = MakeCrc();
			private readonly int serial = Random.Shared.Next();
			private int sequence;

			public void Write(IReadOnlyList<byte[]> packets, long granule, bool beginning = false, bool end = false)
			{
				var lacing = new List<byte>();
				var body = new MemoryStream();
				foreach (var packet in packets)
				{
					var left = packet.Length;
					while (left >= 255)
					{
						lacing.Add(255);
						left -= 255;
					}

					lacing.Add((byte)left);
					body.Write(packet);
				}

				var page = new byte[27 + lacing.Count + body.Length];
				Encoding.ASCII.GetBytes("OggS").CopyTo(page, 0);
				page[5] = (byte)((beginning ? 2 : 0) | (end ? 4 : 0));
				BitConverter.GetBytes(granule).CopyTo(page, 6);
				BitConverter.GetBytes(serial).CopyTo(page, 14);
				BitConverter.GetBytes(sequence++).CopyTo(page, 18);
				page[26] = (byte)lacing.Count;
				lacing.CopyTo(page, 27);
				body.ToArray().CopyTo(page, 27 + lacing.Count);
				uint crc = 0;
				foreach (var b in page)
				{
					crc = (crc << 8) ^ Crc[((crc >> 24) & 0xFF) ^ b];
				}

				BitConverter.GetBytes(crc).CopyTo(page, 22);
				output.Write(page);
			}

			private static uint[] MakeCrc()
			{
				var table = new uint[256];
				for (uint i = 0; i < 256; i++)
				{
					var r = i << 24;
					for (var bit = 0; bit < 8; bit++)
					{
						r = (r & 0x80000000) != 0 ? (r << 1) ^ 0x04C11DB7 : r << 1;
					}

					table[i] = r;
				}

				return table;
			}
		}
	}
}
