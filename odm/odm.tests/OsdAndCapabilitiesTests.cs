using System.Linq;
using System.Xml;
using System.Xml.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using odm.ui.bulk;
using onvif.services;

namespace odm.tests
{
    /// <summary>
    /// OSD requests and replies (built and parsed by hand, as ODM's generated proxies lack
    /// them), and reading what a camera reports about itself for the Capabilities tab.
    /// </summary>
    [TestClass]
    public class OsdAndCapabilitiesTests
    {
        const string Media1 = "http://www.onvif.org/ver10/media/wsdl";
        const string Media2 = "http://www.onvif.org/ver20/media/wsdl";
        static readonly XNamespace tt = "http://www.onvif.org/ver10/schema";

        // A GetOSDs reply as Media1 cameras send it: a name overlay with a colour ODM doesn't
        // model, and a date/time overlay.
        const string GetOSDsReply =
            "<trt:GetOSDsResponse xmlns:trt='http://www.onvif.org/ver10/media/wsdl' xmlns:tt='http://www.onvif.org/ver10/schema'>" +
            "  <trt:OSDs token='osd1'>" +
            "    <tt:VideoSourceConfigurationToken>vsc0</tt:VideoSourceConfigurationToken>" +
            "    <tt:Type>Text</tt:Type>" +
            "    <tt:Position><tt:Type>Custom</tt:Type><tt:Pos x='-0.9' y='0.9'/></tt:Position>" +
            "    <tt:TextString><tt:Type>Plain</tt:Type><tt:FontSize>32</tt:FontSize>" +
            "      <tt:FontColor Transparent='0'><tt:Color X='255' Y='255' Z='255'/></tt:FontColor>" +
            "      <tt:PlainText>Lobby</tt:PlainText></tt:TextString>" +
            "  </trt:OSDs>" +
            "  <trt:OSDs token='osd2'>" +
            "    <tt:VideoSourceConfigurationToken>vsc0</tt:VideoSourceConfigurationToken>" +
            "    <tt:Type>Text</tt:Type>" +
            "    <tt:Position><tt:Type>UpperRight</tt:Type></tt:Position>" +
            "    <tt:TextString><tt:Type>DateAndTime</tt:Type><tt:DateFormat>yyyy-MM-dd</tt:DateFormat><tt:TimeFormat>HH:mm:ss</tt:TimeFormat></tt:TextString>" +
            "  </trt:OSDs>" +
            "</trt:GetOSDsResponse>";

        [TestMethod]
        public void Requests_UseTheServiceNamespace_AndCarryTheirTokens()
        {
            var get = OsdXml.GetOSDsRequest(Media2, "vsc0");
            Assert.AreEqual(XName.Get("GetOSDs", Media2), get.Name);
            Assert.AreEqual("vsc0", get.Element(XName.Get("ConfigurationToken", Media2)).Value);

            var del = OsdXml.DeleteOSDRequest(Media1, "osd7");
            Assert.AreEqual(XName.Get("DeleteOSD", Media1), del.Name);
            Assert.AreEqual("osd7", del.Element(XName.Get("OSDToken", Media1)).Value);

            Assert.AreEqual(Media1 + "/SetOSD", OsdXml.Action(Media1, "SetOSD"));
        }

        [TestMethod]
        public void ParseGetOSDs_ReadsTextAndDateOverlays()
        {
            var osds = OsdXml.ParseGetOSDsResponse(XElement.Parse(GetOSDsReply));

            Assert.AreEqual(2, osds.Length);
            var name = osds[0];
            Assert.AreEqual("osd1", name.Token);
            Assert.AreEqual("vsc0", name.VideoSourceConfigurationToken);
            Assert.IsTrue(name.IsPlainText);
            Assert.AreEqual("Lobby", name.PlainText);
            Assert.AreEqual("Custom", name.Position);
            Assert.AreEqual(32, name.FontSize);

            var date = osds[1];
            Assert.IsTrue(date.IsDateOrTime);
            Assert.AreEqual("DateAndTime", date.TextType);
            Assert.AreEqual("yyyy-MM-dd", date.DateFormat);
            Assert.AreEqual("HH:mm:ss", date.TimeFormat);
            Assert.AreEqual("UpperRight", date.Position);
        }

        [TestMethod]
        public void SetOSD_ChangesOnlyModelledFields_KeepingTheRestInSchemaOrder()
        {
            var osd = OsdXml.ParseGetOSDsResponse(XElement.Parse(GetOSDsReply))[0];
            osd.PlainText = "Front door";
            osd.Position = "UpperLeft";

            var request = OsdXml.SetOSDRequest(Media2, osd);
            var e = request.Element(XName.Get("OSD", Media2));

            Assert.IsNotNull(e, "the OSD element is renamed into the service namespace");
            Assert.AreEqual("osd1", (string)e.Attribute("token"));
            var position = e.Element(tt + "Position");
            Assert.AreEqual("UpperLeft", position.Element(tt + "Type").Value);
            Assert.IsNull(position.Element(tt + "Pos"), "custom coordinates go with the Custom position");
            var text = e.Element(tt + "TextString");
            Assert.AreEqual("Front door", text.Element(tt + "PlainText").Value);
            Assert.IsNotNull(text.Element(tt + "FontColor"), "the colour ODM doesn't model is sent back");
            CollectionAssert.AreEqual(
                new[] { "Type", "FontSize", "FontColor", "PlainText" },
                text.Elements().Select(x => x.Name.LocalName).ToArray());
        }

        [TestMethod]
        public void CreateOSD_BuildsANewTextOverlayInSchemaOrder()
        {
            var osd = new OsdConfig {
                Token = "", VideoSourceConfigurationToken = "vsc0", Type = "Text",
                Position = "LowerLeft", TextType = "Plain", PlainText = "Dock 3", FontSize = 24
            };

            var e = OsdXml.CreateOSDRequest(Media1, osd).Element(XName.Get("OSD", Media1));

            CollectionAssert.AreEqual(
                new[] { "VideoSourceConfigurationToken", "Type", "Position", "TextString" },
                e.Elements().Select(x => x.Name.LocalName).ToArray());
            Assert.AreEqual(tt + "Type", e.Elements().ElementAt(1).Name, "children are in the ONVIF schema namespace");
            CollectionAssert.AreEqual(
                new[] { "Type", "FontSize", "PlainText" },
                e.Element(tt + "TextString").Elements().Select(x => x.Name.LocalName).ToArray());
        }

        [TestMethod]
        public void SwitchingDateAndTimeToTime_DropsTheDateFormat_AndThePlainText()
        {
            var osd = OsdXml.ParseGetOSDsResponse(XElement.Parse(GetOSDsReply))[1];
            osd.TextType = "Time";
            osd.DateFormat = null;

            var text = OsdXml.ToElement(XName.Get("OSD", Media1), osd).Element(tt + "TextString");

            CollectionAssert.AreEqual(new[] { "Type", "TimeFormat" }, text.Elements().Select(x => x.Name.LocalName).ToArray());
            Assert.AreEqual("Time", text.Element(tt + "Type").Value);
        }

        [TestMethod]
        public void ParseGetOSDOptions_ReadsLimitsPositionsAndFormats()
        {
            var reply = XElement.Parse(
                "<tr2:GetOSDOptionsResponse xmlns:tr2='http://www.onvif.org/ver20/media/wsdl' xmlns:tt='http://www.onvif.org/ver10/schema'>" +
                "  <tr2:OSDOptions>" +
                "    <tt:MaximumNumberOfOSDs Total='4' PlainText='2' DateAndTime='1'/>" +
                "    <tt:Type>Text</tt:Type>" +
                "    <tt:PositionOption>UpperLeft</tt:PositionOption><tt:PositionOption>LowerRight</tt:PositionOption>" +
                "    <tt:TextOption><tt:Type>Plain</tt:Type><tt:Type>DateAndTime</tt:Type>" +
                "      <tt:FontSizeRange><tt:Min>16</tt:Min><tt:Max>64</tt:Max></tt:FontSizeRange>" +
                "      <tt:DateFormat>yyyy-MM-dd</tt:DateFormat><tt:TimeFormat>HH:mm:ss</tt:TimeFormat></tt:TextOption>" +
                "  </tr2:OSDOptions>" +
                "</tr2:GetOSDOptionsResponse>");

            var o = OsdXml.ParseGetOSDOptionsResponse(reply);

            Assert.AreEqual(4, o.MaxTotal);
            Assert.AreEqual(2, o.MaxPlainText);
            Assert.AreEqual(1, o.MaxDateAndTime);
            Assert.IsNull(o.MaxImage);
            CollectionAssert.AreEqual(new[] { "UpperLeft", "LowerRight" }, o.Positions);
            CollectionAssert.AreEqual(new[] { "Plain", "DateAndTime" }, o.TextTypes);
            Assert.AreEqual(16, o.FontSizeMin);
            Assert.AreEqual(64, o.FontSizeMax);
            CollectionAssert.AreEqual(new[] { "yyyy-MM-dd" }, o.DateFormats);
        }

        [TestMethod]
        public void ParseCreateOSD_ReturnsTheNewToken()
        {
            var reply = XElement.Parse("<trt:CreateOSDResponse xmlns:trt='http://www.onvif.org/ver10/media/wsdl'><trt:OSDToken>osd9</trt:OSDToken></trt:CreateOSDResponse>");
            Assert.AreEqual("osd9", OsdXml.ParseCreateOSDResponse(reply));
        }

        // ------------------------------------------------------------------
        // Capabilities
        // ------------------------------------------------------------------

        [TestMethod]
        public void ClaimedProfiles_ReadsProfileScopes()
        {
            var scopes = new[] {
                "onvif://www.onvif.org/type/video_encoder",
                "onvif://www.onvif.org/Profile/Streaming",
                "onvif://www.onvif.org/Profile/T",
                "onvif://www.onvif.org/Profile/G",
                "onvif://www.onvif.org/Profile/Streaming",
                "onvif://www.onvif.org/name/IPC"
            };
            Assert.AreEqual("G, S, T", BulkOnvif.ClaimedProfiles(scopes));
            Assert.AreEqual("", BulkOnvif.ClaimedProfiles(new[] { "onvif://www.onvif.org/name/IPC" }));
        }

        [TestMethod]
        public void ServiceName_NamesServicesFromTheirNamespace()
        {
            Assert.AreEqual("Media2 2.60", BulkOnvif.ServiceName("http://www.onvif.org/ver20/media/wsdl", 2, 60));
            Assert.AreEqual("Media 2.06", BulkOnvif.ServiceName("http://www.onvif.org/ver10/media/wsdl", 2, 6));
            Assert.AreEqual("PTZ 2.40", BulkOnvif.ServiceName("http://www.onvif.org/ver20/ptz/wsdl", 2, 40));
            Assert.AreEqual("DeviceIO 2.20", BulkOnvif.ServiceName("http://www.onvif.org/ver10/deviceIO/wsdl", 2, 20));
        }

        [TestMethod]
        public void TopicPaths_FindsTopics_NotTheirMessageDescriptions()
        {
            var doc = new XmlDocument();
            doc.LoadXml(
                "<wstop:TopicSet xmlns:wstop='http://docs.oasis-open.org/wsn/t-1' xmlns:tns1='http://www.onvif.org/ver10/topics' xmlns:tt='http://www.onvif.org/ver10/schema'>" +
                "  <tns1:VideoSource><MotionAlarm wstop:topic='true'><tt:MessageDescription IsProperty='true'><tt:Source/></tt:MessageDescription></MotionAlarm></tns1:VideoSource>" +
                "  <tns1:RuleEngine><CellMotionDetector><Motion wstop:topic='true'><tt:MessageDescription/></Motion></CellMotionDetector></tns1:RuleEngine>" +
                "  <tns1:Device><Trigger><DigitalInput wstop:topic='true'/></Trigger></tns1:Device>" +
                "</wstop:TopicSet>");
            var roots = doc.DocumentElement.ChildNodes.OfType<XmlElement>();

            var topics = BulkOnvif.TopicPaths(roots);

            CollectionAssert.AreEqual(new[] {
                "VideoSource/MotionAlarm", "RuleEngine/CellMotionDetector/Motion", "Device/Trigger/DigitalInput" }, topics);
            Assert.AreEqual(2, topics.Count(BulkOnvif.IsMotionTopic));
        }

        [TestMethod]
        public void MotionWithSensitivity_FindsTheMotionConfigWithASensitivityItem()
        {
            var tamper = Config("tt:TamperEngine", "Sensitivity", "40");
            var motionNoSens = Config("tt:CellMotionDetector", "AlarmOnDelay", "100");
            var motion = Config("tt:CellMotionEngine", "Sensitivity", "60");

            var found = BulkOnvif.MotionWithSensitivity(new[] { tamper, motionNoSens, motion });

            Assert.AreSame(motion, found);
            Assert.AreEqual("60", BulkOnvif.FindItem(found, "sensitivity").value, "item names match ignoring case");
            Assert.IsNull(BulkOnvif.MotionWithSensitivity(new[] { tamper, motionNoSens }));
        }

        static Config Config(string type, string item, string value)
        {
            var name = type.Split(':')[1];
            return new Config {
                name = name + "1",
                type = new XmlQualifiedName(name, "http://www.onvif.org/ver10/schema"),
                parameters = new ItemList {
                    simpleItem = new[] { new ItemList.SimpleItem { name = item, value = value } }
                }
            };
        }
    }
}
