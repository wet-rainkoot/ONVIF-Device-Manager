using System;
using System.Collections.Generic;
using System.Linq;
using System.Reactive.Disposables;
using System.Windows;
using System.Windows.Controls;
using Onvif = onvif.services;

namespace odm.ui.bulk {

	/// <summary>
	/// On-screen display: the text and date/time overlays the cameras burn into their video.
	/// Shows them, and sets a text overlay (the camera's name, one text, or per-camera text)
	/// and a date/time overlay on many cameras, or removes them. Uses the ONVIF OSD calls
	/// (Media2 when offered, else Media1).
	/// </summary>
	public sealed class OsdCategory : BulkCategory {

		public sealed class Row : BulkRow {
			public Row(BulkCamera camera) : base(camera) { }

			internal string Vsc;

			string text;
			/// <summary>The text overlay; editable, for "Show the Text column".</summary>
			public string Text { get { return text; } set { Set(ref text, value, "Text"); } }
			public string TextPosition { get; internal set; }
			public string DateTime { get; internal set; }
			public string DateTimePosition { get; internal set; }
			public string Others { get; internal set; }
			public string Limits { get; internal set; }
		}

		enum TextAction { Keep, CameraName, FixedText, TextColumn, Remove }
		enum DateAction { Keep, Show, Remove }

		static readonly string[] StandardPositions = { "UpperLeft", "UpperRight", "LowerLeft", "LowerRight" };
		static readonly string[] DateFormats = { "", "yyyy-MM-dd", "MM/dd/yyyy", "dd/MM/yyyy", "yyyy/MM/dd", "M/d/yyyy", "dd MMMM, yyyy", "MMMM dd, yyyy", "dddd, MMMM dd, yyyy" };
		static readonly string[] TimeFormats = { "", "HH:mm:ss", "H:mm:ss", "hh:mm:ss tt", "h:mm:ss tt" };

		readonly string fixedVsc;

		ComboBox textAction, textPosition, dateAction, datePosition, dateType, dateFormat, timeFormat;
		TextBox fixedText, fontSize;

		// Validated by PrepareApply, used by Apply.
		TextAction textChoice;
		DateAction dateChoice;
		string fixedTextValue, textPos, datePos, dateTypeValue, dateFormatValue, timeFormatValue;
		int? fontSizeValue;

		/// <summary>OSDs of profile 1's video source on each camera.</summary>
		public OsdCategory() { }

		/// <summary>OSDs of one video source configuration (a page opened from a camera's channel).</summary>
		public OsdCategory(string videoSourceConfigurationToken) { fixedVsc = videoSourceConfigurationToken; }

		public override string Title { get { return "OSD"; } }
		public override string Hint {
			get {
				return "Text the cameras draw on their video (on-screen display). Show each camera's name or a text, " +
					"and the date and time, in a corner of the picture. Edit the Text cells to give cameras their own text." +
					(fixedVsc == null ? " Overlays are on profile 1's video source." : string.Empty);
			}
		}

		public override BulkRow CreateRow(BulkCamera camera) { return new Row(camera); }

		public override IEnumerable<BulkColumn> Columns {
			get {
				return new[] {
					new BulkColumn("Text", "Text", 160, editable: true),
					new BulkColumn("Text position", "TextPosition", 85),
					new BulkColumn("Date & time", "DateTime", 190),
					new BulkColumn("Date position", "DateTimePosition", 85),
					new BulkColumn("Other overlays", "Others", 100),
					new BulkColumn("Camera allows", "Limits", 230)
				};
			}
		}

		sealed class OsdState {
			public string Vsc;
			public Onvif.OsdConfig[] Osds = new Onvif.OsdConfig[0];
			public Onvif.OsdOptions Options;
		}

		/// <summary>Reads the video source's OSDs and options, fresh.</summary>
		IDisposable Read(BulkRow row, Action<OsdState> next, Action<Exception> fail) {
			var s = row.Camera.Session;
			var chain = new SerialDisposable();
			Action<string> withVsc = vsc => {
				var state = new OsdState { Vsc = vsc };
				Exception osdsError = null;
				chain.Disposable = Bulk.All(_ => {
					if (osdsError != null) {
						fail(Bulk.IsNotSupported(osdsError) ? new NotOfferedException("the camera has no OSD over ONVIF") : osdsError);
						return;
					}
					next(state);
				},
					d => Bulk.Call(s.GetOSDs(vsc), osds => { state.Osds = osds ?? new Onvif.OsdConfig[0]; d(null); }, err => { osdsError = err; d(err); }),
					// Options only refine checks; a camera that won't give them can still be changed.
					d => Bulk.Call(s.GetOSDOptions(vsc), o => { state.Options = o; d(null); }, err => d(null)));
			};
			if (fixedVsc != null) {
				withVsc(fixedVsc);
				return chain;
			}
			chain.Disposable = Bulk.Call(s.GetProfiles(), profiles => {
				var p = (profiles ?? new Onvif.Profile[0]).FirstOrDefault(x => x != null);
				if (p == null || p.videoSourceConfiguration == null) {
					fail(new NotOfferedException("profile 1 has no video source"));
					return;
				}
				withVsc(p.videoSourceConfiguration.token);
			}, fail);
			return chain;
		}

		static string DateDescription(Onvif.OsdConfig o) {
			var formats = Bulk.JoinNonEmpty(" ", new[] { o.DateFormat, o.TimeFormat });
			return formats.Length > 0 ? string.Format("{0} ({1})", o.TextType, formats) : o.TextType;
		}

		static string Limits(Onvif.OsdOptions o) {
			if (o == null) return "not reported";
			var parts = new List<string>();
			if (o.MaxTotal != null) parts.Add("up to " + o.MaxTotal);
			if (o.TextTypes.Length > 0) parts.Add(string.Join("/", o.TextTypes));
			if (o.Positions.Length > 0) parts.Add(string.Join(", ", o.Positions));
			return string.Join("; ", parts.ToArray());
		}

		public override IDisposable Load(BulkRow r, Action<Exception> done) {
			var row = (Row)r;
			return Read(row, state => {
				row.Vsc = state.Vsc;
				var plain = state.Osds.FirstOrDefault(o => o.IsPlainText);
				var date = state.Osds.FirstOrDefault(o => o.IsDateOrTime);
				row.Text = plain != null ? plain.PlainText : string.Empty;
				row.TextPosition = plain != null ? plain.Position : "—";
				row.DateTime = date != null ? DateDescription(date) : "—";
				row.DateTimePosition = date != null ? date.Position : "—";
				int others = state.Osds.Count(o => o != plain && o != date);
				row.Others = others > 0 ? others.ToString() : "—";
				row.Limits = Limits(state.Options);
				foreach (var p in new[] { "TextPosition", "DateTime", "DateTimePosition", "Others", "Limits" })
					row.Changed(p);
				done(null);
			}, done);
		}

		static ComboBox Choice(double width, params string[] items) {
			var c = new ComboBox { Width = width };
			foreach (var i in items) c.Items.Add(i);
			c.SelectedIndex = 0;
			return c;
		}

		static ComboBox Formats(string[] items, string tooltip) {
			var c = new ComboBox { Width = 150, IsEditable = true, ToolTip = tooltip };
			foreach (var i in items) c.Items.Add(i);
			c.SelectedIndex = 0;
			return c;
		}

		public override FrameworkElement CreateEditor() {
			textAction = Choice(220, "Leave as is", "Show the camera's name", "Show this text:", "Show the Text column", "Remove");
			fixedText = BulkForm.Text(180);
			fixedText.IsEnabled = false;
			textAction.SelectionChanged += (s, e) => fixedText.IsEnabled = textAction.SelectedIndex == (int)TextAction.FixedText;
			textPosition = Choice(110, StandardPositions);

			dateAction = Choice(220, "Leave as is", "Show", "Remove");
			datePosition = Choice(110, StandardPositions);
			datePosition.SelectedIndex = 1;
			dateType = Choice(130, "Date and time", "Date", "Time");
			dateFormat = Formats(DateFormats, "Empty keeps the camera's format");
			timeFormat = Formats(TimeFormats, "Empty keeps the camera's format");
			fontSize = BulkForm.Text(50, "Empty keeps each camera's size");

			return new BulkForm()
				.Row("Text", BulkForm.Horizontal(textAction, fixedText, new TextBlock { Text = "at" }, textPosition))
				.Row("Date & time", BulkForm.Horizontal(dateAction, new TextBlock { Text = "at" }, datePosition, dateType))
				.Row("Formats", BulkForm.Horizontal(new TextBlock { Text = "Date" }, dateFormat, new TextBlock { Text = "Time" }, timeFormat,
					new TextBlock { Text = "Font size" }, fontSize))
				.Note("An overlay the camera already has is changed in place; otherwise one is added, if the camera allows " +
					"another. A position or type a camera doesn't offer is an error for that camera.")
				.Build();
		}

		public override string PrepareApply(IList<BulkRow> targets) {
			textChoice = (TextAction)Math.Max(0, textAction.SelectedIndex);
			dateChoice = (DateAction)Math.Max(0, dateAction.SelectedIndex);
			fixedTextValue = (fixedText.Text ?? string.Empty).Trim();
			textPos = (string)textPosition.SelectedItem;
			datePos = (string)datePosition.SelectedItem;
			dateTypeValue = dateType.SelectedIndex == 1 ? "Date" : dateType.SelectedIndex == 2 ? "Time" : "DateAndTime";
			dateFormatValue = (dateFormat.Text ?? string.Empty).Trim();
			timeFormatValue = (timeFormat.Text ?? string.Empty).Trim();
			var problem = BulkInput.OptionalInt(fontSize, "Font size", 1, 500, out fontSizeValue);
			if (problem != null) return problem;
			if (textChoice == TextAction.Keep && dateChoice == DateAction.Keep)
				return "Nothing to change. Choose what to do with the text or the date and time.";
			if (textChoice == TextAction.FixedText && fixedTextValue.Length == 0)
				return "Enter the text to show.";
			if (textChoice == TextAction.TextColumn && targets.Cast<Row>().All(r => string.IsNullOrWhiteSpace(r.Text)))
				return "The Text column is empty for every selected camera. Type the text into the Text cells first.";
			return null;
		}

		public override string Describe() {
			var parts = new List<string>();
			switch (textChoice) {
				case TextAction.CameraName: parts.Add("show each camera's name at " + textPos); break;
				case TextAction.FixedText: parts.Add(string.Format("show \"{0}\" at {1}", fixedTextValue, textPos)); break;
				case TextAction.TextColumn: parts.Add("show each camera's Text at " + textPos); break;
				case TextAction.Remove: parts.Add("remove the text overlays"); break;
			}
			switch (dateChoice) {
				case DateAction.Show: parts.Add(string.Format("show the {0} at {1}", dateTypeValue == "DateAndTime" ? "date and time" : dateTypeValue.ToLowerInvariant(), datePos)); break;
				case DateAction.Remove: parts.Add("remove the date and time overlays"); break;
			}
			return string.Join(", and ", parts.ToArray());
		}

		static string Check(Onvif.OsdOptions options, string position, string textType) {
			if (options == null) return null;
			if (options.Positions.Length > 0 && !options.Positions.Contains(position, StringComparer.OrdinalIgnoreCase))
				return string.Format("Position {0} isn't offered (it offers {1})", position, string.Join(", ", options.Positions));
			if (options.TextTypes.Length > 0 && !options.TextTypes.Contains(textType, StringComparer.OrdinalIgnoreCase))
				return string.Format("{0} overlays aren't offered (it offers {1})", textType, string.Join(", ", options.TextTypes));
			return null;
		}

		static bool RoomFor(Onvif.OsdOptions options, Onvif.OsdConfig[] current, string textType) {
			if (options == null) return true;
			if (options.MaxTotal != null && current.Length >= options.MaxTotal.Value) return false;
			int? max = textType == "Plain" ? options.MaxPlainText : textType == "Date" ? options.MaxDate
				: textType == "Time" ? options.MaxTime : options.MaxDateAndTime;
			if (max != null && current.Count(o => o.IsText && string.Equals(o.TextType, textType, StringComparison.OrdinalIgnoreCase)) >= max.Value)
				return false;
			return true;
		}

		public override IDisposable Apply(BulkRow r, Action<string, Exception> done) {
			var row = (Row)r;
			if (textChoice != TextAction.CameraName)
				return ApplyWith(row, null, done);
			// The name as the camera reports it in its scopes, the same name the device list shows.
			var chain = new SerialDisposable();
			chain.Disposable = Bulk.Call(row.Camera.Session.GetScopes(), scopes => {
				var name = global::onvif.utils.ScopeHelper.GetName((scopes ?? new Onvif.Scope[0]).Where(x => x != null).Select(x => x.scopeItem));
				if (string.IsNullOrEmpty(name)) {
					done(null, new Exception("The camera reports no name. Name it on the Identification tab first."));
					return;
				}
				chain.Disposable = ApplyWith(row, name, done);
			}, err => done(null, err));
			return chain;
		}

		IDisposable ApplyWith(Row row, string cameraName, Action<string, Exception> done) {
			var s = row.Camera.Session;
			var chain = new SerialDisposable();
			Action<Exception> fail = err => done(null, err);
			chain.Disposable = Read(row, state => {
				var steps = new List<Func<Action<Exception>, IDisposable>>();
				var notes = new List<string>();

				// Text overlay.
				var plainOsds = state.Osds.Where(o => o.IsPlainText).ToList();
				if (textChoice == TextAction.Remove) {
					foreach (var o in plainOsds) {
						var token = o.Token;
						steps.Add(d => Bulk.Call(s.DeleteOSD(token), _ => d(null), d));
					}
					if (plainOsds.Count == 0) notes.Add("no text overlay to remove");
				} else if (textChoice != TextAction.Keep) {
					var text = textChoice == TextAction.CameraName ? cameraName
						: textChoice == TextAction.FixedText ? fixedTextValue
						: (row.Text ?? string.Empty).Trim();
					if (text.Length == 0) {
						notes.Add("no text for this camera");
					} else {
						var problem = Check(state.Options, textPos, "Plain");
						if (problem != null) { fail(new Exception(problem)); return; }
						var existing = plainOsds.FirstOrDefault();
						if (existing != null) {
							existing.PlainText = text;
							existing.Position = textPos;
							if (fontSizeValue != null) existing.FontSize = fontSizeValue;
							steps.Add(d => Bulk.Call(s.SetOSD(existing), _ => d(null), d));
						} else if (RoomFor(state.Options, state.Osds, "Plain")) {
							var added = new Onvif.OsdConfig {
								Token = string.Empty, VideoSourceConfigurationToken = state.Vsc, Type = "Text",
								Position = textPos, TextType = "Plain", PlainText = text, FontSize = fontSizeValue
							};
							steps.Add(d => Bulk.Call(s.CreateOSD(added), _ => d(null), d));
						} else {
							fail(new Exception("The camera allows no more text overlays; remove one first"));
							return;
						}
					}
				}

				// Date and time overlay.
				var dateOsds = state.Osds.Where(o => o.IsDateOrTime).ToList();
				if (dateChoice == DateAction.Remove) {
					foreach (var o in dateOsds) {
						var token = o.Token;
						steps.Add(d => Bulk.Call(s.DeleteOSD(token), _ => d(null), d));
					}
					if (dateOsds.Count == 0) notes.Add("no date overlay to remove");
				} else if (dateChoice == DateAction.Show) {
					var problem = Check(state.Options, datePos, dateTypeValue);
					if (problem != null) { fail(new Exception(problem)); return; }
					var existing = dateOsds.FirstOrDefault();
					var target = existing ?? new Onvif.OsdConfig {
						Token = string.Empty, VideoSourceConfigurationToken = state.Vsc, Type = "Text"
					};
					target.TextType = dateTypeValue;
					target.Position = datePos;
					// Empty keeps the camera's format; a format that doesn't apply to the type is dropped.
					target.DateFormat = dateTypeValue == "Time" ? null : (dateFormatValue.Length > 0 ? dateFormatValue : target.DateFormat);
					target.TimeFormat = dateTypeValue == "Date" ? null : (timeFormatValue.Length > 0 ? timeFormatValue : target.TimeFormat);
					if (fontSizeValue != null) target.FontSize = fontSizeValue;
					if (existing != null)
						steps.Add(d => Bulk.Call(s.SetOSD(target), _ => d(null), d));
					else if (RoomFor(state.Options, state.Osds, dateTypeValue))
						steps.Add(d => Bulk.Call(s.CreateOSD(target), _ => d(null), d));
					else {
						fail(new Exception("The camera allows no more date or time overlays; remove one first"));
						return;
					}
				}

				if (steps.Count == 0) {
					done(notes.Count > 0 ? "No change (" + string.Join("; ", notes.ToArray()) + ")" : "No change", null);
					return;
				}
				chain.Disposable = Bulk.Sequence(err => {
					if (err != null) fail(err);
					else done(notes.Count > 0 ? "Applied (" + string.Join("; ", notes.ToArray()) + ")" : null, null);
				}, steps);
			}, fail);
			return chain;
		}
	}
}
