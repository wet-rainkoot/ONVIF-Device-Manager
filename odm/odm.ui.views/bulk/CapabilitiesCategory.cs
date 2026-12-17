using System;
using System.Collections.Generic;
using System.Linq;
using System.Reactive.Disposables;
using System.Windows;
using Microsoft.FSharp.Control;
using Onvif = onvif.services;

namespace odm.ui.bulk {

	/// <summary>
	/// What each camera offers over ONVIF: the profiles it claims, its services, and for each
	/// feature whether the read call ODM uses for it works. Read-only: nothing is written.
	/// </summary>
	public sealed class CapabilitiesCategory : BulkCategory {

		public sealed class Row : BulkRow {
			public Row(BulkCamera camera) : base(camera) { }
			internal int Works, Fails, Absent;

			public string Profiles { get; internal set; }
			public string Services { get; internal set; }
			public string Video { get; internal set; }
			public string Imaging { get; internal set; }
			public string Ptz { get; internal set; }
			public string Motion { get; internal set; }
			public string Analytics { get; internal set; }
			public string Events { get; internal set; }
			public string Osd { get; internal set; }
			public string Metadata { get; internal set; }
			public string Users { get; internal set; }

			internal void Set(string column, string text) {
				switch (column) {
					case "Profiles": Profiles = text; break;
					case "Services": Services = text; break;
					case "Video": Video = text; break;
					case "Imaging": Imaging = text; break;
					case "Ptz": Ptz = text; break;
					case "Motion": Motion = text; break;
					case "Analytics": Analytics = text; break;
					case "Events": Events = text; break;
					case "Osd": Osd = text; break;
					case "Metadata": Metadata = text; break;
					case "Users": Users = text; break;
					default: throw new ArgumentException(column);
				}
				Changed(column);
			}
		}

		const string Yes = "✓";
		const string No = "✗";
		const string Absent = "—";
		static readonly string[] ProfileColumns = { "Video", "Ptz", "Motion", "Analytics", "Osd", "Metadata" };

		public override string Title { get { return "Capabilities"; } }
		public override string Hint {
			get {
				return "What each camera offers over ONVIF, found by asking it: the profiles it claims, its services, " +
					"and whether the read call behind each feature works. Nothing is changed on the cameras. " +
					"✓ works, ✗ the camera refused or failed (reason shown), — not offered. Features are checked on profile 1.";
			}
		}
		public override bool CanApply { get { return false; } }
		public override string EditorHeader { get { return "About this tab"; } }

		public override BulkRow CreateRow(BulkCamera camera) { return new Row(camera); }

		public override IEnumerable<BulkColumn> Columns {
			get {
				return new[] {
					new BulkColumn("Profiles", "Profiles", 60),
					new BulkColumn("Services", "Services", 230),
					new BulkColumn("Video encoder", "Video", 120),
					new BulkColumn("Imaging", "Imaging", 130),
					new BulkColumn("PTZ", "Ptz", 70),
					new BulkColumn("Motion settings", "Motion", 170),
					new BulkColumn("Analytics", "Analytics", 170),
					new BulkColumn("Events", "Events", 170),
					new BulkColumn("OSD", "Osd", 150),
					new BulkColumn("Metadata", "Metadata", 110),
					new BulkColumn("Users", "Users", 60)
				};
			}
		}

		static void Cell(Row row, string column, string mark, string detail) {
			row.Set(column, string.IsNullOrEmpty(detail) ? mark : mark + " " + detail);
			if (mark == Yes) row.Works++;
			else if (mark == No) row.Fails++;
			else row.Absent++;
		}

		static string Short(Exception err) {
			var s = Bulk.Describe(err);
			return s.Length > 80 ? s.Substring(0, 80) + "…" : s;
		}

		/// <summary>
		/// Runs one read call and records the result in a cell. A probe never fails the row:
		/// a camera refusing is a result too.
		/// </summary>
		static Func<Action<Exception>, IDisposable> Probe<T>(Row row, string column, Func<FSharpAsync<T>> call, Func<T, string> describe) {
			return done => Bulk.Call(call(), result => {
				string detail;
				try { detail = describe(result); } catch (Exception err) { detail = Short(err); }
				Cell(row, column, Yes, detail);
				done(null);
			}, err => {
				Cell(row, column, No, Short(err));
				done(null);
			});
		}

		static Func<Action<Exception>, IDisposable> NotOffered(Row row, string column, string detail) {
			return done => {
				Cell(row, column, Absent, detail);
				done(null);
				return null;
			};
		}

		public override IDisposable Load(BulkRow r, Action<Exception> done) {
			var row = (Row)r;
			row.Works = row.Fails = row.Absent = 0;
			var s = row.Camera.Session;
			return Bulk.All(done,
				Probe(row, "Profiles", () => s.GetScopes(), scopes => {
					var claimed = BulkOnvif.ClaimedProfiles((scopes ?? new Onvif.Scope[0]).Where(x => x != null).Select(x => x.scopeItem));
					return claimed.Length > 0 ? claimed : "none claimed";
				}),
				Probe(row, "Services", () => s.GetServices(false), services => string.Join(", ",
					(services ?? new Onvif.Service[0])
						.Where(x => x != null && x.Namespace != null)
						.Select(x => BulkOnvif.ServiceName(x.Namespace, x.Version != null ? x.Version.major : 0, x.Version != null ? x.Version.minor : 0))
						.ToArray())),
				Probe(row, "Events", () => s.GetEventProperties(), props => {
					var topics = BulkOnvif.TopicPaths(props.TopicSet != null ? props.TopicSet.Any : null);
					var motion = topics.Where(BulkOnvif.IsMotionTopic).ToList();
					return string.Format("{0} topics; {1}", topics.Count,
						motion.Count > 0 ? "motion: " + string.Join(", ", motion.ToArray()) : "no motion topic");
				}),
				Probe(row, "Users", () => s.GetUsers(), users => (users ?? new Onvif.User[0]).Length.ToString()),
				d => ProbeImaging(row, d),
				d => ProbeProfileFeatures(row, d));
		}

		public override string StatusAfterLoad(BulkRow r) {
			var row = (Row)r;
			return string.Format("{0} work, {1} refused, {2} not offered", row.Works, row.Fails, row.Absent);
		}

		/// <summary>Imaging options, which need the first video source's token.</summary>
		static IDisposable ProbeImaging(Row row, Action<Exception> done) {
			var s = row.Camera.Session;
			var chain = new SerialDisposable();
			chain.Disposable = Bulk.Call(s.GetVideoSources(), sources => {
				var source = (sources ?? new Onvif.VideoSource[0]).FirstOrDefault(v => v != null);
				if (source == null) {
					Cell(row, "Imaging", Absent, "no video source");
					done(null);
					return;
				}
				chain.Disposable = Probe(row, "Imaging", () => s.GetOptions(source.token),
					options => options.irCutFilterModes != null && options.irCutFilterModes.Length > 0
						? "IR cut: " + string.Join("/", options.irCutFilterModes.Select(m => m.ToString()).ToArray())
						: null)(done);
			}, err => {
				Cell(row, "Imaging", No, Short(err));
				done(null);
			});
			return chain;
		}

		/// <summary>Features that hang off profile 1: encoder, PTZ, analytics, motion, OSD, metadata.</summary>
		static IDisposable ProbeProfileFeatures(Row row, Action<Exception> done) {
			var s = row.Camera.Session;
			var chain = new SerialDisposable();
			chain.Disposable = Bulk.Call(s.GetProfiles(), profiles => {
				var p = (profiles ?? new Onvif.Profile[0]).FirstOrDefault(x => x != null);
				if (p == null) {
					foreach (var c in ProfileColumns)
						Cell(row, c, No, "the camera has no media profile");
					done(null);
					return;
				}
				var vec = p.videoEncoderConfiguration;
				var vac = p.videoAnalyticsConfiguration != null ? p.videoAnalyticsConfiguration.token : null;
				var vsc = p.videoSourceConfiguration != null ? p.videoSourceConfiguration.token : null;
				chain.Disposable = Bulk.All(done,
					vec == null ? NotOffered(row, "Video", "no encoder in profile 1") :
						Probe(row, "Video", () => s.GetVideoEncoderConfigurationOptions(vec.token, null),
							o => Bulk.JoinNonEmpty(", ", new[] {
								o.jpeg != null ? "JPEG" : null, o.mpeg4 != null ? "MPEG4" : null,
								o.h264 != null ? "H.264" : null, o.h265 != null ? "H.265" : null })),
					p.ptzConfiguration == null ? NotOffered(row, "Ptz", null) :
						Probe(row, "Ptz", () => s.GetNodes(), nodes => {
							int n = (nodes ?? new Onvif.PTZNode[0]).Length;
							return string.Format("{0} node{1}", n, n == 1 ? "" : "s");
						}),
					d => ProbeAnalytics(row, vac, d),
					vsc == null ? NotOffered(row, "Osd", "no video source in profile 1") :
						Probe(row, "Osd", () => s.GetOSDOptions(vsc), o => {
							var parts = new List<string>();
							if (o.MaxTotal != null) parts.Add("up to " + o.MaxTotal);
							if (o.TextTypes.Length > 0) parts.Add(string.Join("/", o.TextTypes));
							if (o.Positions.Length > 0) parts.Add(o.Positions.Length + " positions");
							return string.Join("; ", parts.ToArray());
						}),
					p.metadataConfiguration != null
						? (Func<Action<Exception>, IDisposable>)(d => { Cell(row, "Metadata", Yes, "in profile 1"); d(null); return null; })
						: Probe(row, "Metadata", () => s.GetMetadataConfigurations(),
							configs => (configs ?? new Onvif.MetadataConfiguration[0]).Length > 0 ? "available, not in profile 1" : "none"));
			}, err => {
				foreach (var c in ProfileColumns)
					Cell(row, c, No, "reading profiles failed: " + Short(err));
				done(null);
			});
			return chain;
		}

		/// <summary>Analytics modules and rules on profile 1, and whether motion sensitivity is among them.</summary>
		static IDisposable ProbeAnalytics(Row row, string vac, Action<Exception> done) {
			if (vac == null) {
				Cell(row, "Analytics", Absent, "not in profile 1");
				Cell(row, "Motion", Absent, null);
				done(null);
				return null;
			}
			var s = row.Camera.Session;
			Onvif.SupportedAnalyticsModules modules = null;
			Onvif.SupportedRules rules = null;
			Exception firstError = null;
			return Bulk.All(_ => {
				if (modules == null && rules == null) {
					Cell(row, "Analytics", No, Short(firstError));
					Cell(row, "Motion", No, Short(firstError));
					done(null);
					return;
				}
				var moduleDescriptions = (modules != null ? modules.analyticsModuleDescription : null) ?? new Onvif.ConfigDescription[0];
				var ruleDescriptions = (rules != null ? rules.ruleDescription : null) ?? new Onvif.ConfigDescription[0];
				var moduleNames = BulkOnvif.TypeNames(moduleDescriptions);
				var ruleNames = BulkOnvif.TypeNames(ruleDescriptions);
				Cell(row, "Analytics", Yes, Bulk.JoinNonEmpty("; ", new[] {
					moduleNames.Length > 0 ? "modules: " + moduleNames : null,
					ruleNames.Length > 0 ? "rules: " + ruleNames : null }));
				var motion = moduleDescriptions.Concat(ruleDescriptions)
					.FirstOrDefault(x => x != null && BulkOnvif.IsMotionType(x.name) && BulkOnvif.DescribesItem(x, BulkOnvif.Sensitivity));
				if (motion != null)
					Cell(row, "Motion", Yes, "sensitivity (" + motion.name.Name + ")");
				else
					Cell(row, "Motion", Absent, "no motion sensitivity");
				done(null);
			},
				d => Bulk.Call(s.GetSupportedAnalyticsModules(vac), m => { modules = m; d(null); }, err => { firstError = firstError ?? err; d(err); }),
				d => Bulk.Call(s.GetSupportedRules(vac), x => { rules = x; d(null); }, err => { firstError = firstError ?? err; d(err); }));
		}

		public override FrameworkElement CreateEditor() {
			return new BulkForm()
				.Note("A camera can list a feature and still refuse it. A ✓ here means the read worked, which is " +
					"what the other tabs need. Use Copy table to paste the results into a spreadsheet.")
				.Build();
		}

		public override string PrepareApply(IList<BulkRow> targets) { return "This tab only reads."; }
		public override string Describe() { return string.Empty; }
		public override IDisposable Apply(BulkRow row, Action<string, Exception> done) {
			done(null, new NotSupportedException("This tab only reads."));
			return null;
		}
	}
}
