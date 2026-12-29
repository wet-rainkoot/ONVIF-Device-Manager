using System;
using System.Collections.Generic;
using System.Linq;
using System.Reactive.Disposables;
using System.Windows;
using System.Windows.Controls;
using Onvif = onvif.services;

namespace odm.ui.bulk {

	/// <summary>
	/// Video streaming page: one stream (profile) of each camera; sets resolution, frame rate,
	/// bitrate, GOP length and quality on many cameras. Like the single-camera page, the
	/// encoding is kept and values are limited to what each camera offers.
	/// </summary>
	public sealed class VideoStreamingCategory : BulkCategory {

		public sealed class Row : BulkRow {
			public Row(BulkCamera camera) : base(camera) { }
			public string Profile { get; internal set; }
			public string Encoding { get; internal set; }
			public string Resolution { get; internal set; }
			public string FrameRate { get; internal set; }
			public string Bitrate { get; internal set; }
			public string Gov { get; internal set; }
			public string Quality { get; internal set; }
		}

		/// <summary>The encoder limits for one encoding.</summary>
		sealed class Limits {
			public Onvif.VideoResolution[] Resolutions;
			public Onvif.IntRange FrameRate;
			public Onvif.IntRange Gov;
		}

		ComboBox stream;
		TextBox resolution, frameRate, bitrate, gov, quality;
		int profileIndex;

		// Validated by PrepareApply, used by Apply.
		int? newWidth, newHeight, newFrameRate, newBitrate, newGov, newQuality;

		public override string Title { get { return "Video streaming"; } }
		public override string Hint {
			get {
				return "The encoder settings of one stream on each camera. Choose the stream below; most cameras " +
					"list the main stream first and the sub stream second.";
			}
		}

		public override BulkRow CreateRow(BulkCamera camera) { return new Row(camera); }

		public override IEnumerable<BulkColumn> Columns {
			get {
				return new[] {
					new BulkColumn("Profile", "Profile", 110),
					new BulkColumn("Encoding", "Encoding", 70),
					new BulkColumn("Resolution", "Resolution", 90),
					new BulkColumn("Frame rate", "FrameRate", 75),
					new BulkColumn("Bitrate kbps", "Bitrate", 85),
					new BulkColumn("GOP", "Gov", 50),
					new BulkColumn("Quality", "Quality", 60)
				};
			}
		}

		static string EncodingName(Onvif.VideoEncoding e) {
			switch (e) {
				case Onvif.VideoEncoding.jpeg: return "JPEG";
				case Onvif.VideoEncoding.mpeg4: return "MPEG4";
				case Onvif.VideoEncoding.h265: return "H.265";
				default: return "H.264";
			}
		}

		/// <summary>
		/// The chosen profile with its encoder's true settings. Media1 can call an H.265 stream
		/// H264, so Media2's record is used where it says H.265.
		/// </summary>
		IDisposable ReadProfile(BulkRow row, Action<Onvif.Profile> next, Action<Exception> fail) {
			var s = row.Camera.Session;
			var chain = new SerialDisposable();
			chain.Disposable = Bulk.Call(s.GetProfiles(), profiles => {
				var profile = PickProfile(profiles);
				var vec = profile.videoEncoderConfiguration;
				if (vec.encoding == Onvif.VideoEncoding.h265 && vec.resolution != null) {
					next(profile);
					return;
				}
				chain.Disposable = Bulk.Call(s.GetVideoEncoderConfigurationsMedia2(), encoders => {
					var media2 = (encoders ?? new Onvif.VideoEncoderConfiguration[0]).FirstOrDefault(e => e != null && e.token == vec.token);
					if (media2 != null && media2.encoding == Onvif.VideoEncoding.h265)
						Onvif.Media2Video.Fill(vec, media2);
					if (vec.resolution == null)
						fail(new Exception("The camera didn't report this stream's settings"));
					else
						next(profile);
				}, fail);
			}, fail);
			return chain;
		}

		Onvif.Profile PickProfile(Onvif.Profile[] profiles) {
			if (profiles == null || profiles.Length <= profileIndex)
				throw new Exception(string.Format("This camera has no profile {0}", profileIndex + 1));
			var profile = profiles[profileIndex];
			if (profile.videoEncoderConfiguration == null)
				throw new Exception(string.Format("Profile {0} has no video encoder", profile.name));
			return profile;
		}

		public override IDisposable Load(BulkRow r, Action<Exception> done) {
			var row = (Row)r;
			return ReadProfile(row, profile => {
				var vec = profile.videoEncoderConfiguration;
				row.Profile = profile.name;
				row.Encoding = EncodingName(vec.encoding);
				row.Resolution = vec.resolution != null ? vec.resolution.width + "x" + vec.resolution.height : string.Empty;
				row.FrameRate = vec.rateControl != null ? vec.rateControl.frameRateLimit.ToString() : string.Empty;
				row.Bitrate = vec.rateControl != null ? vec.rateControl.bitrateLimit.ToString() : string.Empty;
				var g = Onvif.Media2Video.GovLength(vec);
				row.Gov = g > 0 ? g.ToString() : string.Empty;
				row.Quality = BulkInput.Format(vec.quality);
				foreach (var p in new[] { "Profile", "Encoding", "Resolution", "FrameRate", "Bitrate", "Gov", "Quality" })
					row.Changed(p);
				done(null);
			}, done);
		}

		public override FrameworkElement CreateEditor() {
			stream = new ComboBox { Width = 260 };
			stream.Items.Add("Profile 1 (usually the main stream)");
			stream.Items.Add("Profile 2 (usually the sub stream)");
			stream.Items.Add("Profile 3");
			stream.SelectedIndex = 0;
			stream.SelectionChanged += (s, e) => {
				profileIndex = Math.Max(0, stream.SelectedIndex);
				RequestReload();
			};
			resolution = BulkForm.Text(90, "Width x height, such as 1920x1080");
			frameRate = BulkForm.Text(60);
			bitrate = BulkForm.Text(80);
			gov = BulkForm.Text(60, "Frames between key frames");
			quality = BulkForm.Text(60);
			return new BulkForm()
				.Row("Stream", stream)
				.Row("Set", BulkForm.Horizontal(
					new TextBlock { Text = "Resolution" }, resolution,
					new TextBlock { Text = "Frame rate" }, frameRate,
					new TextBlock { Text = "Bitrate kbps" }, bitrate,
					new TextBlock { Text = "GOP" }, gov,
					new TextBlock { Text = "Quality" }, quality))
				.Note("Empty fields keep each camera's value. The encoding is not changed. A frame rate, GOP or " +
					"quality outside a camera's range is limited to that range; a resolution the camera doesn't " +
					"offer is an error for that camera.")
				.Build();
		}

		public override string PrepareApply(IList<BulkRow> targets) {
			newWidth = newHeight = null;
			var res = (resolution.Text ?? string.Empty).Trim().ToLowerInvariant().Replace(" ", "").Replace("×", "x");
			if (res.Length > 0) {
				var parts = res.Split('x');
				int w, h;
				if (parts.Length != 2 || !int.TryParse(parts[0], out w) || !int.TryParse(parts[1], out h) || w <= 0 || h <= 0)
					return "Write the resolution as width x height, such as 1920x1080.";
				newWidth = w;
				newHeight = h;
			}
			var problem = BulkInput.OptionalInt(frameRate, "Frame rate", 1, 240, out newFrameRate)
				?? BulkInput.OptionalInt(bitrate, "Bitrate", 16, 1000000, out newBitrate)
				?? BulkInput.OptionalInt(gov, "GOP", 1, 1000, out newGov)
				?? BulkInput.OptionalInt(quality, "Quality", 0, 100, out newQuality);
			if (problem != null) return problem;
			if (newWidth == null && newFrameRate == null && newBitrate == null && newGov == null && newQuality == null)
				return "Nothing to change. Fill in at least one value.";
			return null;
		}

		public override string Describe() {
			var parts = new List<string>();
			if (newWidth != null) parts.Add(string.Format("resolution {0}x{1}", newWidth, newHeight));
			if (newFrameRate != null) parts.Add(string.Format("frame rate {0}", newFrameRate));
			if (newBitrate != null) parts.Add(string.Format("bitrate {0} kbps", newBitrate));
			if (newGov != null) parts.Add(string.Format("GOP {0}", newGov));
			if (newQuality != null) parts.Add(string.Format("quality {0}", newQuality));
			return string.Format("set {0} on profile {1}", string.Join(", ", parts.ToArray()), profileIndex + 1);
		}

		static Limits LimitsFor(Onvif.VideoEncoderConfigurationOptions options, Onvif.VideoEncoding encoding) {
			if (options == null) return null;
			switch (encoding) {
				case Onvif.VideoEncoding.jpeg:
					return options.jpeg == null ? null : new Limits { Resolutions = options.jpeg.resolutionsAvailable, FrameRate = options.jpeg.frameRateRange };
				case Onvif.VideoEncoding.mpeg4:
					return options.mpeg4 == null ? null : new Limits { Resolutions = options.mpeg4.resolutionsAvailable, FrameRate = options.mpeg4.frameRateRange, Gov = options.mpeg4.govLengthRange };
				case Onvif.VideoEncoding.h265:
					return options.h265 == null ? null : new Limits { Resolutions = options.h265.resolutionsAvailable, FrameRate = options.h265.frameRateRange, Gov = options.h265.govLengthRange };
				case Onvif.VideoEncoding.h264:
				default:
					return options.h264 == null ? null : new Limits { Resolutions = options.h264.resolutionsAvailable, FrameRate = options.h264.frameRateRange, Gov = options.h264.govLengthRange };
			}
		}

		static int Clamp(int value, Onvif.IntRange range, string what, List<string> notes) {
			if (range == null || range.max < range.min) return value;
			var clamped = Math.Min(range.max, Math.Max(range.min, value));
			if (clamped != value)
				notes.Add(string.Format("{0} limited to {1}", what, clamped));
			return clamped;
		}

		public override IDisposable Apply(BulkRow r, Action<string, Exception> done) {
			var row = (Row)r;
			var s = row.Camera.Session;
			var chain = new SerialDisposable();
			Action<Exception> fail = err => done(null, err);
			chain.Disposable = ReadProfile(row, profile => {
				var vec = profile.videoEncoderConfiguration;
				// As the single-camera page does: options for the configuration, no profile token.
				chain.Disposable = Bulk.Call(s.GetVideoEncoderConfigurationOptions(vec.token, null), options => {
					var notes = new List<string>();
					var limits = LimitsFor(options, vec.encoding);
					if (newWidth != null) {
						var offered = limits != null && limits.Resolutions != null ? limits.Resolutions : new Onvif.VideoResolution[0];
						if (offered.Length > 0 && !offered.Any(x => x != null && x.width == newWidth && x.height == newHeight)) {
							fail(new Exception(string.Format("{0}x{1} isn't offered for {2}. It offers {3}.", newWidth, newHeight,
								EncodingName(vec.encoding), string.Join(", ", offered.Where(x => x != null).Select(x => x.width + "x" + x.height).ToArray()))));
							return;
						}
						vec.resolution = new Onvif.VideoResolution { width = newWidth.Value, height = newHeight.Value };
					}
					if (newFrameRate != null || newBitrate != null) {
						if (vec.rateControl == null)
							vec.rateControl = new Onvif.VideoRateControl { encodingInterval = 1 };
						if (newFrameRate != null)
							vec.rateControl.frameRateLimit = Clamp(newFrameRate.Value, limits != null ? limits.FrameRate : null, "frame rate", notes);
						if (newBitrate != null)
							vec.rateControl.bitrateLimit = newBitrate.Value;
					}
					if (newGov != null) {
						var g = Clamp(newGov.Value, limits != null ? limits.Gov : null, "GOP", notes);
						switch (vec.encoding) {
							case Onvif.VideoEncoding.h264:
								if (vec.h264 == null) vec.h264 = new Onvif.H264Configuration();
								vec.h264.govLength = g;
								break;
							case Onvif.VideoEncoding.mpeg4:
								if (vec.mpeg4 == null) vec.mpeg4 = new Onvif.Mpeg4Configuration();
								vec.mpeg4.govLength = g;
								break;
							case Onvif.VideoEncoding.h265:
								if (vec.h265 == null) vec.h265 = new Onvif.H265Configuration();
								vec.h265.govLength = g;
								break;
							default:
								notes.Add("GOP doesn't apply to " + EncodingName(vec.encoding));
								break;
						}
					}
					if (newQuality != null)
						vec.quality = Clamp(newQuality.Value, options != null ? options.qualityRange : null, "quality", notes);
					chain.Disposable = Bulk.Call(s.SetVideoEncoderConfiguration(vec, true), _ => {
						done(notes.Count > 0 ? "Applied (" + string.Join("; ", notes.ToArray()) + ")" : null, null);
					}, fail);
				}, fail);
			}, fail);
			return chain;
		}
	}
}
