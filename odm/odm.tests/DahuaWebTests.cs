using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using odm.ui.bulk;

namespace odm.tests
{
    /// <summary>Anti-flicker through the web API of Dahua-based cameras.</summary>
    [TestClass]
    public class DahuaWebTests
    {
        static T Throws<T>(Action action) where T : Exception
        {
            try { action(); } catch (T err) { return err; }
            Assert.Fail("expected " + typeof(T).Name);
            return null;
        }

        [TestMethod]
        public void Set_ChangesEveryProfileOfTheFirstChannel_AndNothingElse()
        {
            using (var camera = new FakeCamera())
            {
                var web = new DahuaWeb(camera.DeviceUri, null);
                Assert.AreEqual("Off (outdoor)", DahuaWeb.Describe(web.Read()));
                web.Set(2);
                Assert.AreEqual("60 Hz", DahuaWeb.Describe(web.Read()));
                Assert.AreEqual("2", camera.Web["VideoInOptions[0].NightOptions.AntiFlicker"]);
                Assert.AreEqual("0", camera.Web["VideoInOptions[0].Backlight"]);
                Assert.AreEqual("0", camera.Web["VideoInOptions[1].AntiFlicker"], "another channel");
            }
        }

        [TestMethod]
        public void NewerFirmware_IsJudgedByItsNewTable()
        {
            using (var camera = new FakeCamera { WebIgnoresTable = "VideoInOptions" })
            {
                camera.Web["VideoInExposure[0][0].AntiFlicker"] = "1";
                camera.Web["VideoInExposure[0][1].AntiFlicker"] = "2";
                var web = new DahuaWeb(camera.DeviceUri, null);
                Assert.AreEqual("Mixed (50 Hz, 60 Hz)", DahuaWeb.Describe(web.Read()));
                web.Set(1);
                Assert.AreEqual("50 Hz", DahuaWeb.Describe(web.Read()));
            }
        }

        [TestMethod]
        public void ACameraThatSaysOkButKeepsItsValue_IsAFailure()
        {
            using (var camera = new FakeCamera { WebIgnoresTable = "VideoInOptions" })
                StringAssert.Contains(Throws<Exception>(() => new DahuaWeb(camera.DeviceUri, null).Set(1)).Message, "still reports Off (outdoor)");
        }

        [TestMethod]
        public void OtherCameras_HaveNone()
        {
            using (var camera = new FakeCamera { Web = null })
            {
                var web = new DahuaWeb(camera.DeviceUri, null);
                Assert.IsNull(DahuaWeb.Describe(web.Read()));
                Throws<NotOfferedException>(() => web.Set(1));
            }
        }

        [TestMethod]
        public void Login_IsByDigest_AndAWrongOneIsTriedOnlyOnce()
        {
            using (var camera = new FakeCamera { WebPassword = "right" })
            {
                var good = new DahuaWeb(camera.DeviceUri, new NetworkCredential("admin", "right"));
                good.Set(1);
                Assert.AreEqual("50 Hz", DahuaWeb.Describe(good.Read()));
                Assert.AreEqual(0, camera.WebLoginFailures);

                for (int i = 0; i < 5; i++)
                    Throws<WebLoginException>(() => new DahuaWeb(camera.DeviceUri, new NetworkCredential("admin", "wrong")).Read());
                Assert.AreEqual(1, camera.WebLoginFailures, "more could lock the account");
            }
        }
    }
}
