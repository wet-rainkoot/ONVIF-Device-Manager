using System;
using System.Collections.Generic;
using System.Linq;
using System.Reactive.Disposables;
using System.Windows;
using System.Windows.Controls;
using Onvif = onvif.services;

namespace odm.ui.bulk {

	/// <summary>
	/// Imaging page: the first video source's image settings on each camera; sets
	/// brightness, contrast, saturation, sharpness, IR cut filter, WDR and backlight
	/// compensation on many cameras. Numbers are limited to each camera's range.
	/// </summary>
	public sealed class ImagingCategory : BulkCategory {

		public sealed class Row : BulkRow {
			public Row(BulkCamera camera) : base(camera) { }
			public string Brightness { get; internal set; }
			public string Contrast { get; internal set; }
			public string Saturation { get; internal set; }
			public string Sharpness { get; internal set; }
			public string IrCut { get; internal set; }
			public string Wdr { get; internal set; }
			public string Backlight { get; internal set; }
			public string AntiFlicker { get; internal set; }
			internal DahuaWeb Web { get { return new DahuaWeb(Camera.Session.deviceUri, Camera.Session.credentials); } }
		}

		const string Keep = "Keep";
		TextBox brightness, contrast, saturation, sharpness;
		ComboBox irCut, wdr, backlight, antiFlicker;

		// Validated by PrepareApply, used by Apply.
		float? newBrightness, newContrast, newSaturation, newSharpness;
		Onvif.IrCutFilterMode? newIrCut;
		bool? newWdrOn, newBacklightOn;
		int? newAntiFlicker;

		public override string Title { get { return "Imaging"; } }
		public override string Hint {
			get {
				return "Image settings of each camera's first video source. Set any of them below for every selected " +
					"camera; empty fields keep each camera's value. Anti-flicker isn't part of ONVIF: ODM reads and sets it " +
					"through the web interface of Dahua-based cameras (IC Realtime, Amcrest and others).";
			}
		}

		public override BulkRow CreateRow(BulkCamera camera) { return new Row(camera); }

		public override IEnumerable<BulkColumn> Columns {
			get {
				return new[] {
					new BulkColumn("Brightness", "Brightness", 75),
					new BulkColumn("Contrast", "Contrast", 70),
					new BulkColumn("Saturation", "Saturation", 75),
					new BulkColumn("Sharpness", "Sharpness", 75),
					new BulkColumn("IR cut filter", "IrCut", 85),
					new BulkColumn("WDR", "Wdr", 50),
					new BulkColumn("Backlight", "Backlight", 70),
					new BulkColumn("Anti-flicker", "AntiFlicker", 110)
				};
			}
		}

		/// <summary>The first video source's token, which the imaging calls need.</summary>
		static IDisposable FirstVideoSource(BulkRow row, Action<string> next, Action<Exception> fail) {
			return Bulk.Call(row.Camera.Session.GetVideoSources(), sources => {
				var source = (sources ?? new Onvif.VideoSource[0]).FirstOrDefault(v => v != null);
				if (source == null) {
					fail(new Exception("This camera reports no video source"));
					return;
				}
				next(source.token);
			}, fail);
		}

		static string IrCutName(Onvif.IrCutFilterMode m) {
			switch (m) {
				case Onvif.IrCutFilterMode.on: return "On (day)";
				case Onvif.IrCutFilterMode.off: return "Off (night)";
				default: return "Auto";
			}
		}

		public override IDisposable Load(BulkRow r, Action<Exception> done) {
			var row = (Row)r;
			var chain = new SerialDisposable();
			chain.Disposable = FirstVideoSource(row, token => {
				chain.Disposable = Bulk.Call(row.Camera.Session.GetImagingSettings(token), settings => {
					if (settings == null) {
						done(new Exception("The camera returned no imaging settings"));
						return;
					}
					row.Brightness = settings.brightnessSpecified ? BulkInput.Format(settings.brightness) : string.Empty;
					row.Contrast = settings.contrastSpecified ? BulkInput.Format(settings.contrast) : string.Empty;
					row.Saturation = settings.colorSaturationSpecified ? BulkInput.Format(settings.colorSaturation) : string.Empty;
					row.Sharpness = settings.sharpnessSpecified ? BulkInput.Format(settings.sharpness) : string.Empty;
					row.IrCut = settings.irCutFilterSpecified ? IrCutName(settings.irCutFilter) : string.Empty;
					row.Wdr = settings.wideDynamicRange != null ? (settings.wideDynamicRange.mode == Onvif.WideDynamicMode.on ? "On" : "Off") : string.Empty;
					row.Backlight = settings.backlightCompensation != null ? (settings.backlightCompensation.mode == Onvif.BacklightCompensationMode.on ? "On" : "Off") : string.Empty;
					foreach (var p in new[] { "Brightness", "Contrast", "Saturation", "Sharpness", "IrCut", "Wdr", "Backlight" })
						row.Changed(p);
					chain.Disposable = LoadAntiFlicker(row, () => done(null));
				}, err => {
					// Its web interface may still answer where ONVIF imaging doesn't.
					chain.Disposable = LoadAntiFlicker(row, () => done(err));
				});
			}, done);
			return chain;
		}

		/// <summary>An extra: a camera without it, or that won't answer, is no failure of the tab.</summary>
		static IDisposable LoadAntiFlicker(Row row, Action done) {
			var web = row.Web;
			Action<string> show = text => {
				row.AntiFlicker = text;
				row.Changed("AntiFlicker");
				done();
			};
			return Bulk.Background(() => web.Read(), all => show(DahuaWeb.Describe(all) ?? "—"),
				err => show(err is WebLoginException ? "Web login refused" : "—"));
		}

		static ComboBox Choice(params string[] items) {
			var c = new ComboBox { Width = 110 };
			foreach (var i in items) c.Items.Add(i);
			c.SelectedIndex = 0;
			return c;
		}

		public override FrameworkElement CreateEditor() {
			brightness = BulkForm.Text(60);
			contrast = BulkForm.Text(60);
			saturation = BulkForm.Text(60);
			sharpness = BulkForm.Text(60);
			irCut = Choice(Keep, "Auto", "On (day)", "Off (night)");
			wdr = Choice(Keep, "On", "Off");
			backlight = Choice(Keep, "On", "Off");
			antiFlicker = Choice(new[] { Keep }.Concat(DahuaWeb.Names).ToArray());
			return new BulkForm()
				.Row("Set", BulkForm.Horizontal(
					new TextBlock { Text = "Brightness" }, brightness,
					new TextBlock { Text = "Contrast" }, contrast,
					new TextBlock { Text = "Saturation" }, saturation,
					new TextBlock { Text = "Sharpness" }, sharpness))
				.Row(null, BulkForm.Horizontal(
					new TextBlock { Text = "IR cut filter" }, irCut,
					new TextBlock { Text = "WDR" }, wdr,
					new TextBlock { Text = "Backlight compensation" }, backlight,
					new TextBlock { Text = "Anti-flicker" }, antiFlicker))
				.Note("Numbers use each camera's own scale (often 0 to 100) and are limited to its range. Anti-flicker is set " +
					"for the day and night profiles alike; match it to the mains frequency where the camera is.")
				.Build();
		}

		static bool? OnOff(ComboBox c) {
			if (c.SelectedIndex <= 0) return null;
			return (string)c.SelectedItem == "On";
		}

		public override string PrepareApply(IList<BulkRow> targets) {
			var problem = BulkInput.OptionalFloat(brightness, "Brightness", out newBrightness)
				?? BulkInput.OptionalFloat(contrast, "Contrast", out newContrast)
				?? BulkInput.OptionalFloat(saturation, "Saturation", out newSaturation)
				?? BulkInput.OptionalFloat(sharpness, "Sharpness", out newSharpness);
			if (problem != null) return problem;
			switch (irCut.SelectedIndex) {
				case 1: newIrCut = Onvif.IrCutFilterMode.auto; break;
				case 2: newIrCut = Onvif.IrCutFilterMode.on; break;
				case 3: newIrCut = Onvif.IrCutFilterMode.off; break;
				default: newIrCut = null; break;
			}
			newWdrOn = OnOff(wdr);
			newBacklightOn = OnOff(backlight);
			newAntiFlicker = antiFlicker.SelectedIndex > 0 ? antiFlicker.SelectedIndex - 1 : (int?)null;
			if (!ChangesOnvif && newAntiFlicker == null)
				return "Nothing to change. Fill in a value or pick a setting.";
			return null;
		}

		bool ChangesOnvif {
			get {
				return newBrightness != null || newContrast != null || newSaturation != null || newSharpness != null
					|| newIrCut != null || newWdrOn != null || newBacklightOn != null;
			}
		}

		public override string Describe() {
			var parts = new List<string>();
			if (newBrightness != null) parts.Add("brightness " + BulkInput.Format(newBrightness.Value));
			if (newContrast != null) parts.Add("contrast " + BulkInput.Format(newContrast.Value));
			if (newSaturation != null) parts.Add("saturation " + BulkInput.Format(newSaturation.Value));
			if (newSharpness != null) parts.Add("sharpness " + BulkInput.Format(newSharpness.Value));
			if (newIrCut != null) parts.Add("IR cut filter " + IrCutName(newIrCut.Value));
			if (newWdrOn != null) parts.Add("WDR " + (newWdrOn.Value ? "on" : "off"));
			if (newBacklightOn != null) parts.Add("backlight compensation " + (newBacklightOn.Value ? "on" : "off"));
			if (newAntiFlicker != null) parts.Add("anti-flicker " + DahuaWeb.Names[newAntiFlicker.Value]);
			return "set " + string.Join(", ", parts.ToArray());
		}

		static float Clamp(float value, Onvif.FloatRange range, string what, List<string> notes) {
			if (range == null || range.max < range.min) return value;
			var clamped = Math.Min(range.max, Math.Max(range.min, value));
			if (clamped != value)
				notes.Add(string.Format("{0} limited to {1}", what, BulkInput.Format(clamped)));
			return clamped;
		}

		public override IDisposable Apply(BulkRow r, Action<string, Exception> done) {
			var row = (Row)r;
			if (!ChangesOnvif) return ApplyAntiFlicker(row, null, done);
			if (newAntiFlicker == null) return ApplyOnvif(row, done);
			var chain = new SerialDisposable();
			chain.Disposable = ApplyOnvif(row, (note, err) => {
				if (err != null) done(null, err);
				else chain.Disposable = ApplyAntiFlicker(row, note ?? "Applied", done);
			});
			return chain;
		}

		/// <summary>onvifNote is what the ONVIF settings reported, or null when there were none to set.</summary>
		IDisposable ApplyAntiFlicker(Row row, string onvifNote, Action<string, Exception> done) {
			var web = row.Web;
			int value = newAntiFlicker.Value;
			return Bulk.Background(() => { web.Set(value); return true; }, _ => done(onvifNote, null), err =>
				done(null, new Exception((onvifNote != null ? "the other settings were applied, but not anti-flicker: " : "anti-flicker: ") + Bulk.Describe(err), err)));
		}

		IDisposable ApplyOnvif(Row row, Action<string, Exception> done) {
			var s = row.Camera.Session;
			var chain = new SerialDisposable();
			Action<Exception> fail = err => done(null, err);
			chain.Disposable = FirstVideoSource(row, token => {
				chain.Disposable = Bulk.Call(s.GetImagingSettings(token), settings => {
					if (settings == null) {
						fail(new Exception("The camera returned no imaging settings"));
						return;
					}
					// The ranges are only for limiting values; a camera that won't give them still gets the change.
					chain.Disposable = Bulk.Call(s.GetOptions(token),
						options => Write(s, token, settings, options, chain, done),
						_ => Write(s, token, settings, null, chain, done));
				}, fail);
			}, fail);
			return chain;
		}

		void Write(odm.core.INvtSession s, string token, Onvif.ImagingSettings20 settings, Onvif.ImagingOptions20 options,
				SerialDisposable chain, Action<string, Exception> done) {
			var notes = new List<string>();
			if (newBrightness != null) {
				settings.brightness = Clamp(newBrightness.Value, options != null ? options.brightness : null, "brightness", notes);
				settings.brightnessSpecified = true;
			}
			if (newContrast != null) {
				settings.contrast = Clamp(newContrast.Value, options != null ? options.contrast : null, "contrast", notes);
				settings.contrastSpecified = true;
			}
			if (newSaturation != null) {
				settings.colorSaturation = Clamp(newSaturation.Value, options != null ? options.colorSaturation : null, "saturation", notes);
				settings.colorSaturationSpecified = true;
			}
			if (newSharpness != null) {
				settings.sharpness = Clamp(newSharpness.Value, options != null ? options.sharpness : null, "sharpness", notes);
				settings.sharpnessSpecified = true;
			}
			if (newIrCut != null) {
				if (options != null && options.irCutFilterModes != null && options.irCutFilterModes.Length > 0
						&& !options.irCutFilterModes.Contains(newIrCut.Value)) {
					done(null, new Exception(string.Format("IR cut filter \"{0}\" isn't supported. It supports {1}.",
						IrCutName(newIrCut.Value), string.Join(", ", options.irCutFilterModes.Select(IrCutName).ToArray()))));
					return;
				}
				settings.irCutFilter = newIrCut.Value;
				settings.irCutFilterSpecified = true;
			}
			if (newWdrOn != null) {
				if (settings.wideDynamicRange == null)
					settings.wideDynamicRange = new Onvif.WideDynamicRange20();
				settings.wideDynamicRange.mode = newWdrOn.Value ? Onvif.WideDynamicMode.on : Onvif.WideDynamicMode.off;
			}
			if (newBacklightOn != null) {
				if (settings.backlightCompensation == null)
					settings.backlightCompensation = new Onvif.BacklightCompensation20();
				settings.backlightCompensation.mode = newBacklightOn.Value ? Onvif.BacklightCompensationMode.on : Onvif.BacklightCompensationMode.off;
			}
			chain.Disposable = Bulk.Call(s.SetImagingSettings(token, settings, true), _ => {
				done(notes.Count > 0 ? "Applied (" + string.Join("; ", notes.ToArray()) + ")" : null, null);
			}, err => done(null, err));
		}
	}
}
