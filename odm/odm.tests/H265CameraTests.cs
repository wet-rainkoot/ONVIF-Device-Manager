using System;
using System.Linq;
using System.Threading;
using System.Xml.Linq;
using Microsoft.FSharp.Control;
using Microsoft.FSharp.Core;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using odm.core;
using odm.ui.bulk;
using onvif.services;

namespace odm.tests
{
    /// <summary>
    /// A camera set to H.265 returns an empty encoder record over Media1. ODM must show and
    /// change its true settings, from Media2, and never send the empty record back.
    /// </summary>
    [TestClass]
    public class H265CameraTests
    {
        static readonly XNamespace tt = "http://www.onvif.org/ver10/schema";

        static T Run<T>(FSharpAsync<T> call)
        {
            return FSharpAsync.RunSynchronously(call, FSharpOption<int>.Some(30000), FSharpOption<CancellationToken>.None);
        }

        static INvtSession Connect(FakeCamera camera)
        {
            return new NvtSessionFactory(null).CreateSession(camera.DeviceUri);
        }

        [TestMethod]
        public void Profiles_ShowTheTrueEncoderSettings()
        {
            using (var camera = new FakeCamera())
            {
                var session = Connect(camera);
                var main = Run(session.GetProfiles())[0].videoEncoderConfiguration;
                Assert.AreEqual(VideoEncoding.h265, main.encoding);
                Assert.AreEqual(3840, main.resolution.width);
                Assert.AreEqual(20, main.rateControl.frameRateLimit);
                Assert.AreEqual(6144, main.rateControl.bitrateLimit);
                Assert.AreEqual(40, main.h265.govLength);
                Assert.AreEqual(4f, main.quality);

                // Live video reads one profile, and crashed on its missing resolution.
                var sub = Run(session.GetProfile("p1"));
                Assert.AreEqual(704, Media2Video.DisplaySize(sub).width);
            }
        }

        [TestMethod]
        public void WithoutMedia2_LiveVideoStillHasASize_AndNothingIsWritten()
        {
            using (var camera = new FakeCamera { Media2Works = false })
            {
                var session = Connect(camera);
                var profile = Run(session.GetProfile("p0"));
                Assert.IsNull(profile.videoEncoderConfiguration.resolution, "not known, so not made up");
                Assert.AreEqual(3840, Media2Video.DisplaySize(profile).width, "from the video source's area");
                try
                {
                    Run(session.SetVideoEncoderConfiguration(profile.videoEncoderConfiguration, true));
                    Assert.Fail("an empty record must not be sent: its encoding would read JPEG");
                }
                catch (InvalidOperationException) { }
                Assert.AreEqual(0, camera.Requests("SetVideoEncoderConfiguration").Count);
            }
        }

        [TestMethod]
        public void Options_GainH265_AndKeepMedia1s()
        {
            using (var camera = new FakeCamera())
            {
                var options = Run(Connect(camera).GetVideoEncoderConfigurationOptions("enc0", null));
                Assert.AreEqual(1920, options.h264.resolutionsAvailable[0].width);
                CollectionAssert.AreEqual(new[] { 3840, 2688 }, options.h265.resolutionsAvailable.Select(r => r.width).ToArray());
                Assert.AreEqual(1, options.h265.frameRateRange.min);
                Assert.AreEqual(30, options.h265.frameRateRange.max);
                Assert.AreEqual(150, options.h265.govLengthRange.max);
            }
        }

        [TestMethod]
        public void Changes_GoOverMedia2_KeepingH265AndWhatOdmDoesNotModel()
        {
            using (var camera = new FakeCamera())
            {
                var session = Connect(camera);
                var config = Run(session.GetProfiles())[0].videoEncoderConfiguration;
                config.rateControl.bitrateLimit = 4096;
                Run(session.SetVideoEncoderConfiguration(config, true));

                Assert.AreEqual("media2_service", camera.Requests("SetVideoEncoderConfiguration").Single().Service);
                var now = camera.EncoderState("enc0");
                Assert.AreEqual("H265", now.Element(tt + "Encoding").Value);
                Assert.AreEqual("4096", now.Element(tt + "RateControl").Element(tt + "BitrateLimit").Value);
                Assert.AreEqual("3840", now.Element(tt + "Resolution").Element(tt + "Width").Value);
                Assert.AreEqual("false", (string)now.Element(tt + "RateControl").Attribute("ConstantBitRate"));
                Assert.IsNotNull(now.Element(tt + "Multicast"));
                Assert.AreEqual("Main", (string)now.Attribute("Profile"));
                CollectionAssert.AreEqual(new[] { "Name", "UseCount", "Encoding", "Resolution", "RateControl", "Multicast", "Quality" },
                    now.Elements().Select(e => e.Name.LocalName).ToArray());
            }
        }

        [TestMethod]
        public void SetRequest_ChangingTheCodec_DropsItsProfile()
        {
            var current = XElement.Parse("<c token='e' GovLength='40' Profile='Main10' xmlns:tt='" + tt + "'><tt:Name>e</tt:Name><tt:Encoding>H265</tt:Encoding><tt:RateControl><tt:FrameRateLimit>29.97</tt:FrameRateLimit><tt:BitrateLimit>1000</tt:BitrateLimit></tt:RateControl><tt:Quality>4</tt:Quality></c>");
            var config = Media2Video.ParseConfiguration(current);
            Assert.AreEqual(H265Profile.main10, config.h265.h265Profile);
            Assert.AreEqual("29.97", Media2Video.SetConfigurationRequest(current, config).Descendants(tt + "FrameRateLimit").Single().Value,
                "a fractional rate that wasn't changed is left alone");

            config.encoding = VideoEncoding.h264;
            var sent = Media2Video.SetConfigurationRequest(current, config).Elements().Single();
            Assert.IsNull(sent.Attribute("Profile"));
            Assert.AreEqual("H264", sent.Element(tt + "Encoding").Value);
        }

        // --- overlays on cameras that only take custom positions ---

        [TestMethod]
        public void Osd_CustomPosition_IsReadShownAndWritten()
        {
            using (var camera = new FakeCamera())
            {
                var session = Connect(camera);
                var options = Run(session.GetOSDOptions("vsc0"));
                var osd = Run(session.GetOSDs("vsc0"))[1];
                Assert.AreEqual(-0.95, osd.X);
                Assert.IsNull(OsdRules.PlaceAt(osd, "UpperRight", options), "a corner becomes coordinates");
                Assert.AreEqual("Custom", osd.Position);
                Run(session.SetOSD(osd));

                var now = Run(session.GetOSDs("vsc0"))[1];
                Assert.AreEqual(0.45, now.X);
                Assert.AreEqual(0.92, now.Y);
                Assert.AreEqual("Street-Cul", now.PlainText);
                Assert.IsNotNull(now.Source.Descendants(tt + "FontColor").FirstOrDefault(), "the colour is sent back");
            }
        }

        [TestMethod]
        public void Osd_PlaceAt_UsesTheCornerWhereOffered_AndRefusesWhereNeither()
        {
            var osd = new OsdConfig { Position = "Custom", X = 0.1, Y = 0.1 };
            Assert.IsNull(OsdRules.PlaceAt(osd, "LowerLeft", new OsdOptions { Positions = new[] { "LowerLeft", "Custom" } }));
            Assert.AreEqual("LowerLeft", osd.Position);
            Assert.IsNull(osd.X);
            StringAssert.Contains(OsdRules.PlaceAt(osd, "UpperRight", new OsdOptions { Positions = new[] { "LowerLeft" } }), "Upper right isn't offered");
        }
    }
}
