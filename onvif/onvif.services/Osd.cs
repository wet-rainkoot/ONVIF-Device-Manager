using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.ServiceModel;
using System.ServiceModel.Channels;
using System.Xml;
using System.Xml.Linq;

namespace onvif.services {

	// --- On-screen display (OSD) -------------------------------------------------------
	// ODM's generated Media proxies predate the ONVIF OSD operations (GetOSDs, GetOSDOptions,
	// SetOSD, CreateOSD, DeleteOSD), which exist in both Media1 (ver10/media/wsdl) and Media2
	// (ver20/media/wsdl) with the same tt:OSDConfiguration type. They are sent as hand-built SOAP bodies over IOnvifRawPort and the replies parsed with
	// LINQ to XML, matching elements by local name so vendor namespace slips don't break them.

	/// <summary>
	/// Sends a hand-built SOAP body and returns the raw reply, for ONVIF operations ODM has no
	/// generated proxy for. The SOAP action comes from the request message.
	/// </summary>
	[ServiceContract(Namespace = "http://www.onvif.org/ver10/schema")]
	public interface IOnvifRawPort {
		[OperationContract(AsyncPattern = true, Action = "*", ReplyAction = "*")]
		// Fully qualified: inside onvif.services, Message is the ONVIF type of that name.
		IAsyncResult BeginInvoke(System.ServiceModel.Channels.Message request, AsyncCallback callback, object asyncState);
		System.ServiceModel.Channels.Message EndInvoke(IAsyncResult result);
	}

	/// <summary>Writes an XElement as a SOAP body.</summary>
	public sealed class XElementBodyWriter : BodyWriter {
		readonly XElement body;
		public XElementBodyWriter(XElement body) : base(true) { this.body = body; }
		protected override void OnWriteBodyContents(XmlDictionaryWriter writer) { body.WriteTo(writer); }
	}

	/// <summary>One OSD element (tt:OSDConfiguration), as far as ODM edits it.</summary>
	public sealed class OsdConfig {
		public string Token;
		public string VideoSourceConfigurationToken;
		/// <summary>Text, Image or Extended.</summary>
		public string Type;
		/// <summary>UpperLeft, UpperRight, LowerLeft, LowerRight or Custom.</summary>
		public string Position;
		/// <summary>Where a Custom position is: x from -1 (left) to 1 (right), y from -1 (bottom) to 1 (top).</summary>
		public double? X, Y;
		/// <summary>Plain, Date, Time or DateAndTime; null for image OSDs.</summary>
		public string TextType;
		public string PlainText;
		public string DateFormat;
		public string TimeFormat;
		public int? FontSize;
		/// <summary>
		/// The element as the camera sent it. SetOSD edits a copy of it, so colours, custom
		/// positions and vendor extensions ODM doesn't model are sent back unchanged.
		/// </summary>
		public XElement Source;

		public OsdConfig Copy() { return (OsdConfig)MemberwiseClone(); }

		public bool IsText { get { return string.Equals(Type, "Text", StringComparison.OrdinalIgnoreCase); } }
		public bool IsPlainText { get { return IsText && string.Equals(TextType, "Plain", StringComparison.OrdinalIgnoreCase); } }
		public bool IsDateOrTime {
			get {
				return IsText && (string.Equals(TextType, "Date", StringComparison.OrdinalIgnoreCase)
					|| string.Equals(TextType, "Time", StringComparison.OrdinalIgnoreCase)
					|| string.Equals(TextType, "DateAndTime", StringComparison.OrdinalIgnoreCase));
			}
		}
	}

	/// <summary>What a video source's OSDs may be (tt:OSDConfigurationOptions).</summary>
	public sealed class OsdOptions {
		public int? MaxTotal, MaxImage, MaxPlainText, MaxDate, MaxTime, MaxDateAndTime;
		public string[] Types = new string[0];
		public string[] Positions = new string[0];
		public string[] TextTypes = new string[0];
		public string[] DateFormats = new string[0];
		public string[] TimeFormats = new string[0];
		public int? FontSizeMin, FontSizeMax;
	}

	public static class OsdXml {
		public const string Media1Ns = "http://www.onvif.org/ver10/media/wsdl";
		public const string Media2Ns = "http://www.onvif.org/ver20/media/wsdl";
		public const string SchemaNs = "http://www.onvif.org/ver10/schema";

		static readonly XNamespace tt = SchemaNs;

		// tt:OSDConfiguration and tt:OSDTextConfiguration children, in schema order.
		static readonly string[] OsdOrder = { "VideoSourceConfigurationToken", "Type", "Position", "TextString", "Image", "Extension" };
		static readonly string[] TextOrder = { "Type", "DateFormat", "TimeFormat", "FontSize", "FontColor", "BackgroundColor", "PlainText", "Extension" };
		static readonly string[] PositionOrder = { "Type", "Pos", "Extension" };

		public static string Action(string wsdlNs, string operation) { return wsdlNs + "/" + operation; }

		// --- requests ---

		public static XElement GetOSDsRequest(string wsdlNs, string configurationToken) {
			XNamespace w = wsdlNs;
			var e = new XElement(w + "GetOSDs");
			if (!string.IsNullOrEmpty(configurationToken))
				e.Add(new XElement(w + "ConfigurationToken", configurationToken));
			return e;
		}

		public static XElement GetOSDOptionsRequest(string wsdlNs, string configurationToken) {
			XNamespace w = wsdlNs;
			return new XElement(w + "GetOSDOptions", new XElement(w + "ConfigurationToken", configurationToken));
		}

		public static XElement SetOSDRequest(string wsdlNs, OsdConfig osd) {
			XNamespace w = wsdlNs;
			return new XElement(w + "SetOSD", ToElement(w + "OSD", osd));
		}

		public static XElement CreateOSDRequest(string wsdlNs, OsdConfig osd) {
			XNamespace w = wsdlNs;
			return new XElement(w + "CreateOSD", ToElement(w + "OSD", osd));
		}

		public static XElement DeleteOSDRequest(string wsdlNs, string osdToken) {
			XNamespace w = wsdlNs;
			return new XElement(w + "DeleteOSD", new XElement(w + "OSDToken", osdToken));
		}

		/// <summary>
		/// Builds the OSD element for SetOSD/CreateOSD. Starts from the camera's own element
		/// when there is one and changes only the fields ODM models.
		/// </summary>
		public static XElement ToElement(XName name, OsdConfig osd) {
			var e = osd.Source != null ? new XElement(osd.Source) : new XElement(name);
			e.Name = name;
			e.SetAttributeValue("token", osd.Token ?? string.Empty);
			SetChild(e, "VideoSourceConfigurationToken", osd.VideoSourceConfigurationToken, OsdOrder);
			SetChild(e, "Type", osd.Type ?? "Text", OsdOrder);

			var position = Child(e, "Position") ?? Insert(e, new XElement(tt + "Position"), OsdOrder);
			SetChild(position, "Type", osd.Position ?? "UpperLeft", PositionOrder);
			var pos = Child(position, "Pos");
			if (!string.Equals(osd.Position, "Custom", StringComparison.OrdinalIgnoreCase)) {
				if (pos != null) pos.Remove();
			} else if (osd.X != null && osd.Y != null) {
				if (pos == null) pos = Insert(position, new XElement(tt + "Pos"), PositionOrder);
				pos.SetAttributeValue("x", osd.X.Value.ToString("0.######", CultureInfo.InvariantCulture));
				pos.SetAttributeValue("y", osd.Y.Value.ToString("0.######", CultureInfo.InvariantCulture));
			}

			if (osd.IsText) {
				var text = Child(e, "TextString") ?? Insert(e, new XElement(tt + "TextString"), OsdOrder);
				SetChild(text, "Type", osd.TextType ?? "Plain", TextOrder);
				SetChild(text, "DateFormat", osd.DateFormat, TextOrder);
				SetChild(text, "TimeFormat", osd.TimeFormat, TextOrder);
				SetChild(text, "FontSize", osd.FontSize != null ? osd.FontSize.Value.ToString(CultureInfo.InvariantCulture) : null, TextOrder);
				SetChild(text, "PlainText", osd.IsPlainText ? (osd.PlainText ?? string.Empty) : null, TextOrder);
			}
			return e;
		}

		static XElement Child(XElement parent, string localName) {
			return parent.Elements().FirstOrDefault(x => x.Name.LocalName == localName);
		}

		/// <summary>Inserts child where the schema order puts it.</summary>
		static XElement Insert(XElement parent, XElement child, string[] order) {
			int rank = Array.IndexOf(order, child.Name.LocalName);
			var after = parent.Elements().LastOrDefault(x => {
				int r = Array.IndexOf(order, x.Name.LocalName);
				return r >= 0 && r < rank;
			});
			if (after != null) after.AddAfterSelf(child);
			else parent.AddFirst(child);
			return child;
		}

		/// <summary>Sets a child's text, adding it in schema order; null removes it.</summary>
		static void SetChild(XElement parent, string localName, string value, string[] order) {
			var existing = Child(parent, localName);
			if (value == null) {
				if (existing != null) existing.Remove();
				return;
			}
			if (existing != null) existing.Value = value;
			else Insert(parent, new XElement(tt + localName, value), order);
		}

		// --- replies ---

		static IEnumerable<XElement> Named(XElement parent, string localName) {
			return parent == null ? Enumerable.Empty<XElement>() : parent.Elements().Where(x => x.Name.LocalName == localName);
		}

		static string Text(XElement parent, string localName) {
			var c = parent == null ? null : Child(parent, localName);
			return c == null ? null : c.Value.Trim();
		}

		static int? Int(string s) {
			int v;
			return s != null && int.TryParse(s.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out v) ? v : (int?)null;
		}

		static double? DoubleAttr(XElement e, string name) {
			var a = e == null ? null : e.Attributes().FirstOrDefault(x => x.Name.LocalName == name);
			double v;
			return a != null && double.TryParse(a.Value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out v) ? v : (double?)null;
		}

		static int? IntAttr(XElement e, string name) {
			if (e == null) return null;
			var a = e.Attributes().FirstOrDefault(x => x.Name.LocalName == name);
			return a == null ? null : Int(a.Value);
		}

		/// <summary>The OSDs in a GetOSDsResponse body (Media1 or Media2).</summary>
		public static OsdConfig[] ParseGetOSDsResponse(XElement response) {
			return Named(response, "OSDs").Select(ParseOsd).ToArray();
		}

		public static OsdConfig ParseOsd(XElement e) {
			var tokenAttr = e.Attributes().FirstOrDefault(a => a.Name.LocalName == "token");
			var position = Child(e, "Position");
			var pos = position != null ? Child(position, "Pos") : null;
			var text = Child(e, "TextString");
			return new OsdConfig {
				Token = tokenAttr != null ? tokenAttr.Value : null,
				VideoSourceConfigurationToken = Text(e, "VideoSourceConfigurationToken"),
				Type = Text(e, "Type"),
				Position = Text(position, "Type"),
				X = DoubleAttr(pos, "x"),
				Y = DoubleAttr(pos, "y"),
				TextType = Text(text, "Type"),
				PlainText = text == null || Child(text, "PlainText") == null ? null : Child(text, "PlainText").Value,
				DateFormat = Text(text, "DateFormat"),
				TimeFormat = Text(text, "TimeFormat"),
				FontSize = Int(Text(text, "FontSize")),
				Source = new XElement(e)
			};
		}

		/// <summary>The options in a GetOSDOptionsResponse body (Media1 or Media2).</summary>
		public static OsdOptions ParseGetOSDOptionsResponse(XElement response) {
			var o = Child(response, "OSDOptions");
			var result = new OsdOptions();
			if (o == null) return result;
			var max = Child(o, "MaximumNumberOfOSDs");
			result.MaxTotal = IntAttr(max, "Total");
			result.MaxImage = IntAttr(max, "Image");
			result.MaxPlainText = IntAttr(max, "PlainText");
			result.MaxDate = IntAttr(max, "Date");
			result.MaxTime = IntAttr(max, "Time");
			result.MaxDateAndTime = IntAttr(max, "DateAndTime");
			result.Types = Named(o, "Type").Select(x => x.Value.Trim()).ToArray();
			result.Positions = Named(o, "PositionOption").Select(x => x.Value.Trim()).ToArray();
			var textOption = Child(o, "TextOption");
			if (textOption != null) {
				result.TextTypes = Named(textOption, "Type").Select(x => x.Value.Trim()).ToArray();
				result.DateFormats = Named(textOption, "DateFormat").Select(x => x.Value.Trim()).ToArray();
				result.TimeFormats = Named(textOption, "TimeFormat").Select(x => x.Value.Trim()).ToArray();
				var range = Child(textOption, "FontSizeRange");
				result.FontSizeMin = Int(Text(range, "Min"));
				result.FontSizeMax = Int(Text(range, "Max"));
			}
			return result;
		}

		/// <summary>The new OSD's token from a CreateOSDResponse body.</summary>
		public static string ParseCreateOSDResponse(XElement response) {
			return Text(response, "OSDToken");
		}
	}
}
