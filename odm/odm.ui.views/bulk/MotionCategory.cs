using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reactive.Disposables;
using System.Windows;
using System.Windows.Controls;
using Onvif = onvif.services;

namespace odm.ui.bulk {

	/// <summary>
	/// Motion detection settings set through ONVIF analytics: the sensitivity of the motion
	/// module or rule on profile 1 (tt:CellMotionEngine, or any motion config with a
	/// Sensitivity setting), and the alarm delays of the motion rule where it has them.
	/// The camera's config is sent back whole with only those values changed, as the
	/// single-camera Analytics page does.
	/// </summary>
	public sealed class MotionCategory : BulkCategory {

		public sealed class Row : BulkRow {
			public Row(BulkCamera camera) : base(camera) { }
			public string Setting { get; internal set; }
			public string Sensitivity { get; internal set; }
			public string AlarmOnDelay { get; internal set; }
			public string AlarmOffDelay { get; internal set; }
		}

		const string AlarmOn = "AlarmOnDelay";
		const string AlarmOff = "AlarmOffDelay";

		TextBox sensitivity, alarmOnDelay, alarmOffDelay;
		int? newSensitivity, newAlarmOn, newAlarmOff;

		public override string Title { get { return "Motion"; } }
		public override string Hint {
			get {
				return "Motion detection settings the cameras expose over ONVIF analytics, on profile 1. Cameras that " +
					"only report motion events, without settings, show as Not offered. The Capabilities tab shows " +
					"which cameras have them.";
			}
		}

		public override BulkRow CreateRow(BulkCamera camera) { return new Row(camera); }

		public override IEnumerable<BulkColumn> Columns {
			get {
				return new[] {
					new BulkColumn("Motion setting", "Setting", 200),
					new BulkColumn("Sensitivity", "Sensitivity", 75),
					new BulkColumn("Alarm on delay ms", "AlarmOnDelay", 110),
					new BulkColumn("Alarm off delay ms", "AlarmOffDelay", 110)
				};
			}
		}

		/// <summary>The analytics configs of profile 1, read fresh each time.</summary>
		sealed class MotionConfigs {
			public string Vac;
			public Onvif.Config[] Modules;
			public Onvif.Config[] Rules;
			/// <summary>The motion module or rule with a sensitivity setting.</summary>
			public Onvif.Config Target;
			public bool TargetIsRule;
			/// <summary>The motion rule, for its alarm delays (may be null).</summary>
			public Onvif.Config Rule;
		}

		static IDisposable ReadConfigs(BulkRow row, Action<MotionConfigs> next, Action<Exception> fail) {
			var s = row.Camera.Session;
			var chain = new SerialDisposable();
			chain.Disposable = Bulk.Call(s.GetProfiles(), profiles => {
				var p = (profiles ?? new Onvif.Profile[0]).FirstOrDefault(x => x != null);
				var vac = p != null && p.videoAnalyticsConfiguration != null ? p.videoAnalyticsConfiguration.token : null;
				if (vac == null) {
					fail(new NotOfferedException("profile 1 has no analytics configuration"));
					return;
				}
				var result = new MotionConfigs { Vac = vac };
				Exception modulesError = null;
				chain.Disposable = Bulk.All(_ => {
					var modules = result.Modules ?? new Onvif.Config[0];
					var rules = result.Rules ?? new Onvif.Config[0];
					result.Target = BulkOnvif.MotionWithSensitivity(modules);
					if (result.Target == null) {
						result.Target = BulkOnvif.MotionWithSensitivity(rules);
						result.TargetIsRule = result.Target != null;
					}
					result.Rule = rules.FirstOrDefault(c => c != null && BulkOnvif.IsMotionType(c.type)
						&& (BulkOnvif.FindItem(c, AlarmOn) != null || BulkOnvif.FindItem(c, AlarmOff) != null));
					if (result.Target == null && result.Rule == null) {
						if (result.Modules == null && result.Rules == null && modulesError != null)
							fail(modulesError);
						else
							fail(new NotOfferedException("no motion module or rule with settings"));
						return;
					}
					next(result);
				},
					d => Bulk.Call(s.GetAnalyticsModules(vac), m => { result.Modules = m; d(null); }, err => { modulesError = err; d(err); }),
					d => Bulk.Call(s.GetRules(vac), r => { result.Rules = r; d(null); }, err => { modulesError = modulesError ?? err; d(err); }));
			}, fail);
			return chain;
		}

		static string Value(Onvif.Config config, string item) {
			var i = BulkOnvif.FindItem(config, item);
			return i != null ? i.value : string.Empty;
		}

		public override IDisposable Load(BulkRow r, Action<Exception> done) {
			var row = (Row)r;
			return ReadConfigs(row, c => {
				row.Setting = c.Target != null
					? string.Format("{0} ({1} \"{2}\")", c.Target.type != null ? c.Target.type.Name : "?", c.TargetIsRule ? "rule" : "module", c.Target.name)
					: string.Format("{0} (rule \"{1}\")", c.Rule.type != null ? c.Rule.type.Name : "?", c.Rule.name);
				row.Sensitivity = c.Target != null ? Value(c.Target, BulkOnvif.Sensitivity) : string.Empty;
				row.AlarmOnDelay = c.Rule != null ? Value(c.Rule, AlarmOn) : string.Empty;
				row.AlarmOffDelay = c.Rule != null ? Value(c.Rule, AlarmOff) : string.Empty;
				foreach (var p in new[] { "Setting", "Sensitivity", "AlarmOnDelay", "AlarmOffDelay" })
					row.Changed(p);
				done(null);
			}, done);
		}

		public override FrameworkElement CreateEditor() {
			sensitivity = BulkForm.Text(60, "Usually 0 to 100; higher detects smaller movements");
			alarmOnDelay = BulkForm.Text(80, "How long motion must last before the alarm starts");
			alarmOffDelay = BulkForm.Text(80, "How long the alarm stays on after motion stops");
			return new BulkForm()
				.Row("Set", BulkForm.Horizontal(
					new TextBlock { Text = "Sensitivity" }, sensitivity,
					new TextBlock { Text = "Alarm on delay ms" }, alarmOnDelay,
					new TextBlock { Text = "Alarm off delay ms" }, alarmOffDelay))
				.Note("Empty fields keep each camera's value. The scale is the camera's own; most use 0 to 100. " +
					"Delays are only set on cameras whose motion rule has them.")
				.Build();
		}

		public override string PrepareApply(IList<BulkRow> targets) {
			var problem = BulkInput.OptionalInt(sensitivity, "Sensitivity", 0, 1000, out newSensitivity)
				?? BulkInput.OptionalInt(alarmOnDelay, "Alarm on delay", 0, 3600000, out newAlarmOn)
				?? BulkInput.OptionalInt(alarmOffDelay, "Alarm off delay", 0, 3600000, out newAlarmOff);
			if (problem != null) return problem;
			if (newSensitivity == null && newAlarmOn == null && newAlarmOff == null)
				return "Nothing to change. Fill in at least one value.";
			return null;
		}

		public override string Describe() {
			var parts = new List<string>();
			if (newSensitivity != null) parts.Add("motion sensitivity " + newSensitivity);
			if (newAlarmOn != null) parts.Add("alarm on delay " + newAlarmOn + " ms");
			if (newAlarmOff != null) parts.Add("alarm off delay " + newAlarmOff + " ms");
			return "set " + string.Join(", ", parts.ToArray());
		}

		static bool SetItem(Onvif.Config config, string item, int? value) {
			if (value == null || config == null) return false;
			var i = BulkOnvif.FindItem(config, item);
			if (i == null) return false;
			i.value = value.Value.ToString(CultureInfo.InvariantCulture);
			return true;
		}

		public override IDisposable Apply(BulkRow r, Action<string, Exception> done) {
			var row = (Row)r;
			var s = row.Camera.Session;
			var chain = new SerialDisposable();
			Action<Exception> fail = err => done(null, err);
			chain.Disposable = ReadConfigs(row, c => {
				var notes = new List<string>();
				bool targetChanged = SetItem(c.Target, BulkOnvif.Sensitivity, newSensitivity);
				if (newSensitivity != null && !targetChanged)
					notes.Add("no sensitivity setting");
				// The delays live on the motion rule, which may be the same config as the target.
				var ruleToChange = c.Rule;
				bool ruleChanged = false;
				if (ruleToChange != null) {
					ruleChanged |= SetItem(ruleToChange, AlarmOn, newAlarmOn);
					ruleChanged |= SetItem(ruleToChange, AlarmOff, newAlarmOff);
				}
				if ((newAlarmOn != null || newAlarmOff != null) && !ruleChanged)
					notes.Add("no alarm delay settings");

				var steps = new List<Func<Action<Exception>, IDisposable>>();
				var modulesToSend = new List<Onvif.Config>();
				var rulesToSend = new List<Onvif.Config>();
				if (targetChanged) (c.TargetIsRule ? rulesToSend : modulesToSend).Add(c.Target);
				if (ruleChanged && !rulesToSend.Contains(ruleToChange)) rulesToSend.Add(ruleToChange);
				if (modulesToSend.Count > 0)
					steps.Add(d => Bulk.Call(s.ModifyAnalyticsModules(c.Vac, modulesToSend.ToArray()), _ => d(null), d));
				if (rulesToSend.Count > 0)
					steps.Add(d => Bulk.Call(s.ModifyRules(c.Vac, rulesToSend.ToArray()), _ => d(null), d));
				if (steps.Count == 0) {
					done(null, new NotOfferedException(string.Join(", ", notes.ToArray())));
					return;
				}
				chain.Disposable = Bulk.Sequence(err => {
					if (err != null) fail(err);
					else done(notes.Count > 0 ? "Applied (" + string.Join("; ", notes.ToArray()) + ")" : null, null);
				}, steps);
			}, fail);
			return chain;
		}
	}
}
