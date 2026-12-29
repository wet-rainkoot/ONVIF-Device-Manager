using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Reactive.Disposables;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using odm.core;
using Onvif = onvif.services;

namespace odm.ui.bulk {

	/// <summary>
	/// Every overlay on one camera's video source: change its text, format, size or position,
	/// add one, or remove one. Each Save or Remove goes to the camera at once.
	/// </summary>
	public sealed class OsdEditorWindow : Window {

		public sealed class Item {
			public Item(Onvif.OsdConfig osd, bool isNew) { Osd = osd; IsNew = isNew; }
			public Onvif.OsdConfig Osd { get; private set; }
			public bool IsNew { get; private set; }
			public string Kind {
				get {
					var kind = Osd.IsPlainText ? "Text" : Osd.IsDateOrTime ? "Date and time" : Osd.Type;
					return IsNew ? kind + " (new)" : kind;
				}
			}
			public string Content { get { return Osd.IsPlainText ? Osd.PlainText : Osd.IsDateOrTime ? OsdRules.DescribeDate(Osd) : string.Empty; } }
			public string Position { get { return OsdRules.DescribePosition(Osd); } }
			public string FontSize { get { return Osd.FontSize != null ? Osd.FontSize.ToString() : string.Empty; } }
		}

		static readonly string[] DateTypes = { "DateAndTime", "Date", "Time" };

		readonly INvtSession session;
		readonly string vsc;
		readonly ObservableCollection<Item> items = new ObservableCollection<Item>();
		readonly SerialDisposable call = new SerialDisposable();
		Onvif.OsdOptions options;
		bool changed;
		bool filling;

		readonly DataGrid grid;
		readonly GroupBox form;
		readonly Button addText, addDate, save, remove;
		readonly TextBox text, x, y, fontSize;
		readonly ComboBox dateType, dateFormat, timeFormat, position;
		readonly StackPanel textRow, dateRow;
		readonly TextBlock status;

		/// <summary>Opens the editor and waits until it closes. Returns true when something was changed.</summary>
		public static bool ShowFor(INvtSession session, string videoSourceConfigurationToken, string cameraName, Window owner) {
			var win = new OsdEditorWindow(session, videoSourceConfigurationToken, cameraName);
			if (owner != null && owner.IsVisible) win.Owner = owner;
			win.ShowDialog();
			return win.changed;
		}

		public OsdEditorWindow(INvtSession session, string videoSourceConfigurationToken, string cameraName) {
			this.session = session;
			vsc = videoSourceConfigurationToken;
			Title = "On-screen display: " + cameraName;
			Width = 760;
			Height = 480;
			MinWidth = 640;
			MinHeight = 380;
			WindowStartupLocation = WindowStartupLocation.CenterOwner;
			ShowInTaskbar = false;

			addText = MakeButton("Add text", () => Add(new Onvif.OsdConfig { TextType = "Plain", PlainText = string.Empty }, "UpperLeft"));
			addDate = MakeButton("Add date and time", () => Add(new Onvif.OsdConfig { TextType = "DateAndTime" }, "UpperRight"));
			save = MakeButton("Save", Save);
			save.FontWeight = FontWeights.SemiBold;
			remove = MakeButton("Remove", Remove);
			var reload = MakeButton("Reload", () => Read(null));

			grid = new DataGrid {
				AutoGenerateColumns = false, IsReadOnly = true, CanUserAddRows = false, CanUserResizeRows = false,
				SelectionMode = DataGridSelectionMode.Single, HeadersVisibility = DataGridHeadersVisibility.Column,
				GridLinesVisibility = DataGridGridLinesVisibility.Horizontal, HorizontalGridLinesBrush = Brushes.Gainsboro,
				ItemsSource = items
			};
			foreach (var c in new[] { new { h = "Overlay", p = "Kind", w = 130.0 }, new { h = "Shows", p = "Content", w = 280.0 },
					new { h = "Position", p = "Position", w = 160.0 }, new { h = "Font size", p = "FontSize", w = 70.0 } })
				grid.Columns.Add(new DataGridTextColumn { Header = c.h, Binding = new Binding(c.p) { Mode = BindingMode.OneWay }, Width = c.w });
			grid.SelectionChanged += (s, e) => FillForm();

			text = BulkForm.Text(360);
			dateType = new ComboBox { Width = 120 };
			foreach (var t in new[] { "Date and time", "Date", "Time" }) dateType.Items.Add(t);
			dateFormat = OsdCategory.Formats(OsdCategory.DateFormats, "Empty lets the camera choose");
			timeFormat = OsdCategory.Formats(OsdCategory.TimeFormats, "Empty lets the camera choose");
			position = new ComboBox { Width = 120 };
			foreach (var c in OsdRules.CornerLabels) position.Items.Add(c);
			position.Items.Add("Custom");
			position.SelectionChanged += (s, e) => PositionPicked();
			x = BulkForm.Text(55, "-1 is the left edge, 1 the right edge");
			y = BulkForm.Text(55, "-1 is the bottom edge, 1 the top edge");
			fontSize = BulkForm.Text(50, "Empty lets the camera choose");

			textRow = BulkForm.Horizontal(new TextBlock { Text = "Text", Width = 60 }, text);
			dateRow = BulkForm.Horizontal(new TextBlock { Text = "Show", Width = 60 }, dateType, new TextBlock { Text = "Date" }, dateFormat, new TextBlock { Text = "Time" }, timeFormat);
			var placeRow = BulkForm.Horizontal(new TextBlock { Text = "Position", Width = 60 }, position,
				new TextBlock { Text = "X" }, x, new TextBlock { Text = "Y" }, y, new TextBlock { Text = "Font size" }, fontSize);
			var fields = new StackPanel();
			foreach (var r in new[] { textRow, dateRow, placeRow, BulkForm.Horizontal(save, remove) }) {
				r.Margin = new Thickness(0, 3, 0, 3);
				fields.Children.Add(r);
			}
			form = new GroupBox { Header = "Selected overlay", Padding = new Thickness(6), Content = fields, Margin = new Thickness(0, 6, 0, 0) };
			status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 6, 2, 0) };

			var top = BulkForm.Horizontal(addText, addDate, reload);
			top.Margin = new Thickness(0, 0, 0, 6);
			var root = new DockPanel { Margin = new Thickness(8) };
			DockPanel.SetDock(top, Dock.Top);
			DockPanel.SetDock(status, Dock.Bottom);
			DockPanel.SetDock(form, Dock.Bottom);
			root.Children.Add(top);
			root.Children.Add(status);
			root.Children.Add(form);
			root.Children.Add(grid);
			Content = root;

			FillForm();
			Loaded += (s, e) => Bulk.Safely(this, Title, () => Read(null));
			Closed += (s, e) => call.Dispose();
		}

		public IList<Item> Items { get { return items; } }
		public string Status { get { return status.Text; } }

		Button MakeButton(string label, Action action) {
			var b = new Button { Content = label, Padding = new Thickness(12, 2, 12, 2) };
			b.Click += (s, e) => Bulk.Safely(this, Title, action);
			return b;
		}

		Item Selected { get { return grid.SelectedItem as Item; } }

		void Say(string message, Brush color) { status.Text = message; status.Foreground = color; }

		void Busy(string message) {
			IsEnabled = false;
			Say(message, Brushes.Gray);
		}

		void Fail(string prefix, Exception err) {
			IsEnabled = true;
			Say(prefix + Bulk.Describe(err), Brushes.Firebrick);
		}

		/// <summary>Reads the camera's overlays; message is shown once they are in, for the change that caused it.</summary>
		void Read(string message) {
			var token = Selected != null ? Selected.Osd.Token : null;
			Busy("Reading…");
			call.Disposable = OsdCategory.ReadOsds(session, vsc, (osds, o) => {
				options = o;
				items.Clear();
				foreach (var osd in osds) items.Add(new Item(osd, false));
				grid.SelectedItem = items.FirstOrDefault(i => i.Osd.Token == token) ?? items.FirstOrDefault();
				IsEnabled = true;
				FillForm();
				var count = string.Format("{0} overlay{1}{2}", osds.Length, osds.Length == 1 ? "" : "s",
					o != null && o.MaxTotal != null ? string.Format("; the camera allows up to {0}", o.MaxTotal) : "");
				Say(message != null ? message + " " + count + "." : count + ".", message != null ? Brushes.DarkGreen : Brushes.DimGray);
			}, err => Fail("Could not read the overlays: ", err));
		}

		void Add(Onvif.OsdConfig osd, string corner) {
			var problem = OsdRules.CheckTextType(osd.TextType, options)
				?? (OsdRules.RoomFor(osd.TextType, items.Select(i => i.Osd).ToList(), options) ? null : "The camera allows no more overlays of this kind. Remove one first.");
			osd.Token = string.Empty;
			osd.VideoSourceConfigurationToken = vsc;
			osd.Type = "Text";
			problem = problem ?? OsdRules.PlaceAt(osd, corner, options);
			if (problem != null) {
				Say(problem, Brushes.Firebrick);
				return;
			}
			var item = new Item(osd, true);
			items.Add(item);
			grid.SelectedItem = item;
			grid.ScrollIntoView(item);
			Say("Fill in the new overlay, then press Save.", Brushes.DimGray);
			if (osd.IsPlainText) text.Focus();
		}

		void FillForm() {
			var item = Selected;
			form.IsEnabled = item != null;
			textRow.Visibility = item != null && item.Osd.IsPlainText ? Visibility.Visible : Visibility.Collapsed;
			dateRow.Visibility = item != null && item.Osd.IsDateOrTime ? Visibility.Visible : Visibility.Collapsed;
			if (item == null) return;
			var osd = item.Osd;
			filling = true;
			text.Text = osd.PlainText ?? string.Empty;
			dateType.SelectedIndex = Math.Max(0, System.Array.IndexOf(DateTypes, osd.TextType));
			dateFormat.Text = osd.DateFormat ?? string.Empty;
			timeFormat.Text = osd.TimeFormat ?? string.Empty;
			int corner = System.Array.FindIndex(OsdRules.Corners, c => string.Equals(c, osd.Position, StringComparison.OrdinalIgnoreCase));
			position.SelectedIndex = corner >= 0 ? corner : OsdRules.Corners.Length;
			x.Text = osd.X != null ? osd.X.Value.ToString("0.###", CultureInfo.CurrentCulture) : string.Empty;
			y.Text = osd.Y != null ? osd.Y.Value.ToString("0.###", CultureInfo.CurrentCulture) : string.Empty;
			x.IsEnabled = y.IsEnabled = corner < 0;
			fontSize.Text = osd.FontSize != null ? osd.FontSize.ToString() : string.Empty;
			filling = false;
		}

		/// <summary>Picking a corner shows where it is, so it can be fine-tuned as a custom position.</summary>
		void PositionPicked() {
			if (filling || position.SelectedIndex < 0) return;
			bool custom = position.SelectedIndex >= OsdRules.Corners.Length;
			x.IsEnabled = y.IsEnabled = custom;
			if (custom) return;
			double cx, cy;
			OsdRules.CornerCoordinates(OsdRules.Corners[position.SelectedIndex], out cx, out cy);
			x.Text = cx.ToString("0.###", CultureInfo.CurrentCulture);
			y.Text = cy.ToString("0.###", CultureInfo.CurrentCulture);
		}

		/// <summary>The selected overlay with the form's values, or why it can't be saved.</summary>
		string ReadForm(Item item, out Onvif.OsdConfig osd) {
			osd = item.Osd.Copy();
			if (osd.IsPlainText) {
				osd.PlainText = text.Text.Trim();
				if (osd.PlainText.Length == 0) return "Enter the text to show, or press Remove to take the overlay off.";
			}
			if (osd.IsDateOrTime) {
				osd.TextType = DateTypes[Math.Max(0, dateType.SelectedIndex)];
				osd.DateFormat = osd.TextType == "Time" ? null : NullIfEmpty(dateFormat.Text);
				osd.TimeFormat = osd.TextType == "Date" ? null : NullIfEmpty(timeFormat.Text);
			}
			int? size;
			var problem = BulkInput.OptionalInt(fontSize, "Font size", 1, 500, out size);
			if (problem != null) return problem;
			osd.FontSize = size;
			if (position.SelectedIndex < OsdRules.Corners.Length)
				return OsdRules.PlaceAt(osd, OsdRules.Corners[position.SelectedIndex], options);
			float? cx, cy;
			problem = BulkInput.OptionalFloat(x, "X", out cx) ?? BulkInput.OptionalFloat(y, "Y", out cy);
			if (problem != null) return problem;
			BulkInput.OptionalFloat(y, "Y", out cy);
			if (cx == null || cy == null || Math.Abs(cx.Value) > 1 || Math.Abs(cy.Value) > 1)
				return "X and Y must be between -1 and 1: X from left to right, Y from bottom to top.";
			osd.Position = OsdRules.Custom;
			// Rounding through the text box must not move an overlay whose position wasn't touched.
			if (osd.X == null || Math.Abs(osd.X.Value - cx.Value) > 0.0006) osd.X = Math.Round(cx.Value, 4);
			if (osd.Y == null || Math.Abs(osd.Y.Value - cy.Value) > 0.0006) osd.Y = Math.Round(cy.Value, 4);
			return null;
		}

		static string NullIfEmpty(string s) { s = (s ?? string.Empty).Trim(); return s.Length > 0 ? s : null; }

		void Save() {
			var item = Selected;
			if (item == null) return;
			Onvif.OsdConfig osd;
			var problem = ReadForm(item, out osd);
			if (problem != null) {
				Say(problem, Brushes.Firebrick);
				return;
			}
			Busy("Saving…");
			if (item.IsNew)
				call.Disposable = Bulk.Call(session.CreateOSD(osd), _ => Done("Added."), err => Fail("Not added: ", err));
			else
				call.Disposable = Bulk.Call(session.SetOSD(osd), _ => Done("Saved."), err => Fail("Not saved: ", err));
		}

		void Remove() {
			var item = Selected;
			if (item == null) return;
			if (item.IsNew) {
				items.Remove(item);
				Say("The new overlay was dropped; nothing was sent to the camera.", Brushes.DimGray);
				return;
			}
			var name = item.Osd.IsPlainText ? "\"" + item.Osd.PlainText + "\"" : item.Kind.ToLowerInvariant();
			if (MessageBox.Show(this, "Remove the overlay " + name + " from the camera's video?", Title,
					MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
				return;
			Busy("Removing…");
			call.Disposable = Bulk.Call(session.DeleteOSD(item.Osd.Token), _ => Done("Removed."), err => Fail("Not removed: ", err));
		}

		void Done(string message) {
			changed = true;
			Read(message);
		}
	}
}
