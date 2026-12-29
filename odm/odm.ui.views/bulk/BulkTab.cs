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
using System.Windows.Threading;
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
		int saving;				// cells being saved
		Action afterSaving;		// the button pressed while a cell was still being saved
		readonly Button extraButton;
		readonly BulkChange apply, extra;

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
			apply = new BulkChange {
				Prepare = category.PrepareApply, Describe = category.Describe, Apply = category.Apply, Finished = category.OnApplyFinished,
				IsDisruptive = category.IsDisruptive, Reload = category.ReloadAfterApply
			};
			applyButton.Click += (s, e) => Bulk.Safely(this, category.Title, () => Run(apply));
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
			extra = category.Extra;
			if (extra != null) {
				extraButton = new Button { Content = extra.Label, ToolTip = extra.ToolTip, Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(0, 0, 0, 4) };
				extraButton.Click += (s, e) => Bulk.Safely(this, category.Title, () => Run(extra));
				actions.Children.Add(extraButton);
			}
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

		public IEnumerable<BulkRow> Rows { get { return rows; } }
		public DataGrid Grid { get { return grid; } }

		/// <summary>Asks before a change is sent: the question, and whether it interrupts the cameras.</summary>
		public Func<string, bool, bool> Confirm;

		/// <summary>A change here altered what other tabs show.</summary>
		public event Action OtherTabsChanged;

		/// <summary>The tab reads its values again when next shown.</summary>
		public void Invalidate() { loadedOnce = false; }

		/// <summary>Changes are still being sent to cameras.</summary>
		public bool IsApplying { get { return applying || saving > 0; } }

		/// <summary>Finishes a cell still being edited, which saves it.</summary>
		public void CommitEdits() { grid.CommitEdit(DataGridEditingUnit.Row, true); }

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
				FrozenColumnCount = 3,	// the tick box, name and address stay in view when scrolling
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
			// Next to the camera, so what a save or an apply did is in view on every tab.
			var status = TextColumn(new BulkColumn("Status", "Status", 200));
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
			g.Columns.Add(TextColumn(new BulkColumn("Model", "Camera.Model", 110)));
			if (category.RowActionLabel != null) {
				var button = new FrameworkElementFactory(typeof(Button));
				button.SetValue(ContentControl.ContentProperty, category.RowActionLabel);
				button.SetValue(Control.PaddingProperty, new Thickness(6, 0, 6, 0));
				button.SetBinding(UIElement.IsEnabledProperty, new Binding("Camera.CanWork"));
				button.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler((s, e) => {
					var row = ((FrameworkElement)s).DataContext as BulkRow;
					if (row != null) Bulk.Safely(this, category.Title, () => RunRowAction(row));
				}));
				g.Columns.Add(new DataGridTemplateColumn { Header = string.Empty, CellTemplate = new DataTemplate { VisualTree = button } });
			}
			foreach (var c in category.Columns)
				g.Columns.Add(TextColumn(c));
			g.BeginningEdit += (s, e) => {
				var row = e.Row.Item as BulkRow;
				e.Cancel = row == null || !row.IsLoaded || row.Pending > 0 || !row.Camera.CanWork;
			};
			g.CellEditEnding += (s, e) => Bulk.Safely(this, category.Title, () => CellEditEnding(e));
			// Clicking outside the grid leaves the cell too, which DataGrid doesn't treat as the end
			// of an edit. Switching to another program is not leaving it: that would save half a word.
			g.IsKeyboardFocusWithinChanged += (s, e) => {
				if (g.IsKeyboardFocusWithin) return;
				Dispatcher.BeginInvoke(new Action(() => {
					var window = Window.GetWindow(this);
					if (window != null && window.IsActive && !g.IsKeyboardFocusWithin)
						Bulk.Safely(this, category.Title, CommitEdits);
				}), DispatcherPriority.Input);
			};

			return g;
		}

		static void AddStateColor(Style style, RowState state, Brush brush) {
			var trigger = new DataTrigger { Binding = new Binding("State"), Value = state };
			trigger.Setters.Add(new Setter(TextBlock.ForegroundProperty, brush));
			style.Triggers.Add(trigger);
		}

		static DataGridTextColumn TextColumn(BulkColumn c) {
			// The default trigger lets the grid write the value on commit and drop it on Esc.
			var binding = new Binding(c.Path) { Mode = c.Editable ? BindingMode.TwoWay : BindingMode.OneWay };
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
			row.Pending++;
			queue.Add(done => {
				bool reported = false;
				Action<Exception> finished = err => {
					if (reported) return;	// a tab reports each read once
					reported = true;
					row.Pending--;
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

		void RunRowAction(BulkRow row) {
			if (!row.Camera.CanWork || row.Pending > 0) return;
			if (category.RunRowAction(row, Window.GetWindow(this)))
				LoadRow(row, keepStatus: false);
		}

		/// <summary>A cell was left or Enter pressed: saves it to its own camera if it changed.</summary>
		void CellEditEnding(DataGridCellEditEndingEventArgs e) {
			if (e.EditAction != DataGridEditAction.Commit) return;
			var row = e.Row.Item as BulkRow;
			var box = e.EditingElement as TextBox;
			if (row == null || box == null) return;
			var path = e.Column.SortMemberPath;
			var property = row.GetType().GetProperty(path);
			var old = (string)property.GetValue(row, null) ?? string.Empty;
			var text = (box.Text ?? string.Empty).Trim();
			if (text == old.Trim()) return;
			var problem = category.CheckCell(row, path, text);
			if (problem != null) {
				box.Text = old;
				row.SetWarning("Not saved: " + problem);
				return;
			}
			var column = category.Columns.First(c => c.Path == path).Header;
			row.Pending++;
			saving++;
			row.SetBusy("Saving…");
			// After this event the grid still writes the text to the row; start once it has.
			Dispatcher.BeginInvoke(new Action(() => queue.Add(done => {
				bool reported = false;
				Action<string, Exception> finished = (note, err) => {
					if (reported) return;
					reported = true;
					row.Pending--;
					saving--;
					if (err != null) {
						// Show what the camera still has, not what it refused.
						property.SetValue(row, old, null);
						row.SetFailed(column + " not saved: ", err);
					} else {
						row.SetOk(note ?? column + " saved");
						LoadRow(row, keepStatus: true);
					}
					done();
					if (saving == 0 && afterSaving != null) {
						var next = afterSaving;
						afterSaving = null;
						Bulk.Safely(this, category.Title, next);
					}
				};
				try {
					return category.SaveCell(row, path, text, finished);
				} catch (Exception err) {
					dbg.Error(err);
					finished(null, err);
					return null;
				}
			})));
		}

		void Run(BulkChange change) {
			// A cell still being edited is saved first, then the change to the ticked cameras.
			CommitEdits();
			if (saving > 0) {
				afterSaving = () => Run(change);
				return;
			}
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
			var problem = change.Prepare(targets);
			if (problem != null) {
				MessageBox.Show(owner, problem, category.Title, MessageBoxButton.OK, MessageBoxImage.Warning);
				return;
			}
			var details = change.Details != null ? change.Details() + "\n\n" : string.Empty;
			var question = string.Format("{0}.\n\n{1}Selected: {2} camera{3}.{4} Continue?",
				Capitalize(change.Describe()), details, targets.Count, targets.Count == 1 ? "" : "s",
				skipped > 0 ? string.Format(" {0} other selected camera{1} don't offer this and will be skipped.", skipped, skipped == 1 ? "" : "s") : "");
			bool confirmed = Confirm != null ? Confirm(question, change.IsDisruptive)
				: MessageBox.Show(owner, question, category.Title, MessageBoxButton.YesNo,
					change.IsDisruptive ? MessageBoxImage.Warning : MessageBoxImage.Question) == MessageBoxResult.Yes;
			if (!confirmed) return;

			SetApplying(true);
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
							if (change.Reload)
								LoadRow(row, keepStatus: true);
						}
						remaining--;
						if (remaining == 0)
							FinishApply(change, succeeded, failed);
						else
							summary.Text = string.Format("Applying… {0} of {1} done", targets.Count - remaining, targets.Count);
						done();
					};
					try {
						return change.Apply(row, finished);
					} catch (Exception err) {
						dbg.Error(err);
						finished(null, err);
						return null;
					}
				});
			}
		}

		void SetApplying(bool value) {
			applying = value;
			applyButton.IsEnabled = reloadButton.IsEnabled = !value;
			if (extraButton != null) extraButton.IsEnabled = !value;
		}

		void FinishApply(BulkChange change, int succeeded, int failed) {
			SetApplying(false);
			// A failed change may still have altered something.
			if (change.ChangesOtherTabs && OtherTabsChanged != null) OtherTabsChanged();
			var text = string.Format("Applied to {0} camera{1}", succeeded, succeeded == 1 ? "" : "s");
			if (failed > 0)
				text += string.Format(", {0} failed. Use Select failed to retry them.", failed);
			else
				text += ".";
			var more = change.Finished != null ? change.Finished(succeeded, failed) : null;
			if (!string.IsNullOrEmpty(more))
				text += " " + more;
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
			CommitEdits();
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
