using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using odm.ui.core;

namespace odm.ui.bulk {

	/// <summary>
	/// Shows the settings of each ONVIF page for many cameras at once, one tab per page,
	/// and applies a change to every ticked camera. Each camera is reached through its own
	/// session, so it uses the login that worked for it.
	/// </summary>
	public partial class BulkEditWindow : Window {
		const string AnyManufacturer = "(any manufacturer)";
		const string AnyModel = "(any model)";

		readonly List<BulkCamera> cameras;
		readonly List<BulkCategory> categories;
		readonly BulkQueue queue = new BulkQueue();

		/// <summary>Opens the window for these devices and waits until it closes.</summary>
		/// <returns>True when the device list should be refreshed: names, logins or passwords changed.</returns>
		public static bool ShowFor(IEnumerable<DeviceDescriptionHolder> devices, Window owner) {
			var win = new BulkEditWindow(devices);
			if (owner != null && owner.IsVisible)
				win.Owner = owner;
			win.ShowDialog();
			return win.NeedsDeviceListRefresh;
		}

		public BulkEditWindow(IEnumerable<DeviceDescriptionHolder> devices) {
			InitializeComponent();

			cameras = devices
				.Where(d => d != null)
				.Select(d => new BulkCamera(d))
				.OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
				.ToList();
			foreach (var camera in cameras)
				camera.PropertyChanged += Camera_PropertyChanged;

			categories = new List<BulkCategory> {
				new CapabilitiesCategory(),
				new IdentificationCategory(),
				new DateTimeCategory(),
				new NetworkCategory(),
				new UsersCategory(),
				new VideoStreamingCategory(),
				new ImagingCategory(),
				new MotionCategory(),
				new OsdCategory(),
				new MaintenanceCategory()
			};
			foreach (var category in categories) {
				var tab = new BulkTab(category, cameras, queue);
				tab.OtherTabsChanged += () => {
					foreach (var other in tabs.Items.OfType<TabItem>().Select(t => t.Content).OfType<BulkTab>().Where(t => t != tab))
						other.Invalidate();
				};
				tabs.Items.Add(new TabItem { Header = category.Title, Content = tab });
			}
			tabs.SelectionChanged += (s, e) => {
				if (e.OriginalSource != tabs) return;	// a DataGrid inside a tab raises this too
				Bulk.Safely(this, Title, LoadSelectedTab);
			};

			btSelectAll.Click += (s, e) => { foreach (var c in cameras) c.IsSelected = true; };
			btSelectNone.Click += (s, e) => { foreach (var c in cameras) c.IsSelected = false; };
			btSelectMatching.Click += (s, e) => Bulk.Safely(this, Title, SelectMatching);
			btConnectionCheck.Click += (s, e) => Bulk.Safely(this, Title, OpenConnectionCheck);
			cbManufacturer.SelectionChanged += (s, e) => FillModels();
			FillManufacturers();
			UpdateSelectionSummary();

			Loaded += (s, e) => Bulk.Safely(this, Title, LoadSelectedTab);
			Closing += (s, e) => {
				foreach (var tab in tabs.Items.OfType<TabItem>().Select(t => t.Content).OfType<BulkTab>())
					tab.CommitEdits();
				bool applying = tabs.Items.OfType<TabItem>().Select(t => t.Content).OfType<BulkTab>().Any(t => t.IsApplying);
				if (applying && MessageBox.Show(this,
						"Changes are still being sent to some cameras. If you close now, the cameras not reached yet keep their old settings.\n\nClose anyway?",
						Title, MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
					e.Cancel = true;
			};
			Closed += (s, e) => queue.Dispose();
		}

		/// <summary>True when the device list should be refreshed after this window closes.</summary>
		public bool NeedsDeviceListRefresh {
			get {
				return categories.Any(c => c.NeedsDeviceListRefresh)
					|| cameras.Any(c => c.StaleReason != null);
			}
		}

		/// <summary>Where connection checks keep their logs.</summary>
		public string CheckLogFolder = ConnectionLog.DefaultFolder;

		/// <summary>In a window of its own that outlives this one, as it may run for days.</summary>
		void OpenConnectionCheck() {
			var ticked = cameras.Where(c => c.IsSelected && c.CanWork).ToList();
			if (ticked.Count == 0) {
				MessageBox.Show(this, "Tick the cameras to check in the Select column first.", "Connection check", MessageBoxButton.OK, MessageBoxImage.Information);
				return;
			}
			new ConnectionCheckWindow(ticked.Select(c => new ConnectionCheckWindow.Target {
				Name = c.Name, Address = c.Address, Device = c.Session.deviceUri, Login = c.Session.credentials }), CheckLogFolder).Show();
		}

		void LoadSelectedTab() {
			var item = tabs.SelectedItem as TabItem;
			if (item == null && tabs.Items.Count > 0) {
				tabs.SelectedIndex = 0;
				item = tabs.SelectedItem as TabItem;
			}
			var tab = item != null ? item.Content as BulkTab : null;
			if (tab != null)
				tab.EnsureLoaded();
		}

		void Camera_PropertyChanged(object sender, PropertyChangedEventArgs e) {
			if (e.PropertyName == "IsSelected" || e.PropertyName == "CanWork")
				UpdateSelectionSummary();
		}

		void UpdateSelectionSummary() {
			int selected = cameras.Count(c => c.IsSelected);
			int working = cameras.Count(c => c.CanWork);
			int offline = cameras.Count - working;
			var text = string.Format("{0} of {1} camera{2} selected", selected, working, working == 1 ? "" : "s");
			if (offline > 0)
				text += string.Format(" · {0} not connected", offline);
			selectionSummary.Text = text;
		}

		void FillManufacturers() {
			cbManufacturer.Items.Clear();
			cbManufacturer.Items.Add(AnyManufacturer);
			foreach (var m in cameras.Select(c => c.Manufacturer).Where(m => m.Length > 0)
					.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(m => m, StringComparer.CurrentCultureIgnoreCase))
				cbManufacturer.Items.Add(m);
			cbManufacturer.SelectedIndex = 0;
			FillModels();
		}

		void FillModels() {
			var manufacturer = cbManufacturer.SelectedItem as string;
			cbModel.Items.Clear();
			cbModel.Items.Add(AnyModel);
			foreach (var m in cameras.Where(c => MatchesManufacturer(c, manufacturer)).Select(c => c.Model)
					.Where(m => m.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)
					.OrderBy(m => m, StringComparer.CurrentCultureIgnoreCase))
				cbModel.Items.Add(m);
			cbModel.SelectedIndex = 0;
		}

		static bool MatchesManufacturer(BulkCamera c, string manufacturer) {
			return manufacturer == null || manufacturer == AnyManufacturer
				|| string.Equals(c.Manufacturer, manufacturer, StringComparison.OrdinalIgnoreCase);
		}

		static bool MatchesModel(BulkCamera c, string model) {
			return model == null || model == AnyModel
				|| string.Equals(c.Model, model, StringComparison.OrdinalIgnoreCase);
		}

		void SelectMatching() {
			var manufacturer = cbManufacturer.SelectedItem as string;
			var model = cbModel.SelectedItem as string;
			foreach (var c in cameras)
				c.IsSelected = MatchesManufacturer(c, manufacturer) && MatchesModel(c, model);
		}
	}
}
