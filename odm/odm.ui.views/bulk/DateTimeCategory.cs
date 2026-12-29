using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reactive.Disposables;
using System.Windows;
using System.Windows.Controls;
using odm.ui.activities;
using utils;
using Onvif = onvif.services;

namespace odm.ui.bulk {

	/// <summary>
	/// Date/Time page: each camera's time zone, daylight saving, clock mode and clock offset;
	/// sets the time zone on many cameras and, optionally, their clock or time server.
	/// Sends the same SetSystemDateAndTime the single-camera page sends.
	/// </summary>
	public sealed class DateTimeCategory : BulkCategory {

		public sealed class Row : BulkRow {
			public Row(BulkCamera camera) : base(camera) { }

			/// <summary>GetSystemDateAndTime succeeded, so IsNtp and DeviceUtc are known.</summary>
			internal bool TimeRead;
			internal bool IsNtp;
			internal bool DstOn;
			internal System.DateTime? DeviceUtc;
			internal System.DateTime LoadedAtUtc;

			string timeZone;
			public string TimeZone { get { return timeZone; } set { Set(ref timeZone, value, "TimeZone"); } }
			public string Dst { get; internal set; }
			public string Mode { get; internal set; }
			public string DeviceTime { get; internal set; }
			public string ClockOffset { get; internal set; }
			public string TimeServers { get; internal set; }
		}

		enum ClockAction { Keep, SyncToPc, UseNtp }

		ComboBox timeZones;
		CheckBox daylightSaving;
		RadioButton keepClock, syncToPc, useNtp;
		TextBox ntpServer;

		// Validated by PrepareApply, used by Apply.
		string tzString;
		string tzLabel;
		bool dst;
		ClockAction clock;
		List<string> ntpServers;

		public override string Title { get { return "Date & time"; } }
		public override string Hint {
			get {
				return "Each camera's time zone, daylight saving and clock. Clock offset is the camera's clock " +
					"minus this PC's when it was read. Double-click a Time zone cell to change that camera; it saves when you " +
					"press Enter or leave the cell (Esc cancels). To change many, choose or type a time zone below.";
			}
		}

		public override BulkRow CreateRow(BulkCamera camera) { return new Row(camera); }

		public override IEnumerable<BulkColumn> Columns {
			get {
				return new[] {
					new BulkColumn("Time zone", "TimeZone", 300, editable: true),
					new BulkColumn("DST", "Dst", 45),
					new BulkColumn("Clock", "Mode", 60),
					new BulkColumn("Camera time", "DeviceTime", 135),
					new BulkColumn("Clock offset", "ClockOffset", 90),
					new BulkColumn("Time servers", "TimeServers", 150)
				};
			}
		}

		public override IDisposable Load(BulkRow r, Action<Exception> done) {
			var row = (Row)r;
			var session = row.Camera.Session;
			return Bulk.All(done,
				partDone => Bulk.Call(session.GetSystemDateAndTime(), info => {
					row.LoadedAtUtc = System.DateTime.UtcNow;
					row.TimeRead = true;
					row.IsNtp = info.dateTimeType == Onvif.SetDateTimeType.ntp;
					row.DstOn = info.daylightSavings;
					row.TimeZone = info.timeZone != null ? info.timeZone.tz : string.Empty;
					row.Dst = info.daylightSavings ? "On" : "Off";
					row.Mode = row.IsNtp ? "NTP" : "Manual";
					row.DeviceUtc = Onvif.DateTimeExtensions.ToSystemDateTime(info.utcDateTime, DateTimeKind.Utc);
					var local = Onvif.DateTimeExtensions.ToSystemDateTime(info.localDateTime);
					if (local != null)
						row.DeviceTime = local.Value.ToString("yyyy-MM-dd HH:mm:ss");
					else if (row.DeviceUtc != null)
						row.DeviceTime = row.DeviceUtc.Value.ToString("yyyy-MM-dd HH:mm:ss") + " UTC";
					else
						row.DeviceTime = string.Empty;
					row.ClockOffset = row.DeviceUtc != null ? BulkFormat.ClockOffset(row.DeviceUtc.Value - row.LoadedAtUtc) : string.Empty;
					foreach (var p in new[] { "Dst", "Mode", "DeviceTime", "ClockOffset" })
						row.Changed(p);
					partDone(null);
				}, partDone),
				partDone => Bulk.Call(session.GetNTP(), ntp => {
					row.TimeServers = BulkFormat.TimeServers(ntp);
					row.Changed("TimeServers");
					partDone(null);
				}, partDone));
		}

		public override FrameworkElement CreateEditor() {
			timeZones = new ComboBox { Width = 420, IsEditable = true, IsTextSearchEnabled = true,
				ToolTip = "Pick a time zone, or type a POSIX time zone string such as EST5EDT,M3.2.0,M11.1.0" };
			var system = TimeZoneViewModel.GetSystemTimeZones();
			foreach (var tz in system)
				timeZones.Items.Add(tz);
			var custom = TimeZoneViewModel.GetManualTimeZones(
				Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "custom-time-zones.xml"));
			if (custom.Length > 0) {
				timeZones.Items.Add(new Separator());
				foreach (var tz in custom)
					timeZones.Items.Add(tz);
			}
			// Start on this PC's time zone: the usual target.
			var local = system.FirstOrDefault(tz => tz.displayName == TimeZoneInfo.Local.DisplayName);
			if (local != null)
				timeZones.SelectedItem = local;

			daylightSaving = new CheckBox { Content = "Apply daylight saving time where the time zone has it", IsChecked = true };
			keepClock = new RadioButton { GroupName = "bulkClock", Content = "Keep each camera's clock setting (NTP or manual)", IsChecked = true };
			syncToPc = new RadioButton { GroupName = "bulkClock", Content = "Set the clocks to this PC's time" };
			useNtp = new RadioButton { GroupName = "bulkClock", Content = "Use a time server (NTP)" };
			ntpServer = BulkForm.Text(220, "Optional: a time server for every selected camera, such as pool.ntp.org. Empty keeps each camera's server.");
			ntpServer.IsEnabled = false;
			useNtp.Checked += (s, e) => ntpServer.IsEnabled = true;
			useNtp.Unchecked += (s, e) => ntpServer.IsEnabled = false;

			var clockChoices = new StackPanel();
			clockChoices.Children.Add(keepClock);
			clockChoices.Children.Add(syncToPc);
			clockChoices.Children.Add(BulkForm.Horizontal(useNtp, new TextBlock { Text = "Server (optional)" }, ntpServer));

			return new BulkForm()
				.Row("Time zone", timeZones)
				.Row(null, daylightSaving)
				.Row("Clock", clockChoices)
				.Build();
		}

		public override string PrepareApply(IList<BulkRow> targets) {
			var selected = timeZones.SelectedItem as TimeZoneViewModel;
			var typed = (timeZones.Text ?? string.Empty).Trim();
			if (selected != null && selected.ToString() == typed) {
				tzString = selected.originalString ?? (selected.posixTz != null ? selected.posixTz.Format() : null);
				tzLabel = string.Format("{0} ({1})", selected.displayName, tzString);
			} else if (typed.Length > 0) {
				if (PosixTz.TryParse(typed) == null)
					return string.Format("\"{0}\" is not a time zone ODM recognises. Pick one from the list, or type a POSIX time zone such as {1}.", typed, Example);
				tzString = typed;
				tzLabel = typed;
			} else {
				tzString = null;
			}
			if (string.IsNullOrEmpty(tzString))
				return "Choose a time zone.";
			dst = daylightSaving.IsChecked == true;
			clock = useNtp.IsChecked == true ? ClockAction.UseNtp
				: syncToPc.IsChecked == true ? ClockAction.SyncToPc
				: ClockAction.Keep;
			ntpServers = clock == ClockAction.UseNtp ? BulkInput.List(ntpServer.Text) : new List<string>();
			return null;
		}

		public override string Describe() {
			var text = string.Format("set the time zone to {0}, daylight saving {1}", tzLabel, dst ? "on" : "off");
			switch (clock) {
				case ClockAction.SyncToPc:
					return text + ", and set the clocks to this PC's time";
				case ClockAction.UseNtp:
					return ntpServers.Count > 0
						? text + ", and use the time server " + string.Join(", ", ntpServers.ToArray())
						: text + ", and switch the clocks to NTP";
				default:
					return text;
			}
		}

		const string Example = "CST6CDT,M3.2.0,M11.1.0";

		public override string CheckCell(BulkRow row, string path, string text) {
			return PosixTz.TryParse(text) != null ? null : string.Format("\"{0}\" is not a POSIX time zone such as {1}", text, Example);
		}

		public override IDisposable SaveCell(BulkRow row, string path, string text, Action<string, Exception> done) {
			return SetZoneOnly((Row)row, text, ((Row)row).DstOn, done);
		}

		public override IDisposable Apply(BulkRow r, Action<string, Exception> done) {
			var row = (Row)r;
			var session = row.Camera.Session;
			var tz = new Onvif.TimeZone { tz = tzString };
			Action<Exception> fail = err => done(null, err);
			switch (clock) {
				case ClockAction.SyncToPc:
					return Bulk.Call(session.SetSystemDateAndTime(Onvif.SetDateTimeType.manual, dst, tz, ToOnvif(System.DateTime.UtcNow)),
						_ => done(null, null), fail);
				case ClockAction.UseNtp:
					if (ntpServers.Count == 0)
						return Bulk.Call(session.SetSystemDateAndTime(Onvif.SetDateTimeType.ntp, dst, tz, null),
							_ => done(null, null), fail);
					var chain = new SerialDisposable();
					chain.Disposable = Bulk.Call(session.SetNTP(false, ntpServers.Select(BulkFormat.ToNetworkHost).ToArray()), _ => {
						chain.Disposable = Bulk.Call(session.SetSystemDateAndTime(Onvif.SetDateTimeType.ntp, dst, tz, null),
							__ => done(null, null), fail);
					}, fail);
					return chain;
				default:
					return SetZoneOnly(row, tzString, dst, done);
			}
		}

		/// <summary>Changes the time zone and keeps the camera's clock setting, NTP or manual.</summary>
		static IDisposable SetZoneOnly(Row row, string zone, bool daylightSaving, Action<string, Exception> done) {
			var session = row.Camera.Session;
			var tz = new Onvif.TimeZone { tz = zone };
			Action<Exception> fail = err => done(null, err);
			if (!row.TimeRead) {
				done(null, new Exception("Its clock setting couldn't be read, so it is unknown. Press Reload, then try again."));
				return null;
			}
			if (row.IsNtp)
				return Bulk.Call(session.SetSystemDateAndTime(Onvif.SetDateTimeType.ntp, daylightSaving, tz, null),
					_ => done(null, null), fail);
			// Manual clock: send the camera's own time back, moved on by the time since it was read.
			var utc = row.DeviceUtc != null
				? row.DeviceUtc.Value + (System.DateTime.UtcNow - row.LoadedAtUtc)
				: System.DateTime.UtcNow;
			return Bulk.Call(session.SetSystemDateAndTime(Onvif.SetDateTimeType.manual, daylightSaving, tz, ToOnvif(utc)),
				_ => done(row.DeviceUtc != null ? null : "Applied (camera time was unknown, so it was set to this PC's)", null), fail);
		}

		static Onvif.DateTime ToOnvif(System.DateTime utc) {
			return new Onvif.DateTime {
				date = new Onvif.Date { year = utc.Year, month = utc.Month, day = utc.Day },
				time = new Onvif.Time { hour = utc.Hour, minute = utc.Minute, second = utc.Second }
			};
		}
	}
}
