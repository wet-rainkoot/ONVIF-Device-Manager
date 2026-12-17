using System;
using System.Linq;
using System.Xml;
using onvif.services;
using utils;

namespace odm.ui.views {

	/// <summary>The standard ONVIF motion event topics, and the data item that says whether there is motion.</summary>
	public static class StandardMotionTopics {

		/// <summary>
		/// For a motion topic, the name of its motion data item; otherwise null.
		/// Prefixes are ignored ("tns1:VideoSource/MotionAlarm" and "VideoSource/MotionAlarm"
		/// match alike), since cameras bind the ONVIF topic namespace to different prefixes.
		/// </summary>
		public static string MotionItem(string topic) {
			switch (StripPrefixes(topic)) {
				case "VideoSource/MotionAlarm": return "State";                    // Profile S/T
				case "RuleEngine/CellMotionDetector/Motion": return "IsMotion";     // cell motion rule
				case "RuleEngine/MotionRegionDetector/Motion": return "State";      // Profile M region rule
				default: return null;
			}
		}

		/// <summary>"tns1:RuleEngine/tnsx:Foo" becomes "RuleEngine/Foo".</summary>
		public static string StripPrefixes(string topic) {
			if (topic == null) return string.Empty;
			return string.Join("/", topic.Trim().Split('/').Select(segment => {
				int colon = segment.IndexOf(':');
				return colon >= 0 ? segment.Substring(colon + 1) : segment;
			}).ToArray());
		}

		/// <summary>An event's true/false value: "true", "1".</summary>
		public static bool IsOn(string value) {
			if (value == null) return false;
			var v = value.Trim();
			return v.Equals("true", StringComparison.OrdinalIgnoreCase) || v == "1";
		}
	}

	public class StandardMotionSnapshot : VAEntitySnapshot {
		public bool State { get; set; }
		public override VAEntity Create() { return new StandardMotionAlarm(); }
	}

	/// <summary>The "Motion" indicator on live video, from standard ONVIF motion events.</summary>
	public class StandardMotionAlarm : VAAlarm {
		public override string Name { get { return "Motion"; } }

		// Cameras send motion state only when it changes, so the indicator must not be
		// dropped for lack of updates while motion lasts.
		public override bool Expires { get { return false; } }

		public override bool Fit(VAEntitySnapshot snapshot) {
			return snapshot is StandardMotionSnapshot;
		}

		public override void Update(VAEntitySnapshot snapshot, Func<double, double> scaleX, Func<double, double> scaleY) {
			if (!Fit(snapshot))
				throw new InvalidOperationException();
			State = ((StandardMotionSnapshot)snapshot).State;
			FireUpdated();
		}
	}

	/// <summary>
	/// Turns standard ONVIF motion events in the metadata stream into the Motion indicator,
	/// for the video source being shown.
	/// </summary>
	public class StandardMotionMetadataProcessor : INotificationMessageProcessor {
		readonly string videoSourceToken;
		readonly string videoSourceConfToken;
		readonly Action<StandardMotionSnapshot> changed;
		readonly Action<StandardMotionSnapshot> deleted;

		public StandardMotionMetadataProcessor(string videoSourceToken, string videoSourceConfToken,
				Action<StandardMotionSnapshot> changed, Action<StandardMotionSnapshot> deleted) {
			this.videoSourceToken = videoSourceToken;
			this.videoSourceConfToken = videoSourceConfToken;
			this.changed = changed;
			this.deleted = deleted;
		}

		public void Process(NotificationMessageHolderType nm) {
			if (nm.Topic == null || nm.Topic.Any == null || nm.Message == null)
				return;
			var topic = string.Concat(nm.Topic.Any.Select(n => n.InnerText).ToArray());
			var item = StandardMotionTopics.MotionItem(topic);
			if (item == null)
				return;

			var message = nm.Message.Deserialize<Message>();
			if (!IsForThisVideo(message))
				return;
			if (message.propertyOperationSpecified && message.propertyOperation == PropertyOperation.deleted) {
				deleted(new StandardMotionSnapshot { Time = message.utcTime });
				return;
			}
			if (message.data == null || message.data.simpleItem == null)
				return;
			var value = message.data.simpleItem.FirstOrDefault(si => si != null && si.name == item);
			if (value == null)
				return;
			changed(new StandardMotionSnapshot { State = StandardMotionTopics.IsOn(value.value), Time = message.utcTime });
		}

		/// <summary>Motion on another video source of a multi-sensor camera is not shown here.</summary>
		bool IsForThisVideo(Message message) {
			if (message.source == null || message.source.simpleItem == null)
				return true;
			foreach (var si in message.source.simpleItem) {
				if (si == null) continue;
				if ((si.name == "Source" || si.name == "VideoSourceToken") && videoSourceToken != null && si.value != videoSourceToken)
					return false;
				if (si.name == "VideoSourceConfigurationToken" && videoSourceConfToken != null && si.value != videoSourceConfToken)
					return false;
			}
			return true;
		}
	}
}
