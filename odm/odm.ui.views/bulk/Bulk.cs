using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Reactive.Disposables;
using System.Threading;
using System.Windows;
using Microsoft.FSharp.Control;
using odm.core;
using odm.ui.core;
using utils;

namespace odm.ui.bulk {

	public abstract class Notifier : INotifyPropertyChanged {
		public event PropertyChangedEventHandler PropertyChanged;
		protected void Notify(string propertyName) {
			var h = PropertyChanged;
			if (h != null) h(this, new PropertyChangedEventArgs(propertyName));
		}
		protected void Set<T>(ref T field, T value, string propertyName) {
			if (EqualityComparer<T>.Default.Equals(field, value)) return;
			field = value;
			Notify(propertyName);
		}
	}

	/// <summary>
	/// One camera from the device list, shared by every tab of the bulk window so a
	/// selection made on one tab holds on the others.
	/// </summary>
	public sealed class BulkCamera : Notifier {
		public BulkCamera(DeviceDescriptionHolder device) {
			Device = device;
			Session = device.session;
			Address = device.Address ?? string.Empty;
			Name = string.IsNullOrEmpty(device.Name) ? Address : device.Name;
			Manufacturer = device.Manufacturer ?? string.Empty;
			Model = device.DeviceModel ?? string.Empty;
			Firmware = device.Firmware ?? string.Empty;
			if (Session == null)
				Login = string.Empty;
			else if (Session.credentials == null || string.IsNullOrEmpty(Session.credentials.UserName))
				Login = "(anonymous)";
			else
				Login = Session.credentials.UserName;
		}

		public DeviceDescriptionHolder Device { get; private set; }
		/// <summary>The camera's ONVIF session, signed in with the login that worked for it.</summary>
		public INvtSession Session { get; private set; }
		public string Name { get; private set; }
		public string Address { get; private set; }
		public string Manufacturer { get; private set; }
		public string Model { get; private set; }
		public string Firmware { get; private set; }
		/// <summary>User name the session signed in with.</summary>
		public string Login { get; private set; }

		public bool IsConnected { get { return Session != null; } }

		bool isSelected;
		public bool IsSelected {
			get { return isSelected; }
			set { Set(ref isSelected, value && CanWork, "IsSelected"); }
		}

		string staleReason;
		/// <summary>
		/// Set when the session can no longer be trusted (the password it signed in with was
		/// just changed). Nothing more is sent to the camera until the device list is refreshed.
		/// </summary>
		public string StaleReason {
			get { return staleReason; }
		}
		public void MarkStale(string reason) {
			staleReason = reason;
			Notify("StaleReason");
			Notify("CanWork");
		}

		/// <summary>Connected, and its session still signs in.</summary>
		public bool CanWork { get { return IsConnected && staleReason == null; } }
	}

	public enum RowState { Idle, Busy, Ok, Warning, Failed, Offline }

	/// <summary>A camera's row on one tab: the tab's values for it, plus the last result.</summary>
	public abstract class BulkRow : Notifier {
		protected BulkRow(BulkCamera camera) {
			Camera = camera;
			if (!camera.IsConnected) {
				state = RowState.Offline;
				status = "Not connected";
			}
		}

		public BulkCamera Camera { get; private set; }
		public bool IsLoaded { get; set; }
		/// <summary>Reads and saves in progress. A cell can't be edited meanwhile: the reply would overwrite it.</summary>
		public int Pending { get; set; }
		/// <summary>Set when loading found the camera doesn't offer this tab's feature.</summary>
		public bool NotOffered { get; set; }

		string status = string.Empty;
		public string Status { get { return status; } private set { Set(ref status, value, "Status"); } }

		RowState state;
		public RowState State { get { return state; } private set { Set(ref state, value, "State"); } }

		public void SetBusy(string text) { State = RowState.Busy; Status = text; }
		public void SetIdle() { State = RowState.Idle; Status = string.Empty; }
		public void SetOffline(string text) { State = RowState.Offline; Status = text; }
		public void SetNote(string text) { State = RowState.Idle; Status = text; }
		public void SetOk(string text) { State = RowState.Ok; Status = text; }
		public void SetWarning(string text) { State = RowState.Warning; Status = text; }
		public void SetFailed(string prefix, Exception err) {
			State = RowState.Failed;
			Status = prefix + Bulk.Describe(err);
		}

		/// <summary>Raises PropertyChanged for a value a category filled in.</summary>
		public void Changed(string propertyName) { Notify(propertyName); }
	}

	/// <summary>
	/// Runs camera jobs a few at a time so a long camera list does not open hundreds of
	/// connections at once. Everything runs on the UI thread: jobs start here, and their
	/// ONVIF callbacks come back on the dispatcher.
	/// </summary>
	public sealed class BulkQueue : IDisposable {
		public const int MaxParallel = 6;

		readonly Queue<Func<Action, IDisposable>> pending = new Queue<Func<Action, IDisposable>>();
		readonly CompositeDisposable running = new CompositeDisposable();
		int active;
		bool disposed;

		/// <summary>Raised whenever a job finishes, so views can update their counters.</summary>
		public event Action JobFinished;

		/// <summary>
		/// Adds a job. It is started with a "done" callback it must call exactly once, and
		/// returns what cancels it.
		/// </summary>
		public void Add(Func<Action, IDisposable> job) {
			if (disposed) return;
			pending.Enqueue(job);
			Pump();
		}

		public bool IsIdle { get { return active == 0 && pending.Count == 0; } }

		void Pump() {
			while (!disposed && active < MaxParallel && pending.Count > 0) {
				var job = pending.Dequeue();
				active++;
				var slot = new SingleAssignmentDisposable();
				running.Add(slot);
				bool finished = false;
				Action done = () => {
					if (finished) return;
					finished = true;
					active--;
					running.Remove(slot);
					var h = JobFinished;
					if (h != null) h();
					Pump();
				};
				IDisposable subscription;
				try {
					subscription = job(done);
				} catch (Exception err) {
					dbg.Error(err);
					done();
					continue;
				}
				if (!finished && subscription != null)
					slot.Disposable = subscription;
			}
		}

		public void Dispose() {
			disposed = true;
			pending.Clear();
			running.Dispose();
		}
	}

	/// <summary>A column a tab shows for each camera, bound to a property of its row.</summary>
	public sealed class BulkColumn {
		public BulkColumn(string header, string path, double width = 0, bool editable = false) {
			Header = header; Path = path; Width = width; Editable = editable;
		}
		public string Header { get; private set; }
		public string Path { get; private set; }
		/// <summary>Pixels; 0 sizes the column to its content.</summary>
		public double Width { get; private set; }
		/// <summary>Editable in the grid; an edited cell is saved to its own camera at once (SaveCell).</summary>
		public bool Editable { get; private set; }
	}

	/// <summary>One change sent to every ticked camera: a tab's Apply, or its extra button.</summary>
	public sealed class BulkChange {
		public string Label, ToolTip;
		/// <summary>Checks before anything is sent. Returns a message for the user, or null to go ahead.</summary>
		public Func<IList<BulkRow>, string> Prepare;
		/// <summary>What will happen, for the confirmation prompt.</summary>
		public Func<string> Describe;
		/// <summary>More for the prompt, such as what each camera would get; may be null.</summary>
		public Func<string> Details;
		/// <summary>Applies it to one camera: see BulkCategory.Apply.</summary>
		public Func<BulkRow, Action<string, Exception>, IDisposable> Apply;
		/// <summary>Called once every camera has finished; may be null.</summary>
		public Func<int, int, string> Finished;
		public bool IsDisruptive;
		/// <summary>Read the tab's values again after a success.</summary>
		public bool Reload;
		/// <summary>It changes what other tabs show, so they are read again when next opened.</summary>
		public bool ChangesOtherTabs;
	}

	/// <summary>
	/// One tab of the bulk window: the settings of one ONVIF page across many cameras.
	/// Every call made here is one the single-camera page makes too.
	/// </summary>
	public abstract class BulkCategory {
		public abstract string Title { get; }
		/// <summary>One line under the tab saying what it shows and changes.</summary>
		public abstract string Hint { get; }

		public abstract BulkRow CreateRow(BulkCamera camera);
		public abstract IEnumerable<BulkColumn> Columns { get; }

		/// <summary>Reads the tab's values from one camera. Calls done(null) on success.</summary>
		public abstract IDisposable Load(BulkRow row, Action<Exception> done);

		/// <summary>Text for the Status column after a successful read; null leaves it empty.</summary>
		public virtual string StatusAfterLoad(BulkRow row) { return null; }

		/// <summary>Checks a cell's new text. Returns why it can't be saved, or null to save it.</summary>
		public virtual string CheckCell(BulkRow row, string path, string text) { return null; }

		/// <summary>
		/// Saves one edited cell to its own camera, whether or not the camera is ticked. The
		/// controls under the grid are how a change goes to every ticked camera.
		/// </summary>
		public virtual IDisposable SaveCell(BulkRow row, string path, string text, Action<string, Exception> done) {
			throw new NotSupportedException();
		}

		/// <summary>Label of a button on every row, or null for none.</summary>
		public virtual string RowActionLabel { get { return null; } }

		/// <summary>The row's button was pressed. Returns true to read the row again.</summary>
		public virtual bool RunRowAction(BulkRow row, Window owner) { return false; }

		/// <summary>The controls under the grid that say what to change.</summary>
		public abstract FrameworkElement CreateEditor();

		public virtual string ApplyLabel { get { return "Apply to selected"; } }

		/// <summary>False for tabs that only read (Capabilities): no Apply button.</summary>
		public virtual bool CanApply { get { return true; } }

		/// <summary>Heading of the box under the grid.</summary>
		public virtual string EditorHeader { get { return "Change every selected (ticked) camera"; } }

		/// <summary>
		/// Checks the editor before anything is sent. Returns a message for the user when
		/// there is nothing valid to apply, or null to go ahead.
		/// </summary>
		public abstract string PrepareApply(IList<BulkRow> targets);

		/// <summary>What will happen, for the confirmation prompt: "set the time zone to …".</summary>
		public abstract string Describe();

		/// <summary>Ask with a warning icon: the change interrupts the cameras (reboot).</summary>
		public virtual bool IsDisruptive { get { return false; } }

		/// <summary>Read the values back after a successful apply.</summary>
		public virtual bool ReloadAfterApply { get { return true; } }

		/// <summary>
		/// Applies the change to one camera. Calls done(note, null) on success, where note is
		/// shown as the row's status (null means "Applied"), or done(null, error).
		/// </summary>
		public abstract IDisposable Apply(BulkRow row, Action<string, Exception> done);

		/// <summary>
		/// Called once every camera of an apply has finished. Returns an extra sentence for
		/// the tab's summary, or null.
		/// </summary>
		public virtual string OnApplyFinished(int succeeded, int failed) { return null; }

		/// <summary>
		/// True once a change was applied that the device list only shows after a refresh
		/// (names, passwords). The list is refreshed when the window closes.
		/// </summary>
		public bool NeedsDeviceListRefresh { get; protected set; }

		/// <summary>A second change the tab offers, with a button of its own under Apply; null for none.</summary>
		public virtual BulkChange Extra { get { return null; } }

		/// <summary>Raised by a category whose editor changes what the grid shows.</summary>
		public event Action ReloadRequested;
		protected void RequestReload() {
			var h = ReloadRequested;
			if (h != null) h();
		}
	}

	public static class Bulk {
		/// <summary>Runs an ONVIF call; both callbacks run on the UI thread.</summary>
		public static IDisposable Call<T>(FSharpAsync<T> op, Action<T> onSuccess, Action<Exception> onError) {
			return op.ObserveOnCurrentDispatcher().Subscribe(Guard(onSuccess, onError), onError);
		}

		/// <summary>Runs blocking work off the UI thread; both callbacks run on the UI thread, unless disposed first.</summary>
		public static IDisposable Background<T>(Func<T> work, Action<T> onSuccess, Action<Exception> onError) {
			var ui = SynchronizationContext.Current;
			var cancelled = new BooleanDisposable();
			ThreadPool.QueueUserWorkItem(_ => {
				T result = default(T);
				Exception error = null;
				try { result = work(); } catch (Exception err) { error = err; }
				SendOrPostCallback report = __ => {
					if (cancelled.IsDisposed) return;
					if (error != null) onError(error);
					else Guard(onSuccess, onError)(result);
				};
				if (ui != null) ui.Post(report, null);
				else report(null);
			});
			return cancelled;
		}

		/// <summary>
		/// Wraps a reply handler so a mistake while reading one camera's reply (an unexpected
		/// null, a vendor quirk) reaches onError, and shows as that camera's failure, instead of
		/// escaping on the UI thread and closing ODM.
		/// </summary>
		public static Action<T> Guard<T>(Action<T> onSuccess, Action<Exception> onError) {
			return value => {
				try {
					onSuccess(value);
				} catch (Exception err) {
					dbg.Error(err);
					onError(err);
				}
			};
		}

		/// <summary>Runs a button's action, showing an error instead of closing ODM.</summary>
		public static void Safely(DependencyObject owner, string title, Action action) {
			try {
				action();
			} catch (Exception err) {
				dbg.Error(err);
				MessageBox.Show(owner != null ? Window.GetWindow(owner) : null,
					"Something went wrong: " + Describe(err), title, MessageBoxButton.OK, MessageBoxImage.Error);
			}
		}

		/// <summary>
		/// Runs several reads for one row at once. done gets null when all succeeded, the
		/// only error when all failed, or a PartialLoadException when some failed.
		/// </summary>
		public static IDisposable All(Action<Exception> done, params Func<Action<Exception>, IDisposable>[] parts) {
			var disposables = new CompositeDisposable();
			int remaining = parts.Length;
			var errors = new List<Exception>();
			foreach (var part in parts) {
				bool finished = false;
				Action<Exception> partDone = err => {
					if (finished) return;
					finished = true;
					if (err != null) errors.Add(err);
					remaining--;
					if (remaining > 0) return;
					if (errors.Count == 0) done(null);
					else if (errors.Count == parts.Length) done(errors[0]);
					else done(new PartialLoadException(errors[0]));
				};
				// A part that finished at once (a feature the camera doesn't offer) has nothing
				// to cancel and returns null, which CompositeDisposable.Add rejects.
				var running = part(partDone);
				if (running != null)
					disposables.Add(running);
			}
			return disposables;
		}

		/// <summary>
		/// Runs steps one after another, stopping at the first failure. done gets null when
		/// every step succeeded.
		/// </summary>
		public static IDisposable Sequence(Action<Exception> done, IList<Func<Action<Exception>, IDisposable>> steps) {
			var current = new SerialDisposable();
			int index = 0;
			Action next = null;
			next = () => {
				if (index >= steps.Count) {
					done(null);
					return;
				}
				var step = steps[index++];
				bool finished = false;
				// Its own slot, in place before it starts: a step that finishes at once starts the next
				// one before returning, and must not then replace (and so cancel) that one.
				var slot = new SingleAssignmentDisposable();
				current.Disposable = slot;
				slot.Disposable = step(err => {
					if (finished) return;
					finished = true;
					if (err != null) done(err);
					else next();
				}) ?? Disposable.Empty;
			};
			next();
			return current;
		}

		/// <summary>
		/// The camera said it doesn't implement the operation (ONVIF ActionNotSupported, or a
		/// fault saying so), as opposed to failing at it.
		/// </summary>
		public static bool IsNotSupported(Exception err) {
			var fault = err as System.ServiceModel.FaultException;
			for (var code = fault != null ? fault.Code : null; code != null; code = code.SubCode) {
				if (code.Name != null && code.Name.IndexOf("NotSupported", StringComparison.OrdinalIgnoreCase) >= 0)
					return true;
			}
			var msg = err != null ? err.Message ?? string.Empty : string.Empty;
			return msg.IndexOf("ActionNotSupported", StringComparison.OrdinalIgnoreCase) >= 0
				|| msg.IndexOf("not supported", StringComparison.OrdinalIgnoreCase) >= 0
				|| msg.IndexOf("not implemented", StringComparison.OrdinalIgnoreCase) >= 0;
		}

		/// <summary>A short, readable reason for a failure.</summary>
		public static string Describe(Exception err) {
			if (err == null) return string.Empty;
			while ((err is AggregateException || err is System.Reflection.TargetInvocationException) && err.InnerException != null)
				err = err.InnerException;
			var msg = err.Message ?? err.GetType().Name;
			msg = msg.Replace("\r", " ").Replace("\n", " ").Trim();
			return msg.Length > 300 ? msg.Substring(0, 300) + "…" : msg;
		}

		public static string JoinNonEmpty(string separator, IEnumerable<string> parts) {
			return string.Join(separator, parts.Where(p => !string.IsNullOrEmpty(p)).ToArray());
		}
	}

	/// <summary>
	/// The camera doesn't offer what the tab needs (no analytics, no OSD). Shown in grey as
	/// "Not offered" rather than as a failure, and the camera is skipped by Apply.
	/// </summary>
	public sealed class NotOfferedException : Exception {
		public NotOfferedException(string message) : base(message) { }
	}

	/// <summary>Some of a row's values could be read and some could not.</summary>
	public sealed class PartialLoadException : Exception {
		public PartialLoadException(Exception first)
			: base("Some values could not be read: " + Bulk.Describe(first), first) { }
	}
}
