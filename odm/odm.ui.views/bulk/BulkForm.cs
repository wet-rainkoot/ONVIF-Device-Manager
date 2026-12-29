using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace odm.ui.bulk {

	/// <summary>Lays out an editor as label/control rows.</summary>
	public sealed class BulkForm {
		readonly Grid grid = new Grid();

		public BulkForm() {
			grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
			grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
		}

		public BulkForm Row(string label, UIElement control) {
			int r = AddRowDefinition();
			if (label != null) {
				var text = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 3, 10, 3) };
				Grid.SetRow(text, r);
				grid.Children.Add(text);
			}
			var fe = control as FrameworkElement;
			if (fe != null && fe.Margin == default(Thickness))
				fe.Margin = new Thickness(0, 3, 0, 3);
			if (fe != null && !double.IsNaN(fe.Width))
				fe.HorizontalAlignment = HorizontalAlignment.Left;	// else a fixed-width control is centred
			Grid.SetRow(control, r);
			Grid.SetColumn(control, 1);
			grid.Children.Add(control);
			return this;
		}

		/// <summary>A line of explanation across both columns.</summary>
		public BulkForm Note(string text) {
			int r = AddRowDefinition();
			var note = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Foreground = Brushes.DimGray, Margin = new Thickness(0, 3, 0, 3) };
			Grid.SetRow(note, r);
			Grid.SetColumnSpan(note, 2);
			grid.Children.Add(note);
			return this;
		}

		int AddRowDefinition() {
			grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
			return grid.RowDefinitions.Count - 1;
		}

		public FrameworkElement Build() { return grid; }

		public static StackPanel Horizontal(params UIElement[] children) {
			var panel = new StackPanel { Orientation = Orientation.Horizontal };
			foreach (var c in children) {
				var fe = c as FrameworkElement;
				if (fe != null && fe.Margin == default(Thickness))
					fe.Margin = new Thickness(0, 0, 10, 0);
				if (fe != null)
					fe.VerticalAlignment = VerticalAlignment.Center;
				panel.Children.Add(c);
			}
			return panel;
		}

		public static TextBox Text(double width, string tooltip = null) {
			return new TextBox { Width = width, ToolTip = tooltip, VerticalContentAlignment = VerticalAlignment.Center };
		}
	}

	/// <summary>Reads editor input; every parse returns an error message, or null when valid.</summary>
	public static class BulkInput {
		/// <summary>Empty means "keep each camera's value" (value = null).</summary>
		public static string OptionalInt(TextBox box, string what, int min, int max, out int? value) {
			value = null;
			var s = (box.Text ?? string.Empty).Trim();
			if (s.Length == 0) return null;
			int v;
			if (!int.TryParse(s, NumberStyles.Integer, CultureInfo.CurrentCulture, out v) &&
				!int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out v))
				return string.Format("{0} must be a whole number.", what);
			if (v < min || v > max)
				return string.Format("{0} must be between {1} and {2}.", what, min, max);
			value = v;
			return null;
		}

		/// <summary>Empty means "keep each camera's value" (value = null).</summary>
		public static string OptionalFloat(TextBox box, string what, out float? value) {
			value = null;
			var s = (box.Text ?? string.Empty).Trim();
			if (s.Length == 0) return null;
			float v;
			if (!float.TryParse(s, NumberStyles.Float, CultureInfo.CurrentCulture, out v) &&
				!float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v))
				return string.Format("{0} must be a number.", what);
			value = v;
			return null;
		}

		/// <summary>Splits "a, b; c" into its non-empty parts.</summary>
		public static List<string> List(string text) {
			return (text ?? string.Empty)
				.Split(new[] { ',', ';', ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
				.Select(s => s.Trim())
				.Where(s => s.Length > 0)
				.ToList();
		}

		public static string Format(float value) {
			return value.ToString("0.##", CultureInfo.CurrentCulture);
		}
	}
}
