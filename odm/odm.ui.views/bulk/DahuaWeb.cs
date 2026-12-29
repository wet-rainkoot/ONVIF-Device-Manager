using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace odm.ui.bulk {

	/// <summary>
	/// The anti-flicker (50/60 Hz) setting of Dahua-based cameras (IC Realtime, Amcrest and
	/// others). ONVIF has none, so this goes through the camera's own web API,
	/// /cgi-bin/configManager.cgi. See docs/features/anti-flicker.md.
	/// Calls block: run them through Bulk.Background.
	/// </summary>
	public sealed class DahuaWeb {
		/// <summary>What the values mean, by value.</summary>
		public static readonly string[] Names = { "Off (outdoor)", "50 Hz", "60 Hz" };

		// Where firmware keeps the setting, once per day/night profile. Newer firmware uses
		// VideoInExposure and may still list the old table without acting on it.
		static readonly string[] Tables = { "VideoInExposure", "VideoInOptions" };
		static readonly Regex Setting = new Regex(
			@"^table\.((VideoInExposure\[0\]\[\d+\]|VideoInOptions\[0\])(\.\w+)*\.AntiFlicker)=(\d+)$", RegexOptions.Multiline);

		// These cameras lock an account after a few wrong passwords, and their web login can differ
		// from their ONVIF login. A login refused once is therefore not tried again.
		static readonly HashSet<string> refused = new HashSet<string>();

		readonly Uri camera;
		readonly NetworkCredential login;

		public DahuaWeb(Uri deviceUri, NetworkCredential login) {
			camera = new Uri(deviceUri, "/cgi-bin/configManager.cgi");
			this.login = login;
		}

		/// <summary>The settings in a getConfig reply: "VideoInOptions[0].NightOptions.AntiFlicker" and its value.</summary>
		public static Dictionary<string, int> Parse(string reply) {
			var found = new Dictionary<string, int>();
			foreach (Match m in Setting.Matches((reply ?? string.Empty).Replace("\r", string.Empty)))
				found[m.Groups[1].Value] = int.Parse(m.Groups[4].Value);
			return found;
		}

		/// <summary>The settings that count: the newest table the camera has.</summary>
		static Dictionary<string, int> InForce(Dictionary<string, int> all) {
			foreach (var table in Tables) {
				var own = all.Where(s => s.Key.StartsWith(table, StringComparison.Ordinal)).ToDictionary(s => s.Key, s => s.Value);
				if (own.Count > 0) return own;
			}
			return all;
		}

		/// <summary>"60 Hz", "Mixed (50 Hz, 60 Hz)" when the day and night profiles differ, or null for none.</summary>
		public static string Describe(Dictionary<string, int> all) {
			var values = InForce(all).Values.Distinct().OrderBy(v => v)
				.Select(v => v < Names.Length ? Names[v] : "Value " + v).ToArray();
			if (values.Length == 0) return null;
			return values.Length == 1 ? values[0] : "Mixed (" + string.Join(", ", values) + ")";
		}

		/// <summary>Every anti-flicker setting of the first channel; empty when the camera has none.</summary>
		public Dictionary<string, int> Read() {
			var all = new Dictionary<string, int>();
			foreach (var table in Tables)
				foreach (var s in Parse(Get("action=getConfig&name=" + table)))
					all[s.Key] = s.Value;
			return all;
		}

		/// <summary>Sets every profile's anti-flicker and checks that the camera took it.</summary>
		public void Set(int value) {
			var all = Read();
			if (all.Count == 0)
				throw new NotOfferedException("no anti-flicker setting in the camera's web interface");
			// One call per table, so an old table a newer camera refuses doesn't stop the one that counts.
			foreach (var table in Tables) {
				var own = all.Keys.Where(k => k.StartsWith(table, StringComparison.Ordinal)).Select(k => k + "=" + value).ToArray();
				if (own.Length > 0) Get("action=setConfig&" + string.Join("&", own));
			}
			var now = Read();
			if (InForce(now).Values.Any(v => v != value))
				throw new Exception("the camera still reports " + Describe(now));
		}

		/// <summary>The reply's text, or null when the camera doesn't know the request.</summary>
		string Get(string query) {
			var key = camera.Authority + "\n" + (login != null ? login.UserName + "\n" + login.Password : string.Empty);
			lock (refused)
				if (refused.Contains(key)) throw new WebLoginException();
			var request = (HttpWebRequest)WebRequest.Create(camera + "?" + query);
			request.Proxy = null;
			request.Timeout = request.ReadWriteTimeout = 10000;
			if (login != null)	// Digest only: never the password itself
				request.Credentials = new CredentialCache { { new Uri(camera.GetLeftPart(UriPartial.Authority)), "Digest", login } };
			try {
				using (var response = request.GetResponse())
				using (var reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
					return reader.ReadToEnd();
			} catch (WebException err) {
				var response = err.Response as HttpWebResponse;
				if (response == null) throw;
				using (response) {
					if (response.StatusCode != HttpStatusCode.Unauthorized) return null;
				}
				lock (refused) refused.Add(key);
				throw new WebLoginException();
			}
		}
	}

	/// <summary>The camera's web interface refused the login ONVIF accepts.</summary>
	public sealed class WebLoginException : Exception {
		public WebLoginException() : base("the camera's web interface refuses this login (it can differ from the ONVIF login)") { }
	}
}
