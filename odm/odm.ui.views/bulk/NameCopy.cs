using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using odm.core;
using odm.infra;
using odm.models;
using onvif.utils;
using Onvif = onvif.services;

namespace odm.ui.bulk {

	/// <summary>
	/// Gives a camera's ONVIF name and hostname the text it shows on its video, which is often
	/// the only name a person chose for it.
	/// </summary>
	public static class NameCopy {
		const int PreviewLines = 20;

		/// <summary>
		/// The text as a hostname: letters, digits and single hyphens, up to 63 characters. Empty
		/// when nothing of it can be used.
		/// </summary>
		public static string Hostname(string text) {
			var plain = new string((text ?? string.Empty).Normalize(NormalizationForm.FormD)	// é becomes e and an accent, which is dropped
				.Where(c => System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark).ToArray());
			var host = Regex.Replace(plain, "[^A-Za-z0-9]+", "-").Trim('-');
			return host.Length > 63 ? host.Substring(0, 63).Trim('-') : host;
		}

		/// <summary>What each camera would be called, by address and text, for the confirmation prompt.</summary>
		public static string Preview(IList<KeyValuePair<string, string>> cameras) {
			var named = cameras.Where(c => !string.IsNullOrEmpty(c.Value)).ToList();
			var lines = named.Take(PreviewLines).Select(c => {
				var host = Hostname(c.Value);
				return c.Key + ":  " + c.Value + (host == c.Value ? "" : host.Length > 0 ? "  (hostname " + host + ")" : "  (hostname unchanged)");
			}).ToList();
			if (named.Count > PreviewLines)
				lines.Add(string.Format("…and {0} more", named.Count - PreviewLines));
			var shared = named.GroupBy(c => c.Value, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => "\"" + g.Key + "\"").ToArray();
			if (shared.Length > 0)
				lines.Add("\nMore than one camera shows " + string.Join(", ", shared) + ", so they would share a hostname too.");
			int without = cameras.Count - named.Count;
			if (without > 0)
				lines.Add(string.Format("\n{0} without OSD text {1} left as {2}.", without, without == 1 ? "is" : "are", without == 1 ? "it is" : "they are"));
			return string.Join("\n", lines.ToArray());
		}

		/// <summary>Sets both names and reads them back. One failing doesn't stop the other.</summary>
		public static IDisposable Apply(INvtSession session, string text, Action<string, Exception> done) {
			var notes = new List<string>();
			Exception nameError = null, hostError = null;
			return Bulk.Sequence(_ => {
				if (nameError == null && hostError == null)
					done("Names copied" + (notes.Count > 0 ? " (" + string.Join("; ", notes.ToArray()) + ")" : ""), null);
				else if (nameError != null && hostError != null)
					done(null, new Exception("neither name was changed: " + Bulk.Describe(nameError)));
				else if (nameError != null)
					done(null, new Exception("the hostname was copied, but not the ONVIF name: " + Bulk.Describe(nameError)));
				else
					done(null, new Exception("the ONVIF name was copied, but not the hostname: " + Bulk.Describe(hostError)));
			}, new Func<Action<Exception>, IDisposable>[] {
				d => SetName(session, text, notes, err => { nameError = err; d(null); }),
				d => SetHostname(session, Hostname(text), notes, err => { hostError = err; d(null); })
			});
		}

		static IDisposable SetName(INvtSession session, string name, List<string> notes, Action<Exception> done) {
			var camera = new OdmSession(session);
			IChangeTrackable<IIdentificationModel> identity = null;
			return Bulk.Sequence(done, new Func<Action<Exception>, IDisposable>[] {
				d => Bulk.Call(camera.GetIdentity(() => new IdentificationModel()), m => { identity = m; d(null); }, d),
				d => {
					if (identity.origin.name == name) { d(null); return null; }
					identity.current.name = name;
					return Bulk.Call(camera.SetIdentity(identity), _ => d(null), d);
				},
				d => Bulk.Call(session.GetScopes(), scopes => {
					var items = (scopes ?? new Onvif.Scope[0]).Where(s => s != null && s.scopeItem != null).Select(s => s.scopeItem).ToList();
					var now = ScopeHelper.GetName(items);
					if (now != name) { d(new Exception(string.Format("the camera still calls itself \"{0}\"", now))); return; }
					// Where the ONVIF name is fixed, SetIdentity keeps ODM's own one beside it.
					if (!ScopeHelper.GetScopeValues(items, ScopeHelper.onvifNameScope).Contains(name))
						notes.Add("the camera's ONVIF name is fixed, so only ODM shows the new one");
					d(null);
				}, d)
			});
		}

		static IDisposable SetHostname(INvtSession session, string host, List<string> notes, Action<Exception> done) {
			if (host.Length == 0) {
				notes.Add("hostname unchanged: the text has no letters or digits it can use");
				done(null);
				return null;
			}
			string before = null;
			return Bulk.Sequence(done, new Func<Action<Exception>, IDisposable>[] {
				d => Bulk.Call(session.GetHostname(), h => { before = h != null ? h.name : null; d(null); }, d),
				d => {
					if (before == host) { d(null); return null; }
					return Bulk.Call(session.SetHostname(host), _ => d(null), d);
				},
				d => Bulk.Call(session.GetHostname(), h => {
					if (h == null || h.name != host)
						notes.Add(string.Format("the hostname still reads \"{0}\"; it may need a restart", h != null ? h.name : ""));
					d(null);
				}, d)
			});
		}
	}
}
