using System;
using System.Collections.Generic;
using System.Linq;
using System.Reactive.Disposables;
using System.Windows;
using System.Windows.Controls;
using odm.ui.core;
using Onvif = onvif.services;

namespace odm.ui.bulk {

	/// <summary>
	/// User management page: the accounts on each camera; sets one user's password on many
	/// cameras at once (creating the user where it is missing, if asked), and can save the
	/// new login in ODM's stored logins so the cameras reconnect with it.
	/// </summary>
	public sealed class UsersCategory : BulkCategory {

		public sealed class Row : BulkRow {
			public Row(BulkCamera camera) : base(camera) { }
			public string Users { get; internal set; }
		}

		static readonly Onvif.UserLevel[] Levels = { Onvif.UserLevel.administrator, Onvif.UserLevel.@operator, Onvif.UserLevel.user };

		TextBox userName;
		PasswordBox password, confirm;
		CheckBox createMissing, saveLogin;
		ComboBox level;

		// Validated by PrepareApply, used by Apply. Cleared once the apply finishes.
		string targetUser;
		string newPassword;
		Onvif.UserLevel newUserLevel;
		bool create;

		public override string Title { get { return "Users"; } }
		public override string Hint {
			get {
				return "The user accounts on each camera, and the login ODM signs in with. Set a user's password " +
					"on every selected camera at once. Cameras where ODM signs in as that user reconnect once the " +
					"device list refreshes with the new password.";
			}
		}

		public override string ApplyLabel { get { return "Set password"; } }

		public override BulkRow CreateRow(BulkCamera camera) { return new Row(camera); }

		public override IEnumerable<BulkColumn> Columns {
			get {
				return new[] {
					new BulkColumn("ODM signs in as", "Camera.Login", 110),
					new BulkColumn("Users on the camera", "Users", 360)
				};
			}
		}

		public override IDisposable Load(BulkRow r, Action<Exception> done) {
			var row = (Row)r;
			return Bulk.Call(row.Camera.Session.GetUsers(), users => {
				row.Users = Bulk.JoinNonEmpty(", ", (users ?? new Onvif.User[0])
					.Where(u => u != null)
					.Select(u => string.Format("{0} ({1})", u.username, LevelName(u.userLevel))));
				row.Changed("Users");
				done(null);
			}, done);
		}

		static string LevelName(Onvif.UserLevel l) {
			switch (l) {
				case Onvif.UserLevel.administrator: return "Administrator";
				case Onvif.UserLevel.@operator: return "Operator";
				case Onvif.UserLevel.user: return "User";
				case Onvif.UserLevel.anonymous: return "Anonymous";
				default: return "Extended";
			}
		}

		public override FrameworkElement CreateEditor() {
			userName = BulkForm.Text(160);
			userName.Text = "admin";
			password = new PasswordBox { Width = 160 };
			confirm = new PasswordBox { Width = 160 };
			createMissing = new CheckBox { Content = "Create the user where it doesn't exist, as" };
			level = new ComboBox { Width = 130 };
			foreach (var l in Levels)
				level.Items.Add(LevelName(l));
			level.SelectedIndex = 0;
			saveLogin = new CheckBox {
				Content = "Save this login in ODM's stored logins (Manage Credentials), so cameras using it reconnect",
				IsChecked = true
			};
			return new BulkForm()
				.Row("User name", userName)
				.Row("New password", password)
				.Row("Confirm password", confirm)
				.Row(null, BulkForm.Horizontal(createMissing, level))
				.Row(null, saveLogin)
				.Build();
		}

		public override string PrepareApply(IList<BulkRow> targets) {
			targetUser = (userName.Text ?? string.Empty).Trim();
			if (targetUser.Length == 0)
				return "Enter the user name whose password to set.";
			if (password.Password.Length == 0)
				return "Enter the new password.";
			if (password.Password != confirm.Password)
				return "The two passwords don't match.";
			newPassword = password.Password;
			create = createMissing.IsChecked == true;
			newUserLevel = Levels[Math.Max(0, level.SelectedIndex)];
			return null;
		}

		public override string Describe() {
			return create
				? string.Format("set the password of \"{0}\", creating it as {1} where it is missing", targetUser, LevelName(newUserLevel))
				: string.Format("set the password of \"{0}\"", targetUser);
		}

		public override IDisposable Apply(BulkRow r, Action<string, Exception> done) {
			var row = (Row)r;
			var s = row.Camera.Session;
			var user = targetUser;
			var pwd = newPassword;
			var chain = new SerialDisposable();
			Action<Exception> fail = err => done(null, err);
			// Read the users first: SetUser must keep each account's level as it is.
			chain.Disposable = Bulk.Call(s.GetUsers(), users => {
				var all = users ?? new Onvif.User[0];
				var existing = all.FirstOrDefault(u => u != null && u.username == user)
					?? all.FirstOrDefault(u => u != null && string.Equals(u.username, user, StringComparison.OrdinalIgnoreCase));
				if (existing != null) {
					var update = new Onvif.User { username = existing.username, password = pwd, userLevel = existing.userLevel };
					chain.Disposable = Bulk.Call(s.SetUser(new[] { update }), _ => Finished(row, existing.username, "Password changed", done), fail);
				} else if (create) {
					var added = new Onvif.User { username = user, password = pwd, userLevel = newUserLevel };
					chain.Disposable = Bulk.Call(s.CreateUsers(new[] { added }), _ => Finished(row, user, "User created", done), fail);
				} else {
					done(null, new Exception(string.Format("There is no user \"{0}\" on this camera. Tick \"Create the user\" to add it.", user)));
				}
			}, fail);
			return chain;
		}

		void Finished(Row row, string user, string note, Action<string, Exception> done) {
			// ODM's session for this camera signed in with the old password, so it is no longer usable.
			if (string.Equals(row.Camera.Login, user, StringComparison.Ordinal))
				row.Camera.MarkStale("ODM signed in with the old password; it reconnects when the device list refreshes");
			NeedsDeviceListRefresh = true;
			// Saved at the first success, not at the end: if the window closes mid-way, the
			// cameras already changed must still be reachable.
			if (saveLogin.IsChecked == true)
				SaveLogin(user, newPassword);
			done(note, null);
		}

		static void SaveLogin(string user, string pwd) {
			if (string.IsNullOrEmpty(user) || pwd == null) return;
			var stored = AccountManager.Instance.GetAllCredentials().ToList();
			if (stored.Any(a => a.Name == user && a.Password == pwd)) return;
			stored.Add(new Account { Name = user, Password = pwd });
			AccountManager.Instance.SetCredentials(stored);
		}

		public override string OnApplyFinished(int succeeded, int failed) {
			string extra = null;
			if (succeeded > 0 && saveLogin.IsChecked == true) {
				extra = "The new login is saved in ODM. The device list refreshes when you close this window.";
			} else if (succeeded > 0) {
				extra = "Add the new login in Manage Credentials so ODM can reconnect to these cameras.";
			}
			// Don't keep the password around longer than needed.
			newPassword = null;
			password.Clear();
			confirm.Clear();
			return extra;
		}
	}
}
