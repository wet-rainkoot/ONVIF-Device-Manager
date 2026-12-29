using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Onvif = onvif.services;

namespace odm.ui.bulk {

	/// <summary>What a camera allows for its overlays, and where they go. No UI, so unit-testable.</summary>
	public static class OsdRules {
		public const string Custom = "Custom";
		public static readonly string[] Corners = { "UpperLeft", "UpperRight", "LowerLeft", "LowerRight" };
		public static readonly string[] CornerLabels = { "Upper left", "Upper right", "Lower left", "Lower right" };

		/// <summary>
		/// Coordinates standing in for a corner on cameras that only take custom positions. The
		/// right-hand ones start inside the edge to leave room for the text; how much it needs
		/// depends on the camera's font, so they are approximate.
		/// </summary>
		public static void CornerCoordinates(string corner, out double x, out double y) {
			x = corner.EndsWith("Left", StringComparison.OrdinalIgnoreCase) ? -0.95 : 0.45;
			y = corner.StartsWith("Upper", StringComparison.OrdinalIgnoreCase) ? 0.92 : -0.85;
		}

		/// <summary>Moves an overlay to a corner the way the camera takes it. Returns why it can't, or null.</summary>
		public static string PlaceAt(Onvif.OsdConfig osd, string corner, Onvif.OsdOptions options) {
			var offered = options != null ? options.Positions : new string[0];
			if (offered.Length == 0 || Has(offered, corner)) {
				osd.Position = corner;
				osd.X = osd.Y = null;
				return null;
			}
			if (!Has(offered, Custom))
				return string.Format("{0} isn't offered (the camera offers {1})", Label(corner), string.Join(", ", offered.Select(Label).ToArray()));
			double x, y;
			CornerCoordinates(corner, out x, out y);
			osd.Position = Custom;
			osd.X = x;
			osd.Y = y;
			return null;
		}

		/// <summary>Why the camera can't show this kind of text, or null.</summary>
		public static string CheckTextType(string textType, Onvif.OsdOptions options) {
			if (options == null || options.TextTypes.Length == 0 || Has(options.TextTypes, textType)) return null;
			return string.Format("{0} overlays aren't offered (the camera offers {1})", textType, string.Join(", ", options.TextTypes));
		}

		/// <summary>Whether the camera takes another overlay of this kind.</summary>
		public static bool RoomFor(string textType, IList<Onvif.OsdConfig> current, Onvif.OsdOptions options) {
			if (options == null) return true;
			if (options.MaxTotal != null && current.Count >= options.MaxTotal.Value) return false;
			int? max = textType == "Plain" ? options.MaxPlainText : textType == "Date" ? options.MaxDate
				: textType == "Time" ? options.MaxTime : options.MaxDateAndTime;
			return max == null || current.Count(o => o.IsText && string.Equals(o.TextType, textType, StringComparison.OrdinalIgnoreCase)) < max.Value;
		}

		public static string Label(string position) {
			int i = System.Array.FindIndex(Corners, c => string.Equals(c, position, StringComparison.OrdinalIgnoreCase));
			return i >= 0 ? CornerLabels[i] : position ?? string.Empty;
		}

		/// <summary>"Upper left", or "Custom (-0.95, 0.92)".</summary>
		public static string DescribePosition(Onvif.OsdConfig osd) {
			if (!string.Equals(osd.Position, Custom, StringComparison.OrdinalIgnoreCase) || osd.X == null || osd.Y == null)
				return Label(osd.Position);
			return string.Format(CultureInfo.CurrentCulture, "Custom ({0:0.##}, {1:0.##})", osd.X, osd.Y);
		}

		/// <summary>"DateAndTime (yyyy-MM-dd HH:mm:ss)".</summary>
		public static string DescribeDate(Onvif.OsdConfig osd) {
			var formats = Bulk.JoinNonEmpty(" ", new[] { osd.DateFormat, osd.TimeFormat });
			var kind = osd.TextType == "DateAndTime" ? "Date and time" : osd.TextType;
			return formats.Length > 0 ? string.Format("{0} ({1})", kind, formats) : kind;
		}

		static bool Has(string[] list, string value) { return list.Contains(value, StringComparer.OrdinalIgnoreCase); }
	}
}
