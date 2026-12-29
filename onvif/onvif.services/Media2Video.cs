using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Xml.Linq;

namespace onvif.services {

	// --- Video encoder settings over Media2 ---------------------------------------------
	// Media1 (ver10/media) has no H.265. A camera set to H.265 either reports H264 there, or,
	// as Dahua-based cameras do, returns a VideoEncoderConfiguration holding little more than
	// its token: no encoding, resolution, quality or rate control. Deserialized, the missing
	// encoding turns into the enum's default, jpeg. The true settings are only in Media2's
	// tt:VideoEncoder2Configuration, read and written here with hand-built bodies like Osd.cs.

	public static class Media2Video {
		public const string Ns = OsdXml.Media2Ns;

		static readonly XNamespace tr2 = Ns;
		static readonly XNamespace tt = OsdXml.SchemaNs;

		// tt:VideoEncoder2Configuration and tt:VideoRateControl2 children, in schema order.
		static readonly string[] ConfigOrder = { "Name", "UseCount", "Encoding", "Resolution", "RateControl", "Multicast", "Quality" };
		static readonly string[] RateOrder = { "FrameRateLimit", "BitrateLimit" };
		static readonly string[] SizeOrder = { "Width", "Height" };

		// --- what to do with a Media1 record ---

		/// <summary>
		/// A record the camera left empty: Media1 always gives a resolution when it can describe
		/// the stream. Its encoding is then a deserialization default and must not be trusted.
		/// </summary>
		public static bool IsIncomplete(VideoEncoderConfiguration vec) {
			return vec != null && vec.resolution == null;
		}

		/// <summary>Copies the stream's settings into a Media1 record, keeping its identity.</summary>
		public static void Fill(VideoEncoderConfiguration target, VideoEncoderConfiguration source) {
			target.encoding = source.encoding;
			target.resolution = source.resolution;
			target.quality = source.quality;
			target.rateControl = source.rateControl;
			target.h264 = source.h264;
			target.h265 = source.h265;
			target.mpeg4 = source.mpeg4;
			if (string.IsNullOrEmpty(target.name)) target.name = source.name;
		}

		/// <summary>
		/// The size to show a profile's video at: the encoder's resolution, else the video
		/// source's area, else 1920x1080. For display only; never written to a camera.
		/// </summary>
		public static VideoResolution DisplaySize(Profile profile) {
			var vec = profile != null ? profile.videoEncoderConfiguration : null;
			if (vec != null && vec.resolution != null && vec.resolution.width > 0 && vec.resolution.height > 0)
				return vec.resolution;
			var bounds = profile != null && profile.videoSourceConfiguration != null ? profile.videoSourceConfiguration.bounds : null;
			if (bounds != null && bounds.width > 0 && bounds.height > 0)
				return new VideoResolution { width = bounds.width, height = bounds.height };
			return new VideoResolution { width = 1920, height = 1080 };
		}

		// --- requests ---

		public static XElement GetConfigurationsRequest(string configurationToken) {
			var e = new XElement(tr2 + "GetVideoEncoderConfigurations");
			if (!string.IsNullOrEmpty(configurationToken))
				e.Add(new XElement(tr2 + "ConfigurationToken", configurationToken));
			return e;
		}

		public static XElement GetProfilesRequest() {
			return new XElement(tr2 + "GetProfiles", new XElement(tr2 + "Type", "VideoEncoder"));
		}

		public static XElement GetOptionsRequest(string configurationToken) {
			var e = new XElement(tr2 + "GetVideoEncoderConfigurationOptions");
			if (!string.IsNullOrEmpty(configurationToken))
				e.Add(new XElement(tr2 + "ConfigurationToken", configurationToken));
			return e;
		}

		/// <summary>
		/// The camera's own element with the settings ODM edits changed, so multicast, constant
		/// bitrate and vendor extensions are sent back as they were.
		/// </summary>
		public static XElement SetConfigurationRequest(XElement current, VideoEncoderConfiguration config) {
			var e = new XElement(current);
			e.Name = tr2 + "Configuration";
			var before = ParseConfiguration(current);

			SetChild(e, "Encoding", EncodingName(config.encoding), ConfigOrder);
			// A codec profile (Main, High…) belongs to its codec: drop it when the codec changes.
			if (before.encoding != config.encoding)
				e.SetAttributeValue("Profile", null);

			if (config.resolution != null) {
				var size = Child(e, "Resolution") ?? Insert(e, new XElement(tt + "Resolution"), ConfigOrder);
				SetChild(size, "Width", Text(config.resolution.width), SizeOrder);
				SetChild(size, "Height", Text(config.resolution.height), SizeOrder);
			}
			if (config.rateControl != null) {
				var rate = Child(e, "RateControl") ?? Insert(e, new XElement(tt + "RateControl"), ConfigOrder);
				// Media2 frame rates may be fractional (29.97): leave one alone unless it changed.
				if (before.rateControl == null || before.rateControl.frameRateLimit != config.rateControl.frameRateLimit)
					SetChild(rate, "FrameRateLimit", Text(config.rateControl.frameRateLimit), RateOrder);
				SetChild(rate, "BitrateLimit", Text(config.rateControl.bitrateLimit), RateOrder);
			}
			SetChild(e, "Quality", config.quality.ToString(CultureInfo.InvariantCulture), ConfigOrder);
			int gov = GovLength(config);
			if (gov > 0)
				e.SetAttributeValue("GovLength", Text(gov));

			return new XElement(tr2 + "SetVideoEncoderConfiguration", e);
		}

		// --- replies ---

		/// <summary>The configuration elements of a GetVideoEncoderConfigurationsResponse.</summary>
		public static XElement[] ConfigurationElements(XElement response) {
			return Named(response, "Configurations").Where(c => !string.IsNullOrEmpty(Attr(c, "token"))).ToArray();
		}

		/// <summary>Each profile's video encoder in a Media2 GetProfilesResponse, by profile token.</summary>
		public static Dictionary<string, XElement> EncodersByProfile(XElement response) {
			var result = new Dictionary<string, XElement>();
			foreach (var profile in Named(response, "Profiles")) {
				var token = Attr(profile, "token");
				var configurations = Child(profile, "Configurations");
				var encoder = configurations != null ? Child(configurations, "VideoEncoder") : null;
				if (!string.IsNullOrEmpty(token) && encoder != null)
					result[token] = encoder;
			}
			return result;
		}

		public static VideoEncoderConfiguration ParseConfiguration(XElement e) {
			var config = new VideoEncoderConfiguration {
				token = Attr(e, "token"),
				name = Value(e, "Name"),
				useCount = Int(Value(e, "UseCount")) ?? 0,
				encoding = ParseEncoding(Value(e, "Encoding")),
				quality = Float(Value(e, "Quality")) ?? 0
			};
			var size = Child(e, "Resolution");
			int? width = size != null ? Int(Value(size, "Width")) : null, height = size != null ? Int(Value(size, "Height")) : null;
			if (width != null && height != null)
				config.resolution = new VideoResolution { width = width.Value, height = height.Value };
			var rate = Child(e, "RateControl");
			if (rate != null)
				config.rateControl = new VideoRateControl {
					frameRateLimit = Round(Float(Value(rate, "FrameRateLimit"))) ?? 0,
					bitrateLimit = Int(Value(rate, "BitrateLimit")) ?? 0,
					encodingInterval = 1	// Media2 has no encoding interval
				};
			int gov = Int(Attr(e, "GovLength")) ?? 0;
			var profile = Attr(e, "Profile");
			switch (config.encoding) {
				case VideoEncoding.h265:
					config.h265 = new H265Configuration { govLength = gov, h265Profile = profile == "Main10" ? H265Profile.main10 : H265Profile.main };
					break;
				case VideoEncoding.h264:
					config.h264 = new H264Configuration { govLength = gov, h264Profile = ParseH264Profile(profile) };
					break;
				case VideoEncoding.mpeg4:
					config.mpeg4 = new Mpeg4Configuration { govLength = gov };
					break;
			}
			return config;
		}

		/// <summary>
		/// Adds the encodings Media1's options leave out (always H.265, and on some cameras
		/// everything while they are set to H.265) from a Media2 options reply.
		/// </summary>
		public static void MergeOptions(VideoEncoderConfigurationOptions target, XElement response) {
			foreach (var group in Named(response, "Options").GroupBy(o => (Value(o, "Encoding") ?? string.Empty).ToUpperInvariant())) {
				var options = group.ToList();
				var sizes = options.SelectMany(o => Named(o, "ResolutionsAvailable"))
					.Select(r => new { w = Int(Value(r, "Width")), h = Int(Value(r, "Height")) })
					.Where(r => r.w != null && r.h != null).Distinct()
					.Select(r => new VideoResolution { width = r.w.Value, height = r.h.Value }).ToArray();
				var rates = Range(options.SelectMany(o => Numbers(Attr(o, "FrameRatesSupported"))));
				var gov = Range(options.SelectMany(o => Numbers(Attr(o, "GovLengthRange"))));
				var interval = new IntRange { min = 1, max = 1 };
				if (group.Key == "H265" && target.h265 == null)
					target.h265 = new H265Options { resolutionsAvailable = sizes, frameRateRange = rates, govLengthRange = gov, encodingIntervalRange = interval };
				else if (group.Key == "H264" && target.h264 == null)
					target.h264 = new H264Options { resolutionsAvailable = sizes, frameRateRange = rates, govLengthRange = gov, encodingIntervalRange = interval };
				else if (group.Key == "JPEG" && target.jpeg == null)
					target.jpeg = new JpegOptions { resolutionsAvailable = sizes, frameRateRange = rates, encodingIntervalRange = interval };
				if (target.qualityRange == null) {
					var q = Child(options[0], "QualityRange");
					var quality = q != null ? Range(new[] { Float(Value(q, "Min")), Float(Value(q, "Max")) }.Where(v => v != null).Select(v => v.Value)) : null;
					target.qualityRange = quality;
				}
			}
		}

		// --- helpers ---

		public static int GovLength(VideoEncoderConfiguration vec) {
			switch (vec.encoding) {
				case VideoEncoding.h264: return vec.h264 != null ? vec.h264.govLength : 0;
				case VideoEncoding.h265: return vec.h265 != null ? vec.h265.govLength : 0;
				case VideoEncoding.mpeg4: return vec.mpeg4 != null ? vec.mpeg4.govLength : 0;
				default: return 0;
			}
		}

		static VideoEncoding ParseEncoding(string s) {
			switch ((s ?? string.Empty).Trim().ToUpperInvariant()) {
				case "H265": return VideoEncoding.h265;
				case "JPEG": return VideoEncoding.jpeg;
				case "MPEG4":
				case "MPV4-ES": return VideoEncoding.mpeg4;
				default: return VideoEncoding.h264;
			}
		}

		static string EncodingName(VideoEncoding e) {
			switch (e) {
				case VideoEncoding.h265: return "H265";
				case VideoEncoding.jpeg: return "JPEG";
				case VideoEncoding.mpeg4: return "MPV4-ES";
				default: return "H264";
			}
		}

		static H264Profile ParseH264Profile(string s) {
			switch (s) {
				case "Baseline": return H264Profile.baseline;
				case "Extended": return H264Profile.extended;
				case "High": return H264Profile.high;
				default: return H264Profile.main;
			}
		}

		static IntRange Range(IEnumerable<float> values) {
			var list = values.ToList();
			if (list.Count == 0) return null;
			return new IntRange { min = (int)Math.Floor(list.Min()), max = (int)Math.Ceiling(list.Max()) };
		}

		static IEnumerable<float> Numbers(string list) {
			return (list ?? string.Empty).Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
				.Select(Float).Where(v => v != null).Select(v => v.Value);
		}

		static IEnumerable<XElement> Named(XElement parent, string localName) {
			return parent == null ? Enumerable.Empty<XElement>() : parent.Elements().Where(x => x.Name.LocalName == localName);
		}
		static XElement Child(XElement parent, string localName) { return Named(parent, localName).FirstOrDefault(); }
		static string Value(XElement parent, string localName) {
			var c = Child(parent, localName);
			return c != null ? c.Value.Trim() : null;
		}
		static string Attr(XElement e, string localName) {
			var a = e.Attributes().FirstOrDefault(x => !x.IsNamespaceDeclaration && x.Name.LocalName == localName);
			return a != null ? a.Value : null;
		}
		static string Text(int v) { return v.ToString(CultureInfo.InvariantCulture); }
		static int? Round(float? v) { return v != null ? (int)Math.Round(v.Value) : (int?)null; }
		static int? Int(string s) { return Round(Float(s)); }
		static float? Float(string s) {
			float v;
			return s != null && float.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out v) ? v : (float?)null;
		}

		/// <summary>Inserts child where the schema order puts it.</summary>
		static XElement Insert(XElement parent, XElement child, string[] order) {
			int rank = Array.IndexOf(order, child.Name.LocalName);
			var after = parent.Elements().LastOrDefault(x => {
				int r = Array.IndexOf(order, x.Name.LocalName);
				return r >= 0 && r < rank;
			});
			if (after != null) after.AddAfterSelf(child);
			else parent.AddFirst(child);
			return child;
		}

		static void SetChild(XElement parent, string localName, string value, string[] order) {
			var existing = Child(parent, localName);
			if (existing != null) existing.Value = value;
			else Insert(parent, new XElement(tt + localName, value), order);
		}
	}
}
