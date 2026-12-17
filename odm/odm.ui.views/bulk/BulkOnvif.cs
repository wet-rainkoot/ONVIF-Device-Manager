using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml;
using Onvif = onvif.services;

namespace odm.ui.bulk {

	/// <summary>
	/// Reading what a camera reports about itself: claimed profiles, services, event topics,
	/// and analytics configs. No UI, so unit-testable.
	/// </summary>
	public static class BulkOnvif {

		// --- profiles and services ---

		/// <summary>
		/// The ONVIF profiles a camera claims in its scopes ("onvif://www.onvif.org/Profile/T"),
		/// as letters: S, T, G, M… Profile S is the "Streaming" scope.
		/// </summary>
		public static string ClaimedProfiles(IEnumerable<string> scopes) {
			const string prefix = "onvif://www.onvif.org/profile/";
			var found = new List<string>();
			foreach (var s in scopes ?? Enumerable.Empty<string>()) {
				if (s == null || !s.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
				var name = s.Substring(prefix.Length).Trim('/');
				var letter = name.Equals("Streaming", StringComparison.OrdinalIgnoreCase) ? "S"
					: name.Length > 0 ? name.ToUpperInvariant() : null;
				if (letter != null && !found.Contains(letter)) found.Add(letter);
			}
			found.Sort(StringComparer.Ordinal);
			return string.Join(", ", found.ToArray());
		}

		/// <summary>"Media2 2.60" from a GetServices entry.</summary>
		public static string ServiceName(string ns, int major, int minor) {
			// Namespaces look like http://www.onvif.org/ver20/media/wsdl.
			var parts = (ns ?? string.Empty).TrimEnd('/').Split('/');
			string name = parts.Length >= 2 && parts[parts.Length - 1] == "wsdl" ? parts[parts.Length - 2] : (ns ?? "?");
			string ver = parts.Length >= 3 ? parts[parts.Length - 3] : string.Empty;
			if (name.Length > 0) name = char.ToUpperInvariant(name[0]) + name.Substring(1);
			if (name.Equals("Ptz", StringComparison.OrdinalIgnoreCase)) name = "PTZ";
			if (name.Equals("DeviceIO", StringComparison.OrdinalIgnoreCase)) name = "DeviceIO";
			if (name == "Media" && ver == "ver20") name = "Media2";
			return string.Format("{0} {1}.{2:00}", name, major, minor);
		}

		// --- event topics ---

		/// <summary>
		/// The event topics in a GetEventProperties topic set, as paths such as
		/// "VideoSource/MotionAlarm". A topic is an element marked wstop:topic="true".
		/// </summary>
		public static List<string> TopicPaths(IEnumerable<XmlElement> topicSet) {
			var paths = new List<string>();
			foreach (var root in topicSet ?? Enumerable.Empty<XmlElement>())
				CollectTopics(root, string.Empty, paths);
			return paths;
		}

		static void CollectTopics(XmlElement e, string parent, List<string> paths) {
			var path = parent.Length == 0 ? e.LocalName : parent + "/" + e.LocalName;
			foreach (XmlAttribute a in e.Attributes) {
				if (a.LocalName == "topic" && a.Value.Trim().Equals("true", StringComparison.OrdinalIgnoreCase)) {
					paths.Add(path);
					break;
				}
			}
			foreach (XmlNode child in e.ChildNodes) {
				var ce = child as XmlElement;
				// MessageDescription describes a topic's payload; it is not a sub-topic.
				if (ce != null && ce.LocalName != "MessageDescription")
					CollectTopics(ce, path, paths);
			}
		}

		public static bool IsMotionTopic(string path) {
			return path.IndexOf("Motion", StringComparison.OrdinalIgnoreCase) >= 0;
		}

		// --- analytics: motion ---

		public const string Sensitivity = "Sensitivity";

		/// <summary>A motion module or rule type, such as tt:CellMotionEngine or tt:CellMotionDetector.</summary>
		public static bool IsMotionType(XmlQualifiedName type) {
			return type != null && type.Name.IndexOf("Motion", StringComparison.OrdinalIgnoreCase) >= 0;
		}

		public static Onvif.ItemList.SimpleItem FindItem(Onvif.Config config, string name) {
			if (config == null || config.parameters == null || config.parameters.simpleItem == null) return null;
			return config.parameters.simpleItem.FirstOrDefault(i => i != null && string.Equals(i.name, name, StringComparison.OrdinalIgnoreCase));
		}

		public static bool DescribesItem(Onvif.ConfigDescription description, string name) {
			return description != null && description.parameters != null && description.parameters.simpleItemDescription != null
				&& description.parameters.simpleItemDescription.Any(i => i != null && string.Equals(i.name, name, StringComparison.OrdinalIgnoreCase));
		}

		/// <summary>The first motion config that has a sensitivity setting, or null.</summary>
		public static Onvif.Config MotionWithSensitivity(IEnumerable<Onvif.Config> configs) {
			return (configs ?? Enumerable.Empty<Onvif.Config>())
				.FirstOrDefault(c => c != null && IsMotionType(c.type) && FindItem(c, Sensitivity) != null);
		}

		/// <summary>Short type names, "CellMotionEngine, TamperEngine".</summary>
		public static string TypeNames(IEnumerable<Onvif.ConfigDescription> descriptions) {
			return string.Join(", ", (descriptions ?? Enumerable.Empty<Onvif.ConfigDescription>())
				.Where(d => d != null && d.name != null).Select(d => d.name.Name).Distinct().ToArray());
		}
	}
}
