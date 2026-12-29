using System;
using System.Collections.Generic;
using System.Linq;
using System.Reactive.Disposables;
using System.Windows;
using System.Windows.Controls;
using odm.core;
using Onvif = onvif.services;

namespace odm.ui.bulk {

	/// <summary>
	/// On-screen display: the text and date/time overlays the cameras burn into their video,
	/// on profile 1's video source. Sets one text overlay and one date/time overlay on many
	/// cameras, or removes them; a camera with more overlays is edited in OsdEditorWindow.
	/// Uses the ONVIF OSD calls (Media2 when offered, else Media1).
	/// </summary>
	public sealed class OsdCategory : BulkCategory {

		public sealed class Row : BulkRow {
			public Row(BulkCamera camera) : base(camera) { }

			internal string Vsc;
			/// <summary>The overlay the Text cell shows; null when the camera has none.</summary>
			internal string TextToken;

			string text;
			public string Text { get { return text; } set { Set(ref text, value, "Text"); } }
			public string TextPosition { get; internal set; }
			public string DateTime { get; internal set; }
			public string DateTimePosition { get; internal set; }
			public string Others { get; internal set; }
			public string Limits { get; internal set; }
		}

		enum TextAction { Keep, CameraName, FixedText, Remove }
		enum DateAction { Keep, Show, Remove }

		internal static readonly string[] DateFormats = { "", "yyyy-MM-dd", "MM/dd/yyyy", "dd/MM/yyyy", "yyyy/MM/dd", "M/d/yyyy", "dd MMMM, yyyy", "MMMM dd, yyyy", "dddd, MMMM dd, yyyy" };
		internal static readonly string[] TimeFormats = { "", "HH:mm:ss", "H:mm:ss", "hh:mm:ss tt", "h:mm:ss tt" };
		static readonly string[] PositionChoices = new[] { "Where it is now" }.Concat(OsdRules.CornerLabels).ToArray();

		ComboBox textAction, textPosition, dateAction, datePosition, dateType, dateFormat, timeFormat;
		TextBox fixedText, fontSize;

		// Validated by PrepareApply, used by Apply. A null corner leaves an overlay where it is.
		TextAction textChoice;
		DateAction dateChoice;
		string fixedTextValue, textCorner, dateCorner, dateTypeValue, dateFormatValue, timeFormatValue;
		int? fontSizeValue;

		public override string Title { get { return "OSD"; } }
		public override string Hint {
			get {
				return "Text the cameras draw on their video (on-screen display), on profile 1's video source. Double-click a " +
					"Text cell to change that camera's text; it saves when you press Enter or leave the cell (Esc cancels). " +
					"Edit overlays… lists every overlay on one camera, to change, move, add or remove any of them.";
			}
		}

		public override BulkRow CreateRow(BulkCamera camera) { return new Row(camera); }

		public override IEnumerable<BulkColumn> Columns {
			get {
				return new[] {
					new BulkColumn("Text", "Text", 160, editable: true),
					new BulkColumn("Text position", "TextPosition", 125),
					new BulkColumn("Date & time", "DateTime", 220),
					new BulkColumn("Date position", "DateTimePosition", 125),
					new BulkColumn("Other overlays", "Others", 90),
					new BulkColumn("Camera allows", "Limits", 200)
				};
			}
		}

		sealed class OsdState {
			public string Vsc;
			public Onvif.OsdConfig[] Osds = new Onvif.OsdConfig[0];
			public Onvif.OsdOptions Options;
		}

		/// <summary>Reads the video source's OSDs and options, fresh.</summary>
		static IDisposable Read(BulkRow row, Action<OsdState> next, Action<Exception> fail) {
			var s = row.Camera.Session;
			var chain = new SerialDisposable();
			chain.Disposable = Bulk.Call(s.GetProfiles(), profiles => {
				var p = (profiles ?? new Onvif.Profile[0]).FirstOrDefault(x => x != null);
				if (p == null || p.videoSourceConfiguration == null) {
					fail(new NotOfferedException("profile 1 has no video source"));
					return;
				}
				var state = new OsdState { Vsc = p.videoSourceConfiguration.token };
				chain.Disposable = ReadOsds(s, state.Vsc, (osds, options) => {
					state.Osds = osds;
					state.Options = options;
					next(state);
				}, fail);
			}, fail);
			return chain;
		}

		/// <summary>One video source's OSDs, and what it allows (null when the camera won't say).</summary>
		internal static IDisposable ReadOsds(INvtSession s, string vsc, Action<Onvif.OsdConfig[], Onvif.OsdOptions> next, Action<Exception> fail) {
			var osds = new Onvif.OsdConfig[0];
			Onvif.OsdOptions options = null;
			Exception osdsError = null;
			return Bulk.All(_ => {
				if (osdsError == null) next(osds, options);
				else fail(Bulk.IsNotSupported(osdsError) ? new NotOfferedException("the camera has no OSD over ONVIF") : osdsError);
			},
				d => Bulk.Call(s.GetOSDs(vsc), x => { osds = x ?? osds; d(null); }, err => { osdsError = err; d(err); }),
				// Options only refine checks; a camera that won't give them can still be changed.
				d => Bulk.Call(s.GetOSDOptions(vsc), o => { options = o; d(null); }, err => d(null)));
		}

		static string Limits(Onvif.OsdOptions o) {
			if (o == null) return "not reported";
			return Bulk.JoinNonEmpty("; ", new[] {
				o.MaxTotal != null ? "up to " + o.MaxTotal : null,
				string.Join("/", o.TextTypes),
				string.Join(", ", o.Positions.Select(OsdRules.Label).ToArray()) });
		}

		public override IDisposable Load(BulkRow r, Action<Exception> done) {
			var row = (Row)r;
			return Read(row, state => {
				row.Vsc = state.Vsc;
				var plain = state.Osds.FirstOrDefault(o => o.IsPlainText);
				var date = state.Osds.FirstOrDefault(o => o.IsDateOrTime);
				row.TextToken = plain != null ? plain.Token : null;
				row.Text = plain != null ? plain.PlainText : string.Empty;
				row.TextPosition = plain != null ? OsdRules.DescribePosition(plain) : "—";
				row.DateTime = date != null ? OsdRules.DescribeDate(date) : "—";
				row.DateTimePosition = date != null ? OsdRules.DescribePosition(date) : "—";
				int others = state.Osds.Count(o => o != plain && o != date);
				row.Others = others > 0 ? others.ToString() : "—";
				row.Limits = Limits(state.Options);
				foreach (var p in new[] { "TextPosition", "DateTime", "DateTimePosition", "Others", "Limits" })
					row.Changed(p);
				done(null);
			}, done);
		}

		// --- copying the text to the camera's names ---

		public override BulkChange Extra {
			get {
				string details = null;
				return new BulkChange {
					Label = "Copy text to names",
					ToolTip = "Give each ticked camera's ONVIF name and hostname the text in its Text cell",
					Prepare = targets => {
						var texts = targets.Cast<Row>().Select(r => new KeyValuePair<string, string>(r.Camera.Address, TextOf(r))).ToList();
						details = NameCopy.Preview(texts);
						return texts.Any(t => t.Value.Length > 0) ? null : "None of the ticked cameras shows a text to copy.";
					},
					Describe = () => "copy each camera's OSD text to its ONVIF name and hostname",
					Details = () => details,
					Apply = (r, done) => {
						var text = TextOf((Row)r);
						if (text.Length == 0) {
							done("No OSD text; names left as they are", null);
							return null;
						}
						NeedsDeviceListRefresh = true;
						return NameCopy.Apply(r.Camera.Session, text, done);
					},
					ChangesOtherTabs = true
				};
			}
		}

		static string TextOf(Row r) { return (r.Text ?? string.Empty).Trim(); }

		// --- one camera ---

		public override string RowActionLabel { get { return "Edit overlays…"; } }

		public override bool RunRowAction(BulkRow r, Window owner) {
			var row = (Row)r;
			if (row.Vsc == null) return false;
			return OsdEditorWindow.ShowFor(row.Camera.Session, row.Vsc, row.Camera.Name + " (" + row.Camera.Address + ")", owner);
		}

		public override string CheckCell(BulkRow row, string path, string text) {
			return text.Length == 0 ? "to take the text off, use Edit overlays… or Remove below" : null;
		}

		public override IDisposable SaveCell(BulkRow r, string path, string text, Action<string, Exception> done) {
			var row = (Row)r;
			var chain = new SerialDisposable();
			chain.Disposable = Read(row, state => {
				Func<Action<Exception>, IDisposable> step;
				var existing = row.TextToken != null ? state.Osds.FirstOrDefault(o => o.Token == row.TextToken) : null;
				var problem = SetText(row, state, existing, text, null, null, out step);
				if (problem != null) done(null, new Exception(problem));
				else chain.Disposable = step(err => done(null, err));
			}, err => done(null, err));
			return chain;
		}

		// --- the ticked cameras ---

		static ComboBox Choice(double width, params string[] items) {
			var c = new ComboBox { Width = width };
			foreach (var i in items) c.Items.Add(i);
			c.SelectedIndex = 0;
			return c;
		}

		internal static ComboBox Formats(string[] items, string tooltip) {
			var c = new ComboBox { Width = 150, IsEditable = true, ToolTip = tooltip };
			foreach (var i in items) c.Items.Add(i);
			c.SelectedIndex = 0;
			return c;
		}

		public override FrameworkElement CreateEditor() {
			textAction = Choice(220, "Leave as is", "Show its ONVIF name", "Show this text:", "Remove");
			textAction.ToolTip = "The ONVIF name is the Name on the Identification tab. Some cameras report only a brand there.";
			fixedText = BulkForm.Text(180);
			fixedText.IsEnabled = false;
			textAction.SelectionChanged += (s, e) => fixedText.IsEnabled = textAction.SelectedIndex == (int)TextAction.FixedText;
			textPosition = Choice(130, PositionChoices);

			dateAction = Choice(220, "Leave as is", "Show", "Remove");
			datePosition = Choice(130, PositionChoices);
			dateType = Choice(130, "Date and time", "Date", "Time");
			dateFormat = Formats(DateFormats, "Empty keeps the camera's format");
			timeFormat = Formats(TimeFormats, "Empty keeps the camera's format");
			fontSize = BulkForm.Text(50, "Empty keeps each camera's size");

			return new BulkForm()
				.Row("Text", BulkForm.Horizontal(textAction, fixedText, new TextBlock { Text = "at" }, textPosition))
				.Row("Date & time", BulkForm.Horizontal(dateAction, new TextBlock { Text = "at" }, datePosition, dateType))
				.Row("Formats", BulkForm.Horizontal(new TextBlock { Text = "Date" }, dateFormat, new TextBlock { Text = "Time" }, timeFormat,
					new TextBlock { Text = "Font size" }, fontSize))
				.Note("Goes to every ticked camera: changes the overlay shown in the grid, or adds one if there is none (text upper " +
					"left, date upper right, unless you pick a corner). Remove takes off every overlay of that kind. On cameras that " +
					"only take custom positions, corners are approximate; fine-tune them with Edit overlays….")
				.Build();
		}

		static string Corner(ComboBox c) { return c.SelectedIndex > 0 ? OsdRules.Corners[c.SelectedIndex - 1] : null; }

		public override string PrepareApply(IList<BulkRow> targets) {
			textChoice = (TextAction)Math.Max(0, textAction.SelectedIndex);
			dateChoice = (DateAction)Math.Max(0, dateAction.SelectedIndex);
			fixedTextValue = (fixedText.Text ?? string.Empty).Trim();
			textCorner = Corner(textPosition);
			dateCorner = Corner(datePosition);
			dateTypeValue = dateType.SelectedIndex == 1 ? "Date" : dateType.SelectedIndex == 2 ? "Time" : "DateAndTime";
			dateFormatValue = (dateFormat.Text ?? string.Empty).Trim();
			timeFormatValue = (timeFormat.Text ?? string.Empty).Trim();
			var problem = BulkInput.OptionalInt(fontSize, "Font size", 1, 500, out fontSizeValue);
			if (problem != null) return problem;
			if (textChoice == TextAction.Keep && dateChoice == DateAction.Keep)
				return "Nothing to change. Choose what to do with the text or the date and time. Edited Text cells are already saved.";
			if (textChoice == TextAction.FixedText && fixedTextValue.Length == 0)
				return "Enter the text to show.";
			return null;
		}

		public override string Describe() {
			Func<string, string> at = corner => corner != null ? " at the " + OsdRules.Label(corner).ToLowerInvariant() : string.Empty;
			var parts = new List<string>();
			switch (textChoice) {
				case TextAction.CameraName: parts.Add("replace the text with each camera's ONVIF name (from the Identification tab)" + at(textCorner)); break;
				case TextAction.FixedText: parts.Add(string.Format("show \"{0}\"{1}", fixedTextValue, at(textCorner))); break;
				case TextAction.Remove: parts.Add("remove every text overlay"); break;
			}
			switch (dateChoice) {
				case DateAction.Show: parts.Add(string.Format("show the {0}{1}", dateTypeValue == "DateAndTime" ? "date and time" : dateTypeValue.ToLowerInvariant(), at(dateCorner))); break;
				case DateAction.Remove: parts.Add("remove every date and time overlay"); break;
			}
			return string.Join(", and ", parts.ToArray());
		}

		/// <summary>The call that shows a text: changes the existing overlay, or adds one. Returns why it can't, or null.</summary>
		static string SetText(Row row, OsdState state, Onvif.OsdConfig existing, string text, string corner, int? size,
				out Func<Action<Exception>, IDisposable> step) {
			var osd = existing ?? new Onvif.OsdConfig { Token = string.Empty, VideoSourceConfigurationToken = state.Vsc, Type = "Text", TextType = "Plain" };
			osd.PlainText = text;
			return Send(row, state, osd, existing == null, corner ?? (existing == null ? "UpperLeft" : null), size, out step);
		}

		static string Send(Row row, OsdState state, Onvif.OsdConfig osd, bool isNew, string corner, int? size,
				out Func<Action<Exception>, IDisposable> step) {
			var s = row.Camera.Session;
			step = null;
			if (size != null) osd.FontSize = size;
			var problem = OsdRules.CheckTextType(osd.TextType, state.Options)
				?? (corner != null ? OsdRules.PlaceAt(osd, corner, state.Options) : null);
			if (problem != null) return problem;
			if (isNew && !OsdRules.RoomFor(osd.TextType, state.Osds, state.Options))
				return "the camera allows no more overlays of this kind; remove one with Edit overlays… first";
			if (isNew) step = d => Bulk.Call(s.CreateOSD(osd), _ => d(null), d);
			else step = d => Bulk.Call(s.SetOSD(osd), _ => d(null), d);
			return null;
		}

		public override IDisposable Apply(BulkRow r, Action<string, Exception> done) {
			var row = (Row)r;
			if (textChoice != TextAction.CameraName)
				return ApplyWith(row, fixedTextValue, done);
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

		IDisposable ApplyWith(Row row, string text, Action<string, Exception> done) {
			var s = row.Camera.Session;
			var chain = new SerialDisposable();
			chain.Disposable = Read(row, state => {
				var steps = new List<Func<Action<Exception>, IDisposable>>();
				var notes = new List<string>();
				Action<IEnumerable<Onvif.OsdConfig>, string> remove = (osds, none) => {
					var tokens = osds.Select(o => o.Token).ToList();
					foreach (var token in tokens) {
						var t = token;
						steps.Add(d => Bulk.Call(s.DeleteOSD(t), _ => d(null), d));
					}
					if (tokens.Count == 0) notes.Add(none);
				};
				Func<Action<Exception>, IDisposable> step;
				string problem = null;

				var texts = state.Osds.Where(o => o.IsPlainText).ToList();
				if (textChoice == TextAction.Remove) {
					remove(texts, "no text overlay to remove");
				} else if (textChoice != TextAction.Keep) {
					problem = SetText(row, state, texts.FirstOrDefault(), text, textCorner, fontSizeValue, out step);
					if (step != null) steps.Add(step);
				}

				var dates = state.Osds.Where(o => o.IsDateOrTime).ToList();
				if (problem == null && dateChoice == DateAction.Remove) {
					remove(dates, "no date overlay to remove");
				} else if (problem == null && dateChoice == DateAction.Show) {
					var existing = dates.FirstOrDefault();
					var osd = existing ?? new Onvif.OsdConfig { Token = string.Empty, VideoSourceConfigurationToken = state.Vsc, Type = "Text" };
					osd.TextType = dateTypeValue;
					// Empty keeps the camera's format; a format that doesn't apply to the type is dropped.
					osd.DateFormat = dateTypeValue == "Time" ? null : (dateFormatValue.Length > 0 ? dateFormatValue : osd.DateFormat);
					osd.TimeFormat = dateTypeValue == "Date" ? null : (timeFormatValue.Length > 0 ? timeFormatValue : osd.TimeFormat);
					problem = Send(row, state, osd, existing == null, dateCorner ?? (existing == null ? "UpperRight" : null), fontSizeValue, out step);
					if (step != null) steps.Add(step);
				}

				if (problem != null) {
					done(null, new Exception(problem));
					return;
				}
				var note = notes.Count > 0 ? " (" + string.Join("; ", notes.ToArray()) + ")" : string.Empty;
				if (steps.Count == 0) {
					done("No change" + note, null);
					return;
				}
				chain.Disposable = Bulk.Sequence(err => done("Applied" + note, err), steps);
			}, err => done(null, err));
			return chain;
		}
	}
}
