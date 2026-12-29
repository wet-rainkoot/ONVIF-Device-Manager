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
				return "Name and location as the cameras report them. Double-click a Name or Location cell to change that " +
					"camera; it saves when you press Enter or leave the cell (Esc cancels). To give many cameras one " +
					"location, use the box below. New names show in the device list after it refreshes.";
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
			bulkLocation = BulkForm.Text(260);
			return new BulkForm()
				.Row("Location for all selected", bulkLocation)
				.Note("Goes to every ticked camera. Names and single locations are edited in the grid instead.")
				.Build();
		}

		string BulkLocation { get { return (bulkLocation.Text ?? string.Empty).Trim(); } }

		public override string PrepareApply(IList<BulkRow> targets) {
			return BulkLocation.Length > 0 ? null
				: "Enter the location for the ticked cameras. Edited Name and Location cells are already saved.";
		}

		public override string Describe() {
			return string.Format("set the location to \"{0}\"", BulkLocation);
		}

		public override string CheckCell(BulkRow r, string path, string text) {
			return path == "Name" && text.Length == 0 ? "every camera needs a name" : null;
		}

		public override IDisposable SaveCell(BulkRow r, string path, string text, Action<string, Exception> done) {
			var row = (Row)r;
			return Write(row, path == "Name" ? text : row.LoadedName, path == "Location" ? text : row.LoadedLocation, done);
		}

		public override IDisposable Apply(BulkRow r, Action<string, Exception> done) {
			var row = (Row)r;
			return Write(row, row.LoadedName, BulkLocation, done);
		}

		IDisposable Write(Row row, string newName, string newLocation, Action<string, Exception> done) {
			if (row.Model == null) {
				done(null, new Exception("Not read yet. Press Reload, then try again."));
				return null;
			}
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
