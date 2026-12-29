using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using utils;

namespace odm.ui.bulk {

	/// <summary>
	/// The content of one tab: a grid with a row per camera for one category, the category's
	/// editor under it, and the buttons that load and apply.
	/// </summary>
	public sealed class BulkTab : DockPanel {
		readonly BulkCategory category;
		readonly BulkQueue queue;
		readonly ObservableCollection<BulkRow> rows;
		readonly DataGrid grid;
		readonly Button applyButton;
		readonly Button reloadButton;
		readonly TextBlock summary;
		bool loadedOnce;
		bool applying;

		public BulkTab(BulkCategory category, IList<BulkCamera> cameras, BulkQueue queue) {
			this.category = category;
			this.queue = queue;
			rows = new ObservableCollection<BulkRow>(cameras.Select(c => category.CreateRow(c)));
			category.ReloadRequested += Reload;

			var hint = new TextBlock {
				Text = category.Hint,
				TextWrapping = TextWrapping.Wrap,
				Margin = new Thickness(2, 4, 2, 6),
				Foreground = Brushes.DimGray
			};
			SetDock(hint, Dock.Top);
			Children.Add(hint);

			// Under the grid: the category's editor on the left, the actions on the right.
			var bottom = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
			SetDock(bottom, Dock.Bottom);

			var actions = new StackPanel { Orientation = Orientation.Vertical, Margin = new Thickness(8, 6, 0, 0), MinWidth = 150 };
			DockPanel.SetDock(actions, Dock.Right);
			applyButton = new Button { Content = category.ApplyLabel, Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(0, 0, 0, 4), FontWeight = FontWeights.SemiBold };
			applyButton.Click += (s, e) => Bulk.Safely(this, category.Title, Apply);
			if (!category.CanApply)
				applyButton.Visibility = Visibility.Collapsed;
			reloadButton = new Button { Content = "Reload", Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(0, 0, 0, 4), ToolTip = "Read the values from the cameras again" };
			reloadButton.Click += (s, e) => Bulk.Safely(this, category.Title, Reload);
			var selectFailed = new Button { Content = "Select failed", Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(0, 0, 0, 4), ToolTip = "Select only the cameras whose last action on this tab failed, to try them again" };
			selectFailed.Click += (s, e) => Bulk.Safely(this, category.Title, SelectFailed);
			var copy = new Button { Content = "Copy table", Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(0, 0, 0, 4), ToolTip = "Copy every row, with headers, to paste into a spreadsheet" };
			copy.Click += (s, e) => Bulk.Safely(this, category.Title, CopyTable);
			summary = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.DimGray, Margin = new Thickness(0, 4, 0, 0), MaxWidth = 180 };
			actions.Children.Add(applyButton);
			actions.Children.Add(reloadButton);
			actions.Children.Add(selectFailed);
			actions.Children.Add(copy);
			actions.Children.Add(summary);
			bottom.Children.Add(actions);

			var editorBox = new GroupBox { Header = category.EditorHeader, Padding = new Thickness(6), Content = category.CreateEditor() };
			bottom.Children.Add(editorBox);
			Children.Add(bottom);

			grid = CreateGrid();
			Children.Add(grid);
		}

		public BulkCategory Category { get { return category; } }

		/// <summary>An apply is still sending changes to cameras.</summary>
		public bool IsApplying { get { return applying; } }

		DataGrid CreateGrid() {
			var g = new DataGrid {
				AutoGenerateColumns = false,
				CanUserAddRows = false,
				CanUserDeleteRows = false,
				CanUserReorderColumns = true,
				CanUserResizeRows = false,
				HeadersVisibility = DataGridHeadersVisibility.Column,
				SelectionMode = DataGridSelectionMode.Extended,
				SelectionUnit = DataGridSelectionUnit.FullRow,
				ClipboardCopyMode = DataGridClipboardCopyMode.IncludeHeader,
				GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
				HorizontalGridLinesBrush = Brushes.Gainsboro,
				ItemsSource = rows
			};

			// Tick box: which cameras Apply changes. Disabled for cameras ODM can't reach.
			var check = new FrameworkElementFactory(typeof(CheckBox));
			check.SetBinding(ToggleButton.IsCheckedProperty, new Binding("Camera.IsSelected") { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });
			check.SetBinding(UIElement.IsEnabledProperty, new Binding("Camera.CanWork"));
			check.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
			check.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
			g.Columns.Add(new DataGridTemplateColumn {
				Header = "Select",
				CellTemplate = new DataTemplate { VisualTree = check },
				SortMemberPath = "Camera.IsSelected",
				CanUserSort = true
			});

			g.Columns.Add(TextColumn(new BulkColumn("Camera", "Camera.Name", 150)));
			g.Columns.Add(TextColumn(new BulkColumn("Address", "Camera.Address", 110)));
			g.Columns.Add(TextColumn(new BulkColumn("Model", "Camera.Model", 110)));
			foreach (var c in category.Columns)
				g.Columns.Add(TextColumn(c));

			var status = TextColumn(new BulkColumn("Status", "Status", 260));
			var style = new Style(typeof(TextBlock));
			style.Setters.Add(new Setter(FrameworkElement.ToolTipProperty, new Binding("Status")));
			style.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
			AddStateColor(style, RowState.Ok, Brushes.DarkGreen);
			AddStateColor(style, RowState.Warning, Brushes.DarkOrange);
			AddStateColor(style, RowState.Failed, Brushes.Firebrick);
			AddStateColor(style, RowState.Busy, Brushes.Gray);
			AddStateColor(style, RowState.Offline, Brushes.Gray);
			status.ElementStyle = style;
			g.Columns.Add(status);
			return g;
		}

		static void AddStateColor(Style style, RowState state, Brush brush) {
			var trigger = new DataTrigger { Binding = new Binding("State"), Value = state };
			trigger.Setters.Add(new Setter(TextBlock.ForegroundProperty, brush));
			style.Triggers.Add(trigger);
		}

		static DataGridTextColumn TextColumn(BulkColumn c) {
			var binding = new Binding(c.Path) {
				Mode = c.Editable ? BindingMode.TwoWay : BindingMode.OneWay,
				UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged
			};
			var col = new DataGridTextColumn {
				Header = c.Editable ? c.Header + " ✎" : c.Header,
				Binding = binding,
				IsReadOnly = !c.Editable,
				SortMemberPath = c.Path
			};
			if (c.Width > 0)
				col.Width = new DataGridLength(c.Width);
			return col;
		}

		/// <summary>Loads the tab's values the first time the tab is shown.</summary>
		public void EnsureLoaded() {
			if (loadedOnce) return;
			loadedOnce = true;
			Reload();
		}

		public void Reload() {
			if (applying) return;
			loadedOnce = true;
			foreach (var row in rows)
				LoadRow(row, keepStatus: false);
			UpdateSummary();
		}

		void LoadRow(BulkRow row, bool keepStatus) {
			if (!row.Camera.CanWork) {
				// After a password change the row already says what happened; keep that.
				if (!keepStatus && row.Camera.StaleReason != null)
					row.SetWarning(row.Camera.StaleReason);
				return;
			}
			if (!keepStatus)
				row.SetBusy("Reading…");
			queue.Add(done => {
				bool reported = false;
				Action<Exception> finished = err => {
					if (reported) return;	// a tab reports each read once
					reported = true;
					if (err == null) {
						row.IsLoaded = true;
						row.NotOffered = false;
						if (!keepStatus) {
							var note = category.StatusAfterLoad(row);
							if (note == null) row.SetIdle();
							else row.SetNote(note);
						}
					} else if (err is NotOfferedException) {
						row.IsLoaded = false;
						row.NotOffered = true;
						row.SetOffline("Not offered: " + err.Message);
					} else if (err is PartialLoadException) {
						row.IsLoaded = true;
						if (!keepStatus) row.SetWarning(Bulk.Describe(err));
					} else if (keepStatus) {
						row.SetWarning(row.Status + " (reading the new values back failed: " + Bulk.Describe(err) + ")");
					} else {
						row.SetFailed("Could not read: ", err);
					}
					UpdateSummary();
					done();
				};
				try {
					return category.Load(row, finished);
				} catch (Exception err) {
					dbg.Error(err);
					finished(err);
					return null;
				}
			});
		}

		void Apply() {
			// A cell still being edited must reach its row before we read it.
			grid.CommitEdit(DataGridEditingUnit.Row, true);
			if (applying) return;
			var owner = Window.GetWindow(this);
			var targets = rows.Where(r => r.Camera.IsSelected && r.Camera.CanWork && !r.NotOffered).ToList();
			int skipped = rows.Count(r => r.Camera.IsSelected && r.Camera.CanWork && r.NotOffered);
			if (targets.Count == 0 && skipped > 0) {
				MessageBox.Show(owner,
					"None of the selected cameras offer this over ONVIF (see the Status column).",
					category.Title, MessageBoxButton.OK, MessageBoxImage.Information);
				return;
			}
			if (targets.Count == 0) {
				MessageBox.Show(owner,
					"Tick the cameras to change in the Select column first, or use the selection bar at the top.",
					category.Title, MessageBoxButton.OK, MessageBoxImage.Information);
				return;
			}
			var problem = category.PrepareApply(targets);
			if (problem != null) {
				MessageBox.Show(owner, problem, category.Title, MessageBoxButton.OK, MessageBoxImage.Warning);
				return;
			}
			var question = string.Format("{0}.\n\nSelected: {1} camera{2}.{3} Continue?",
				Capitalize(category.Describe()), targets.Count, targets.Count == 1 ? "" : "s",
				skipped > 0 ? string.Format(" {0} other selected camera{1} don't offer this and will be skipped.", skipped, skipped == 1 ? "" : "s") : "");
			var answer = MessageBox.Show(owner, question, category.Title, MessageBoxButton.YesNo,
				category.IsDisruptive ? MessageBoxImage.Warning : MessageBoxImage.Question);
			if (answer != MessageBoxResult.Yes) return;

			applying = true;
			applyButton.IsEnabled = false;
			reloadButton.IsEnabled = false;
			int remaining = targets.Count, succeeded = 0, failed = 0;
			summary.Text = string.Format("Applying… 0 of {0} done", targets.Count);

			foreach (var target in targets) {
				var row = target;
				row.SetBusy("Applying…");
				queue.Add(done => {
					bool reported = false;
					Action<string, Exception> finished = (note, err) => {
						if (reported) return;	// a tab reports each change once
						reported = true;
						if (err != null) {
							failed++;
							row.SetFailed("Failed: ", err);
						} else {
							succeeded++;
							if (row.Camera.StaleReason != null)
								row.SetOk((note ?? "Applied") + ". " + row.Camera.StaleReason);
							else
								row.SetOk(note ?? "Applied");
							if (category.ReloadAfterApply)
								LoadRow(row, keepStatus: true);
						}
						remaining--;
						if (remaining == 0)
							FinishApply(succeeded, failed);
						else
							summary.Text = string.Format("Applying… {0} of {1} done", targets.Count - remaining, targets.Count);
						done();
					};
					try {
						return category.Apply(row, finished);
					} catch (Exception err) {
						dbg.Error(err);
						finished(null, err);
						return null;
					}
				});
			}
		}

		void FinishApply(int succeeded, int failed) {
			applying = false;
			applyButton.IsEnabled = true;
			reloadButton.IsEnabled = true;
			var text = string.Format("Applied to {0} camera{1}", succeeded, succeeded == 1 ? "" : "s");
			if (failed > 0)
				text += string.Format(", {0} failed. Use Select failed to retry them.", failed);
			else
				text += ".";
			var extra = category.OnApplyFinished(succeeded, failed);
			if (!string.IsNullOrEmpty(extra))
				text += " " + extra;
			summary.Text = text;
		}

		void UpdateSummary() {
			if (applying) return;
			int busy = rows.Count(r => r.State == RowState.Busy);
			int failed = rows.Count(r => r.State == RowState.Failed);
			int loaded = rows.Count(r => r.IsLoaded);
			if (busy > 0)
				summary.Text = string.Format("Reading… {0} left", busy);
			else
				summary.Text = string.Format("Read {0} camera{1}{2}", loaded, loaded == 1 ? "" : "s",
					failed > 0 ? string.Format(", {0} failed", failed) : "");
		}

		void SelectFailed() {
			foreach (var row in rows)
				row.Camera.IsSelected = row.State == RowState.Failed;
		}

		void CopyTable() {
			grid.CommitEdit(DataGridEditingUnit.Row, true);
			var previous = grid.SelectedItems.Cast<object>().ToList();
			grid.SelectAll();
			ApplicationCommands.Copy.Execute(null, grid);
			grid.UnselectAll();
			foreach (var item in previous)
				grid.SelectedItems.Add(item);
		}

		static string Capitalize(string s) {
			if (string.IsNullOrEmpty(s)) return s;
			return char.ToUpperInvariant(s[0]) + s.Substring(1);
		}
	}
}
