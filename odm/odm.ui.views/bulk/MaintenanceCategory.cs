using System;
using System.Collections.Generic;
using System.Windows;

namespace odm.ui.bulk {

	/// <summary>
	/// Maintenance page: firmware and hardware versions, and rebooting many cameras.
	/// Firmware upgrades and settings restores for many cameras already have their own
	/// batch windows.
	/// </summary>
	public sealed class MaintenanceCategory : BulkCategory {

		public sealed class Row : BulkRow {
			public Row(BulkCamera camera) : base(camera) { }
			public string Firmware { get; internal set; }
			public string Hardware { get; internal set; }
			public string Serial { get; internal set; }
		}

		public override string Title { get { return "Maintenance"; } }
		public override string Hint {
			get {
				return "Firmware and hardware versions as the cameras report them now. To upgrade firmware or restore " +
					"settings on many cameras, use Batch upgrade or Batch restore in the Background tasks window.";
			}
		}

		public override string ApplyLabel { get { return "Reboot selected"; } }
		public override bool IsDisruptive { get { return true; } }
		public override bool ReloadAfterApply { get { return false; } }

		public override BulkRow CreateRow(BulkCamera camera) { return new Row(camera); }

		public override IEnumerable<BulkColumn> Columns {
			get {
				return new[] {
					new BulkColumn("Firmware", "Firmware", 160),
					new BulkColumn("Hardware", "Hardware", 110),
					new BulkColumn("Serial", "Serial", 130)
				};
			}
		}

		public override IDisposable Load(BulkRow r, Action<Exception> done) {
			var row = (Row)r;
			return Bulk.Call(row.Camera.Session.GetDeviceInformation(), info => {
				row.Firmware = info.FirmwareVersion;
				row.Hardware = info.HardwareId;
				row.Serial = info.SerialNumber;
				row.Changed("Firmware");
				row.Changed("Hardware");
				row.Changed("Serial");
				done(null);
			}, done);
		}

		public override FrameworkElement CreateEditor() {
			return new BulkForm()
				.Note("Reboot selected restarts every selected camera. Video stops until each one is back, " +
					"usually within a minute or two.")
				.Build();
		}

		public override string PrepareApply(IList<BulkRow> targets) { return null; }

		public override string Describe() { return "reboot the selected cameras"; }

		public override IDisposable Apply(BulkRow r, Action<string, Exception> done) {
			return Bulk.Call(r.Camera.Session.SystemReboot(), message => {
				done(string.IsNullOrEmpty(message) ? "Rebooting" : "Rebooting: " + message, null);
			}, err => done(null, err));
		}
	}
}
