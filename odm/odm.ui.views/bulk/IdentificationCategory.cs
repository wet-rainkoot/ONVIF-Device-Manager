using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using odm.infra;
using odm.models;
using onvif.utils;

namespace odm.ui.bulk {

	/// <summary>
	/// Identification page: name and location (editable per camera, or one location for all),
	/// with serial, hardware, MAC and IP for reference.
	/// </summary>
	public sealed class IdentificationCategory : BulkCategory {

		public sealed class Row : BulkRow {
			public Row(BulkCamera camera) : base(camera) { }

			internal IChangeTrackable<IIdentificationModel> Model;
			internal string LoadedName;
			internal string LoadedLocation;

			string name;
			public string Name { get { return name; } set { Set(ref name, value, "Name"); } }
			string location;
			public string Location { get { return location; } set { Set(ref location, value, "Location"); } }
			public string Serial { get; internal set; }
			public string Hardware { get; internal set; }
			public string Mac { get; internal set; }
			public string Ip { get; internal set; }
		}

		TextBox bulkLocation;

		public override string Title { get { return "Identification"; } }
		public override string Hint {
			get {
				return "Name and location as the cameras report them. Edit the Name or Location cells to rename " +
					"cameras one by one, or enter one location below for every selected camera. New names show " +
					"in the device list after it refreshes.";
			}
		}

		public override BulkRow CreateRow(BulkCamera camera) { return new Row(camera); }

		public override IEnumerable<BulkColumn> Columns {
			get {
				return new[] {
					new BulkColumn("Name", "Name", 150, editable: true),
					new BulkColumn("Location", "Location", 150, editable: true),
					new BulkColumn("Firmware", "Camera.Firmware", 110),
					new BulkColumn("Serial", "Serial", 110),
					new BulkColumn("Hardware", "Hardware", 90),
					new BulkColumn("MAC", "Mac", 120),
					new BulkColumn("IP", "Ip", 110)
				};
			}
		}

		public override IDisposable Load(BulkRow r, Action<Exception> done) {
			var row = (Row)r;
			var model = new IdentificationModel();
			return Bulk.Call(new OdmSession(row.Camera.Session).GetIdentity(() => model), m => {
				var o = m.origin;
				row.Model = m;
				row.LoadedName = o.name ?? string.Empty;
				row.LoadedLocation = o.location ?? string.Empty;
				row.Name = row.LoadedName;
				row.Location = row.LoadedLocation;
				row.Serial = o.serial;
				row.Hardware = o.hardware;
				row.Mac = o.mac;
				row.Ip = o.ip;
				foreach (var p in new[] { "Serial", "Hardware", "Mac", "Ip" })
					row.Changed(p);
				done(null);
			}, done);
		}

		public override FrameworkElement CreateEditor() {
			bulkLocation = BulkForm.Text(260, "Leave empty to keep the Location column as it is");
			return new BulkForm()
				.Row("Location for all selected", bulkLocation)
				.Note("Leave it empty to write the Name and Location columns as edited in the grid. " +
					"Only cameras whose name or location actually changes are written.")
				.Build();
		}

		string BulkLocation { get { return (bulkLocation.Text ?? string.Empty).Trim(); } }

		public override string PrepareApply(IList<BulkRow> targets) {
			bool anyChange = targets.Cast<Row>().Any(r => r.Model != null &&
				(Clean(r.Name) != r.LoadedName || TargetLocation(r) != r.LoadedLocation));
			if (!anyChange)
				return "Nothing to change on the selected cameras. Edit a Name or Location cell, or enter a location for all of them.";
			if (targets.Cast<Row>().Any(r => r.Model != null && Clean(r.Name).Length == 0))
				return "A selected camera has an empty name. Every camera needs a name.";
			return null;
		}

		public override string Describe() {
			return BulkLocation.Length > 0
				? string.Format("write the edited names and set the location to \"{0}\"", BulkLocation)
				: "write the edited names and locations";
		}

		static string Clean(string s) { return (s ?? string.Empty).Trim(); }

		string TargetLocation(Row r) {
			return BulkLocation.Length > 0 ? BulkLocation : Clean(r.Location);
		}

		public override IDisposable Apply(BulkRow r, Action<string, Exception> done) {
			var row = (Row)r;
			if (row.Model == null) {
				done(null, new Exception("Not read yet. Press Reload, then try again."));
				return null;
			}
			var newName = Clean(row.Name);
			var newLocation = TargetLocation(row);
			if (newName == row.LoadedName && newLocation == row.LoadedLocation) {
				done("No change", null);
				return null;
			}
			row.Model.current.name = newName;
			row.Model.current.location = newLocation;
			return Bulk.Call(new OdmSession(row.Camera.Session).SetIdentity(row.Model), _ => {
				NeedsDeviceListRefresh = true;
				done(null, null);
			}, err => done(null, err));
		}
	}
}
