using System.Collections.Generic;
using System.IO;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using odm.ui.views;

namespace odm.tests
{
    /// <summary>
    /// Standard ONVIF metadata on live video: motion events and scene objects, from any
    /// camera rather than only Synesis topics.
    /// </summary>
    [TestClass]
    public class StandardMetadataTests
    {
        static string Stream(string sourceConfigToken, string motionValue) =>
            "<?xml version='1.0' encoding='UTF-8'?>" +
            "<tt:MetadataStream xmlns:tt='http://www.onvif.org/ver10/schema' xmlns:wsnt='http://docs.oasis-open.org/wsn/b-2' xmlns:tns1='http://www.onvif.org/ver10/topics'>" +
            "  <tt:VideoAnalytics><tt:Frame UtcTime='2026-12-17T10:00:00Z'>" +
            "    <tt:Object ObjectId='7'><tt:Appearance><tt:Shape>" +
            "      <tt:BoundingBox left='-0.5' top='0.5' right='0.0' bottom='0.0'/>" +
            "    </tt:Shape></tt:Appearance></tt:Object>" +
            "  </tt:Frame></tt:VideoAnalytics>" +
            "  <tt:Event><wsnt:NotificationMessage>" +
            "    <wsnt:Topic Dialect='http://www.onvif.org/ver10/tev/topicExpression/ConcreteSet'>tns1:RuleEngine/CellMotionDetector/Motion</wsnt:Topic>" +
            "    <wsnt:Message><tt:Message UtcTime='2026-12-17T10:00:00Z' PropertyOperation='Changed'>" +
            "      <tt:Source><tt:SimpleItem Name='VideoSourceConfigurationToken' Value='" + sourceConfigToken + "'/>" +
            "        <tt:SimpleItem Name='Rule' Value='MyMotionDetectorRule'/></tt:Source>" +
            "      <tt:Data><tt:SimpleItem Name='IsMotion' Value='" + motionValue + "'/></tt:Data>" +
            "    </tt:Message></wsnt:Message>" +
            "  </wsnt:NotificationMessage></tt:Event>" +
            "</tt:MetadataStream>";

        static void Run(string xml, List<StandardMotionSnapshot> motion, List<VAObjectSnapshot> objects)
        {
            var events = new EventMetadataProcessor();
            events.Processors.Add(new StandardMotionMetadataProcessor("vs0", "vsc0", motion.Add, s => { }));
            var scene = new SceneMetadataProcessor(objects.Add, objects.Add, s => { });
            new MetadataProcessor(events, scene).Process(new MemoryStream(Encoding.UTF8.GetBytes(xml)));
        }

        [TestMethod]
        public void MotionEvent_AndObjectBox_AreReadFromAStandardStream()
        {
            var motion = new List<StandardMotionSnapshot>();
            var objects = new List<VAObjectSnapshot>();

            Run(Stream("vsc0", "true"), motion, objects);

            Assert.AreEqual(1, motion.Count);
            Assert.IsTrue(motion[0].State);
            Assert.AreEqual(1, objects.Count);
            Assert.AreEqual("7", objects[0].Id);
            Assert.AreEqual(-0.5, objects[0].BoundingBox.Left, 1e-6);
            Assert.AreEqual(0.5, objects[0].BoundingBox.Width, 1e-6);
            Assert.AreEqual(-0.25, objects[0].CurrentPosition.X, 1e-6, "no centre of gravity: the box's centre is used");
        }

        [TestMethod]
        public void MotionOff_IsReported_AndOtherVideoSourcesAreIgnored()
        {
            var motion = new List<StandardMotionSnapshot>();
            var objects = new List<VAObjectSnapshot>();

            Run(Stream("vsc0", "false"), motion, objects);
            Run(Stream("vsc1", "true"), motion, objects);

            Assert.AreEqual(1, motion.Count, "motion on another video source is not shown");
            Assert.IsFalse(motion[0].State);
        }

        [TestMethod]
        public void MotionTopics_MatchWhateverPrefixTheCameraUses()
        {
            Assert.AreEqual("State", StandardMotionTopics.MotionItem("tns1:VideoSource/MotionAlarm"));
            Assert.AreEqual("State", StandardMotionTopics.MotionItem("onvif:VideoSource/MotionAlarm"));
            Assert.AreEqual("IsMotion", StandardMotionTopics.MotionItem(" tns1:RuleEngine/CellMotionDetector/Motion "));
            Assert.AreEqual("State", StandardMotionTopics.MotionItem("tns1:RuleEngine/MotionRegionDetector/Motion"));
            Assert.IsNull(StandardMotionTopics.MotionItem("tns1:VideoAnalytics/tnsx:MotionAlarm"), "Synesis's topic has its own processor");
            Assert.IsNull(StandardMotionTopics.MotionItem("tns1:Device/Trigger/DigitalInput"));
            Assert.IsTrue(StandardMotionTopics.IsOn("TRUE"));
            Assert.IsTrue(StandardMotionTopics.IsOn("1"));
            Assert.IsFalse(StandardMotionTopics.IsOn("false"));
        }
    }
}
