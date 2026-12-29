using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Threading;
using System.Xml.Linq;
using utils;

namespace odm.ui.bulk {

	/// <summary>Something the connection check saw.</summary>
	public sealed class CheckEntry {
		public DateTime Utc;
		public string What, Detail;
		public bool IsProblem;
		/// <summary>The camera's clock minus this PC's when last read; null when not known.</summary>
		public TimeSpan? Offset;
		public string TimeZone;
		/// <summary>The request and reply behind a problem; may be null.</summary>
		public string Exchange;
	}

	/// <summary>Where one camera's check stands.</summary>
	public sealed class CheckState {
		public string Status = "Starting…", Login = "", Events = "", Finding = "";
		public bool IsProblem;
		public TimeSpan? Offset;
		public int Drops;
	}

	/// <summary>
	/// Stays connected to one camera the way recording software does: logs in with this PC's
	/// clock, subscribes to events, renews the subscription, and reports every failure together
	/// with how far off the camera's clock was. Runs on its own thread until disposed.
	/// </summary>
	public sealed class ConnectionMonitor : IDisposable {

		public sealed class Timing {
			public int PullSeconds = 20, SubscribeSeconds = 120;
			public TimeSpan ReadClock = TimeSpan.FromMinutes(1), Renew = TimeSpan.FromMinutes(1), Heartbeat = TimeSpan.FromHours(1);
			public TimeSpan RetryFirst = TimeSpan.FromSeconds(5), RetryLast = TimeSpan.FromMinutes(1);
		}

		static readonly XNamespace tds = "http://www.onvif.org/ver10/device/wsdl";
		static readonly XNamespace tev = "http://www.onvif.org/ver10/events/wsdl";
		static readonly XNamespace wsnt = "http://docs.oasis-open.org/wsn/b-2";
		const string PullPointActions = "http://www.onvif.org/ver10/events/wsdl/PullPointSubscription/";
		const string RenewAction = "http://docs.oasis-open.org/wsn/bw-2/SubscriptionManager/RenewRequest";
		const string UnsubscribeAction = "http://docs.oasis-open.org/wsn/bw-2/SubscriptionManager/UnsubscribeRequest";

		/// <summary>More than this is worth reporting; replies only carry whole seconds.</summary>
		static readonly TimeSpan Tolerance = TimeSpan.FromSeconds(30);

		readonly Uri device;
		readonly OnvifProbe probe;
		readonly Timing timing;
		readonly Action<CheckEntry> log;
		readonly ManualResetEvent stop = new ManualResetEvent(false);
		readonly Thread thread;
		readonly object gate = new object();
		readonly CheckState state = new CheckState();

		// Used only by the check's own thread.
		TimeSpan? offset, reportedOffset;
		string timeZone, zoneFinding, ntpFinding, expiryFinding, eventTimeFinding;
		DateTime clockRead, connectedAt, lastEvent, heartbeat;
		bool loginAccepted, loginHopeless, renewUnsupported;
		TimeSpan? refusedAtOffset;
		int events, motionEvents, refusals;
		string lastFailure;
		DateTime lastFailureAt;
		Uri eventService, subscription;
		List<XElement> subscriptionParameters = new List<XElement>();

		/// <summary>log is called on the check's thread.</summary>
		public ConnectionMonitor(Uri deviceUri, NetworkCredential login, Action<CheckEntry> log, Timing timing = null) {
			device = deviceUri;
			probe = new OnvifProbe(login);
			this.log = log;
			this.timing = timing ?? new Timing();
			thread = new Thread(Run, 256 * 1024) { IsBackground = true, Name = "connection check " + deviceUri.Host };
			thread.Start();
		}

		public CheckState Snapshot() {
			lock (gate)
				return new CheckState { Status = state.Status, Login = state.Login, Events = state.Events, Finding = state.Finding, IsProblem = state.IsProblem, Offset = state.Offset, Drops = state.Drops };
		}

		/// <summary>Stops the check; the subscription is given back in the background.</summary>
		public void Dispose() {
			stop.Set();
			probe.Abort();
		}

		public bool WaitUntilStopped(int milliseconds) { return thread.Join(milliseconds); }

		bool Stopping { get { return stop.WaitOne(0); } }

		void Run() {
			var retry = timing.RetryFirst;
			Report("Check started", device.ToString(), false);
			while (!Stopping) {
				var wait = retry;
				try {
					ReadClock();
					if (Login()) {
						Subscribe();
						Listen(() => { retry = timing.RetryFirst; refusals = 0; lastFailure = null; });
					} else {
						wait = timing.ReadClock;	// nothing to do until the clock changes
					}
				} catch (Exception err) {
					if (Stopping) break;
					Failed(err);
					wait = retry;
					retry = TimeSpan.FromTicks(Math.Min(retry.Ticks * 2, timing.RetryLast.Ticks));
				}
				stop.WaitOne(wait);
			}
			Unsubscribe();
			Report("Check stopped", Summary(), false);
			Show("Stopped", null);
		}

		void Failed(Exception err) {
			var reason = Describe(err);
			if (connectedAt != default(DateTime)) {
				lock (gate) state.Drops++;
				Report("Events dropped", reason + "; it had been connected for " + Duration(DateTime.UtcNow - connectedAt), true, true);
				connectedAt = default(DateTime);
			} else if (reason != lastFailure || DateTime.UtcNow - lastFailureAt >= timing.Heartbeat) {
				// The same failure over and over is logged once an hour.
				lastFailure = reason;
				lastFailureAt = DateTime.UtcNow;
				Report("Can't connect", reason, true, true);
			}
			var fault = err as ProbeFault;
			if (fault != null && fault.IsLoginRefused && ++refusals >= 3) {
				refusals = 0;
				refusedAtOffset = offset ?? TimeSpan.Zero;
				Report("Events refused", "The camera accepts the login but refuses events with it. Not tried again until its clock changes, so the account isn't locked.", true);
			}
			subscription = null;
			loginAccepted = false;
			Show("Not connected: " + reason, true);
		}

		static string Describe(Exception err) {
			var web = err as WebException;
			if (web != null && web.Status == WebExceptionStatus.Timeout) return "no answer in time";
			return Bulk.Describe(err);
		}

		// --- the clock ---

		void ReadClock() {
			var before = DateTime.UtcNow;
			var reply = probe.Call(device, tds.NamespaceName + "/GetSystemDateAndTime", new XElement(tds + "GetSystemDateAndTime"), null);
			var pc = before + TimeSpan.FromTicks((DateTime.UtcNow - before).Ticks / 2);
			clockRead = DateTime.UtcNow;

			var utc = Time(reply, "UTCDateTime");
			var zone = Value(reply, "TZ") ?? "";
			bool dst = string.Equals(Value(reply, "DaylightSavings"), "true", StringComparison.OrdinalIgnoreCase);
			if (zone != timeZone) {
				Report(timeZone == null ? "Time zone" : "Time zone changed", zone + ", daylight saving " + (dst ? "on" : "off"), false);
				timeZone = zone;
			}
			if (utc == null) {
				offset = null;
				SetFinding(ref zoneFinding, "The camera doesn't report its UTC time.", "Clock");
				return;
			}
			// Cameras give whole seconds, cut off: on average half a second low.
			offset = TimeSpan.FromSeconds(Math.Round((utc.Value - pc).TotalSeconds + 0.5));
			lock (gate) state.Offset = offset;
			if (reportedOffset == null || (offset.Value - reportedOffset.Value).Duration() > TimeSpan.FromSeconds(10)) {
				bool off = offset.Value.Duration() > Tolerance;
				var text = "Camera's UTC is " + Offset(offset.Value) + (IsWholeHours(offset.Value) ? ": a whole number of hours, which points to a time zone or daylight saving fault, not drift" : "");
				Report(reportedOffset == null ? "Clock" : "Clock jumped", (reportedOffset != null ? "Was " + Offset(reportedOffset.Value) + ". " : "") + text, off);
				reportedOffset = offset;
			}
			// A whole number of hours off is the time zone's doing, reported above.
			bool ntp = string.Equals(Value(reply, "DateTimeType"), "NTP", StringComparison.OrdinalIgnoreCase);
			SetFinding(ref ntpFinding, ntp && offset.Value.Duration() > Tolerance && !IsWholeHours(offset.Value)
				? "The camera is set to use a time server (NTP), but its clock is " + Offset(offset.Value) + ". It probably isn't reaching the server." : null, "Time server");
			SetFinding(ref zoneFinding, ZoneMismatch(utc.Value, Time(reply, "LocalDateTime"), zone, dst), "Time zone text");
		}

		/// <summary>Why the zone text disagrees with the camera's own local time, or null.</summary>
		public static string ZoneMismatch(DateTime utc, DateTime? local, string zone, bool dst) {
			var parsed = PosixTz.TryParse(zone);
			if ((object)parsed == null || local == null) return null;
			TimeSpan stated;
			try { stated = parsed.ConvertUtcTimeToLocal(DateTime.SpecifyKind(utc, DateTimeKind.Utc), dst) - utc; } catch (Exception) { return null; }
			var actual = local.Value - utc;
			if ((stated - actual).Duration() < TimeSpan.FromMinutes(1)) return null;
			return string.Format("The time zone text \"{0}\" means {1}, but the camera's local time is {2}. Software that goes by the text will be {3} off.",
				zone, UtcOffset(stated), UtcOffset(actual), Duration((stated - actual).Duration()));
		}

		static string UtcOffset(TimeSpan t) {
			return "UTC" + (t < TimeSpan.Zero ? "-" : "+") + t.Duration().ToString(@"hh\:mm");
		}

		/// <summary>An hour or more off, and within two minutes of whole hours.</summary>
		public static bool IsWholeHours(TimeSpan t) {
			var minutes = t.Duration().TotalMinutes;
			return minutes > 58 && Math.Abs(minutes - Math.Round(minutes / 60) * 60) <= 2;
		}

		public static string Offset(TimeSpan t) {
			if (t.Duration() < TimeSpan.FromSeconds(2)) return "in sync with this PC";
			return Duration(t.Duration()) + (t < TimeSpan.Zero ? " behind this PC" : " ahead of this PC");
		}

		public static string Duration(TimeSpan t) {
			if (t.TotalMinutes >= 59.5) t = TimeSpan.FromMinutes(Math.Round(t.TotalMinutes));
			if (t.TotalMinutes < 1) return (int)t.TotalSeconds + " s";
			if (t.TotalHours < 1) return t.Minutes + " min " + t.Seconds + " s";
			if (t.TotalDays < 1) return (int)t.TotalHours + " h " + t.Minutes + " min";
			return (int)t.TotalDays + " days " + t.Hours + " h";
		}

		// --- the login ---

		DateTime? Now { get { return DateTime.UtcNow; } }

		/// <summary>
		/// Logs in with this PC's clock. A refused login is not repeated until the camera's clock
		/// changes: cameras lock accounts after a few failures.
		/// </summary>
		bool Login() {
			if (!probe.HasLogin) {
				lock (gate) state.Login = "None needed";
				return true;
			}
			if (loginAccepted) return true;
			if (loginHopeless || (refusedAtOffset != null && offset != null && (offset.Value - refusedAtOffset.Value).Duration() <= Tolerance)) return false;
			Func<DateTime?, bool> accepted = created => {
				try {
					probe.Call(device, tds.NamespaceName + "/GetDeviceInformation", new XElement(tds + "GetDeviceInformation"), created);
					return true;
				} catch (ProbeFault fault) {
					if (fault.IsLoginRefused) return false;
					throw;
				}
			};
			if (accepted(Now)) {
				loginAccepted = true;
				refusedAtOffset = null;
				lock (gate) state.Login = "Accepted";
				Report("Login accepted", "with this PC's clock", false);
				return true;
			}
			var exchange = probe.LastExchange;
			if (offset != null && offset.Value.Duration() > Tolerance && accepted(Now + offset)) {
				refusedAtOffset = offset;
				lock (gate) state.Login = "Refused: clock";
				Report("Login refused because of the clock", "The same login works when stamped with the camera's own time, which is " + Offset(offset.Value), true, true, exchange);
				Show("Login refused: the camera's clock is " + Offset(offset.Value), true);
			} else {
				loginHopeless = true;
				lock (gate) state.Login = "Refused";
				Report("Login refused", "The camera refused this user name and password. Not tried again, so the account isn't locked.", true, true, exchange);
				Show("Login refused: not a clock problem", true);
			}
			return false;
		}

		// --- events ---

		void Subscribe() {
			if (eventService == null) eventService = FindEventService();
			var reply = probe.Call(eventService, "http://www.onvif.org/ver10/events/wsdl/EventPortType/CreatePullPointSubscriptionRequest",
				new XElement(tev + "CreatePullPointSubscription", new XElement(tev + "InitialTerminationTime", "PT" + timing.SubscribeSeconds + "S")), Now, new XElement[0]);
			var reference = reply.Elements().FirstOrDefault(e => e.Name.LocalName == "SubscriptionReference");
			var address = reference != null ? Value(reference, "Address") : null;
			if (string.IsNullOrEmpty(address)) throw new Exception("the camera gave no subscription address");
			subscription = Reachable(address);
			var parameters = reference.Elements().FirstOrDefault(e => e.Name.LocalName == "ReferenceParameters");
			subscriptionParameters = parameters != null ? parameters.Elements().ToList() : new List<XElement>();
			connectedAt = heartbeat = DateTime.UtcNow;
			renewUnsupported = false;
			Report("Events connected", "Subscription for " + timing.SubscribeSeconds + " s", false);
			CheckExpiry(reply);
			ShowConnected();
		}

		Uri FindEventService() {
			string address = null;
			try {
				var services = probe.Call(device, tds.NamespaceName + "/GetServices", new XElement(tds + "GetServices", new XElement(tds + "IncludeCapability", "false")), Now);
				var service = services.Elements().FirstOrDefault(s => (Value(s, "Namespace") ?? "").TrimEnd('/') == "http://www.onvif.org/ver10/events/wsdl");
				if (service != null) address = Value(service, "XAddr");
			} catch (ProbeFault) { }
			if (string.IsNullOrEmpty(address)) {
				var capabilities = probe.Call(device, tds.NamespaceName + "/GetCapabilities", new XElement(tds + "GetCapabilities", new XElement(tds + "Category", "Events")), Now);
				var own = capabilities.Descendants().FirstOrDefault(e => e.Name.LocalName == "Events");
				if (own != null) address = Value(own, "XAddr");
			}
			if (string.IsNullOrEmpty(address)) throw new Exception("the camera lists no event service");
			return Reachable(address);
		}

		/// <summary>An address the camera gave, at the camera when it names itself as localhost.</summary>
		Uri Reachable(string address) {
			var uri = new Uri(device, address);
			if (uri.IsLoopback || uri.Host == "0.0.0.0") uri = new UriBuilder(uri) { Host = device.Host }.Uri;
			return uri;
		}

		XElement ToSubscription(string action, XElement body, int timeout = 10000, bool evenIfAborted = false) {
			return probe.Call(subscription, action, body, Now, subscriptionParameters, timeout, evenIfAborted);
		}

		void Listen(Action working) {
			var renewed = DateTime.UtcNow;
			while (!Stopping) {
				var reply = ToSubscription(PullPointActions + "PullMessagesRequest", new XElement(tev + "PullMessages",
					new XElement(tev + "Timeout", "PT" + timing.PullSeconds + "S"), new XElement(tev + "MessageLimit", "50")), (timing.PullSeconds + 15) * 1000);
				working();
				foreach (var message in reply.Elements().Where(e => e.Name.LocalName == "NotificationMessage"))
					Received(message);
				if (DateTime.UtcNow - renewed >= timing.Renew && !renewUnsupported) {
					try {
						CheckExpiry(ToSubscription(RenewAction, new XElement(wsnt + "Renew", new XElement(wsnt + "TerminationTime", "PT" + timing.SubscribeSeconds + "S"))));
					} catch (ProbeFault fault) {
						if (!fault.IsNotSupported) throw;
						renewUnsupported = true;	// such cameras extend a subscription each time it is read
						Report("Renew not supported", "The camera keeps the subscription while it is being read", false);
					}
					renewed = DateTime.UtcNow;
				}
				if (DateTime.UtcNow - clockRead >= timing.ReadClock) ReadClock();
				if (DateTime.UtcNow - heartbeat >= timing.Heartbeat) {
					heartbeat = DateTime.UtcNow;
					Report("Still connected", "for " + Duration(DateTime.UtcNow - connectedAt) + "; " + Summary(), false);
				}
				ShowConnected();
			}
		}

		/// <summary>Whether the expiry time the camera gives makes sense by this PC's clock.</summary>
		void CheckExpiry(XElement reply) {
			DateTime expires;
			if (!Utc(Value(reply, "TerminationTime"), out expires)) return;
			var left = expires - DateTime.UtcNow;
			var asked = TimeSpan.FromSeconds(timing.SubscribeSeconds);
			SetFinding(ref expiryFinding,
				left <= TimeSpan.Zero ? "The camera's event subscriptions expire " + Duration(left.Duration()) + " in the past by this PC's clock. Software that goes by the clock treats them as dead, so events stop."
				: left > asked + TimeSpan.FromMinutes(5) ? "The camera's event subscriptions expire " + Duration(left - asked) + " too late by this PC's clock, so software may renew them too late."
				: null, "Subscription expiry");
		}

		void Received(XElement message) {
			events++;
			lastEvent = DateTime.UtcNow;
			var topic = Value(message, "Topic") ?? "";
			if (BulkOnvif.IsMotionTopic(topic)) motionEvents++;
			var inner = message.Descendants().FirstOrDefault(e => e.Name.LocalName == "Message" && e.Attribute("UtcTime") != null);
			DateTime stamped;
			// The state sent on subscribing can be old; only changes happen now.
			if (inner == null || (string)inner.Attribute("PropertyOperation") == "Initialized" || !Utc((string)inner.Attribute("UtcTime"), out stamped)) return;
			var off = stamped - DateTime.UtcNow;
			SetFinding(ref eventTimeFinding, off.Duration() > TimeSpan.FromMinutes(2)
				? "Event times are " + Offset(off) + ". Software may file them at the wrong time or ignore them." : null, "Event times");
		}

		void Unsubscribe() {
			if (subscription == null) return;
			try {
				ToSubscription(UnsubscribeAction, new XElement(wsnt + "Unsubscribe"), 3000, true);
			} catch (Exception) { }	// it runs out by itself
			subscription = null;
		}

		// --- reporting ---

		string Summary() {
			lock (gate)
				return string.Format("{0} event{1}, {2} motion, {3} drop{4}", events, events == 1 ? "" : "s", motionEvents, state.Drops, state.Drops == 1 ? "" : "s");
		}

		void ShowConnected() {
			lock (gate)
				state.Events = events == 0 ? "None yet" : string.Format("{0} ({1} motion), last {2} ago", events, motionEvents, Duration(DateTime.UtcNow - lastEvent));
			bool off = offset != null && offset.Value.Duration() > Tolerance;
			Show(off ? "Connected, but the clock is " + Offset(offset.Value) : "Connected", off);
		}

		void Show(string status, bool? problem) {
			lock (gate) {
				state.Status = status;
				if (problem != null) state.IsProblem = problem.Value;
				state.Finding = string.Join(" ", new[] { zoneFinding, ntpFinding, expiryFinding, eventTimeFinding }.Where(f => f != null).ToArray());
			}
		}

		/// <summary>Keeps a finding current, and logs it when it appears, changes or goes away.</summary>
		void SetFinding(ref string finding, string now, string what) {
			// The minutes in a finding drift; only a change of kind is news.
			bool changed = (finding == null) != (now == null);
			finding = now;
			if (changed) Report(what, now ?? "Fine again", now != null);
		}

		void Report(string what, string detail, bool isProblem, bool withExchange = false, string exchange = null) {
			log(new CheckEntry {
				Utc = DateTime.UtcNow, What = what, Detail = detail, IsProblem = isProblem, Offset = offset, TimeZone = timeZone,
				Exchange = withExchange ? exchange ?? probe.LastExchange : null
			});
		}

		// --- reading replies ---

		static string Value(XElement parent, string localName) {
			var e = parent.Descendants().FirstOrDefault(x => x.Name.LocalName == localName);
			return e != null ? e.Value.Trim() : null;
		}

		static bool Utc(string s, out DateTime utc) {
			return DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out utc);
		}

		static DateTime? Time(XElement reply, string name) {
			var e = reply.Descendants().FirstOrDefault(x => x.Name.LocalName == name);
			if (e == null) return null;
			Func<string, int> part = n => int.Parse(Value(e, n), CultureInfo.InvariantCulture);
			try {
				return new DateTime(part("Year"), part("Month"), part("Day"), part("Hour"), part("Minute"), Math.Min(59, part("Second")), DateTimeKind.Utc);
			} catch (Exception) {
				return null;
			}
		}
	}
}
