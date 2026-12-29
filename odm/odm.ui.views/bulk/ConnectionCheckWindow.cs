using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;

namespace odm.ui.bulk {

	/// <summary>
	/// Runs a ConnectionMonitor for each camera, shows where each stands, and writes everything
	/// to a log. Made to be left running for hours or days, next to the rest of ODM.
	/// </summary>
	public sealed class ConnectionCheckWindow : Window {

		public sealed class Target {
			public string Name, Address;
			public Uri Device;
			public NetworkCredential Login;
		}

		public sealed class Row : Notifier {
			internal Target Target;
			internal ConnectionMonitor Monitor;
			internal TimeSpan? ClockOffset;
			string status = "", clock = "", login = "", events = "", drops = "", finding = "";
			bool isProblem;
			public string Camera { get { return Target.Name; } }
			public string Address { get { return Target.Address; } }
			public string Status { get { return status; } private set { Set(ref status, value, "Status"); } }
			public string Clock { get { return clock; } private set { Set(ref clock, value, "Clock"); } }
			public string Login { get { return login; } private set { Set(ref login, value, "Login"); } }
			public string Events { get { return events; } private set { Set(ref events, value, "Events"); } }
			public string Drops { get { return drops; } private set { Set(ref drops, value, "Drops"); } }
			public string Finding { get { return finding; } private set { Set(ref finding, value, "Finding"); } }
			public bool IsProblem { get { return isProblem; } private set { Set(ref isProblem, value, "IsProblem"); } }

			internal void Update() {
				if (Monitor == null) return;
				var s = Monitor.Snapshot();
				ClockOffset = s.Offset;
				Status = s.Status;
				Clock = s.Offset != null ? ConnectionMonitor.Offset(s.Offset.Value) : "";
				Login = s.Login;
				Events = s.Events;
				Drops = s.Drops.ToString();
				Finding = s.Finding;
				IsProblem = s.IsProblem || s.Finding.Length > 0;
			}
		}

		public sealed class Line {
			public string Time { get; internal set; }
			public string Camera { get; internal set; }
			public string What { get; internal set; }
			public string Detail { get; internal set; }
			public bool IsProblem { get; internal set; }
		}

		const int LinesShown = 1000;

		readonly List<Row> rows;
		readonly ObservableCollection<Line> lines = new ObservableCollection<Line>();
		readonly string folder;
		readonly ConnectionMonitor.Timing timing;
		readonly DispatcherTimer refresh = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
		readonly Button startStop;
		readonly TextBlock note, hint;
		ConnectionLog log;
		bool closed;

		/// <summary>Asks before stopping a running check.</summary>
		public Func<string, bool> Confirm;

		public ConnectionCheckWindow(IEnumerable<Target> targets, string logFolder, ConnectionMonitor.Timing timing = null) {
			rows = targets.Select(t => new Row { Target = t }).ToList();
			folder = logFolder;
			this.timing = timing;
			Title = "Connection check";
			Width = 1180;
			Height = 640;
			MinWidth = 700;
			MinHeight = 400;
			WindowStartupLocation = WindowStartupLocation.CenterScreen;

			var intro = new TextBlock {
				TextWrapping = TextWrapping.Wrap, Foreground = Brushes.DimGray, Margin = new Thickness(2, 0, 2, 6),
				Text = "Connects to each camera the way recording software does: it logs in with this PC's clock, not the camera's, and keeps an " +
					"event subscription open. Leave it running to catch what goes wrong and when. It judges by this PC's clock, so make sure that is right."
			};
			hint = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.DarkOrange, Margin = new Thickness(2, 0, 2, 6), Visibility = Visibility.Collapsed };
			startStop = new Button { Padding = new Thickness(14, 3, 14, 3), Margin = new Thickness(0, 0, 8, 0), FontWeight = FontWeights.SemiBold };
			startStop.Click += (s, e) => Bulk.Safely(this, Title, () => { if (IsRunning) Stop(); else Start(); });
			var open = new Button { Content = "Open log folder", Padding = new Thickness(14, 3, 14, 3), Margin = new Thickness(0, 0, 12, 0) };
			open.Click += (s, e) => Bulk.Safely(this, Title, () => Process.Start("explorer.exe", "/select,\"" + log.TablePath + "\""));
			note = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Foreground = Brushes.DimGray, TextTrimming = TextTrimming.CharacterEllipsis };
			var bottom = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
			DockPanel.SetDock(startStop, Dock.Left);
			DockPanel.SetDock(open, Dock.Left);
			bottom.Children.Add(startStop);
			bottom.Children.Add(open);
			bottom.Children.Add(note);

			var cameras = MakeGrid(rows, new[] {
				Column("Camera", "Camera", 130), Column("Address", "Address", 105), Column("Status", "Status", 230), Column("Camera's UTC clock", "Clock", 170),
				Column("Login, PC clock", "Login", 100), Column("Events received", "Events", 190), Column("Drops", "Drops", 45), Column("What it means", "Finding", 420) });
			var history = MakeGrid(lines, new[] { Column("Time", "Time", 125), Column("Camera", "Camera", 130), Column("What", "What", 200), Column("Detail", "Detail", 660) });

			var panes = new Grid();
			panes.RowDefinitions.Add(new RowDefinition { Height = new GridLength(2, GridUnitType.Star) });
			panes.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
			panes.RowDefinitions.Add(new RowDefinition { Height = new GridLength(3, GridUnitType.Star) });
			var splitter = new GridSplitter { Height = 6, HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Center, Background = Brushes.Transparent };
			Grid.SetRow(splitter, 1);
			Grid.SetRow(history, 2);
			panes.Children.Add(cameras);
			panes.Children.Add(splitter);
			panes.Children.Add(history);

			var root = new DockPanel { Margin = new Thickness(8) };
			DockPanel.SetDock(intro, Dock.Top);
			DockPanel.SetDock(hint, Dock.Top);
			DockPanel.SetDock(bottom, Dock.Bottom);
			root.Children.Add(intro);
			root.Children.Add(hint);
			root.Children.Add(bottom);
			root.Children.Add(panes);
			Content = root;

			refresh.Tick += (s, e) => UpdateRows();
			Loaded += (s, e) => Bulk.Safely(this, Title, Start);
			Closing += (s, e) => {
				const string question = "The connection check is still running. Stop it and close?";
				if (IsRunning && !(Confirm != null ? Confirm(question)
						: MessageBox.Show(this, question, Title, MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes))
					e.Cancel = true;
			};
			Closed += (s, e) => { closed = true; Stop(); refresh.Stop(); };
		}

		public IList<Row> Rows { get { return rows; } }
		public IList<Line> Lines { get { return lines; } }
		public bool IsRunning { get; private set; }
		public string LogPath { get { return log.TablePath; } }

		static DataGridTextColumn Column(string header, string path, double width) {
			var style = new Style(typeof(TextBlock));
			style.Setters.Add(new Setter(TextBlock.TextWrappingProperty, TextWrapping.Wrap));
			style.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(3, 1, 3, 1)));
			if (path == "Status" || path == "What") {
				var trigger = new DataTrigger { Binding = new Binding("IsProblem"), Value = true };
				trigger.Setters.Add(new Setter(TextBlock.ForegroundProperty, Brushes.Firebrick));
				style.Triggers.Add(trigger);
			}
			return new DataGridTextColumn { Header = header, Binding = new Binding(path) { Mode = BindingMode.OneWay }, Width = width, ElementStyle = style };
		}

		static DataGrid MakeGrid(System.Collections.IEnumerable items, IEnumerable<DataGridColumn> columns) {
			var g = new DataGrid {
				AutoGenerateColumns = false, IsReadOnly = true, CanUserAddRows = false, CanUserResizeRows = false,
				HeadersVisibility = DataGridHeadersVisibility.Column, GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
				HorizontalGridLinesBrush = Brushes.Gainsboro, ClipboardCopyMode = DataGridClipboardCopyMode.IncludeHeader, ItemsSource = items
			};
			foreach (var c in columns) g.Columns.Add(c);
			return g;
		}

		void Start() {
			if (IsRunning) return;
			var own = log = new ConnectionLog(folder);
			IsRunning = true;
			KeepAwake(true);
			foreach (var r in rows) {
				var target = r.Target;
				r.Monitor = new ConnectionMonitor(target.Device, target.Login, e => {	// on the check's thread
					own.Write(target.Name, target.Address, e);
					Dispatcher.BeginInvoke(new Action(() => Show(target.Name, e)));
				}, timing);
			}
			startStop.Content = "Stop";
			note.Text = "Logging to " + log.TablePath + ". This PC stays awake while the check runs.";
			refresh.Start();
			UpdateRows();
		}

		void Stop() {
			if (!IsRunning) return;
			IsRunning = false;
			KeepAwake(false);
			var monitors = rows.Select(r => r.Monitor).ToList();
			var own = log;
			foreach (var m in monitors) m.Dispose();
			// Each check gives its subscription back and logs that it stopped; then the files close.
			new Thread(() => {
				foreach (var m in monitors) m.WaitUntilStopped(15000);
				own.Dispose();
			}) { IsBackground = false, Name = "connection check: closing the log" }.Start();
			startStop.Content = "Start again";
			note.Text = "Stopped. The log is " + own.TablePath;
		}

		void Show(string camera, CheckEntry e) {
			if (closed) return;
			lines.Insert(0, new Line { Time = e.Utc.ToLocalTime().ToString("MM-dd HH:mm:ss"), Camera = camera, What = e.What, Detail = e.Detail, IsProblem = e.IsProblem });
			if (lines.Count > LinesShown) lines.RemoveAt(lines.Count - 1);
		}

		void UpdateRows() {
			foreach (var r in rows) r.Update();
			var offsets = rows.Where(r => r.ClockOffset != null).Select(r => r.ClockOffset.Value.TotalSeconds).ToList();
			bool all = offsets.Count > 1 && offsets.All(o => Math.Abs(o) > 30) && offsets.Max() - offsets.Min() < 10;
			hint.Text = all ? "Every camera differs from this PC by the same amount. Check this PC's clock first." : "";
			hint.Visibility = all ? Visibility.Visible : Visibility.Collapsed;
		}

		// A sleeping PC would look like dropped connections.
		[DllImport("kernel32.dll")]
		static extern uint SetThreadExecutionState(uint flags);
		static void KeepAwake(bool on) { SetThreadExecutionState(on ? 0x80000001u : 0x80000000u); }
	}
}
