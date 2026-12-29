using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using odm.core;
using odm.ui.bulk;

namespace odm.tests
{
    /// <summary>Copying a camera's OSD text to its ONVIF name and hostname.</summary>
    [TestClass]
    public class NameCopyTests
    {
        static string Copy(FakeCamera camera, string text)
        {
            var session = new NvtSessionFactory(null).CreateSession(camera.DeviceUri);
            using (var finished = new ManualResetEvent(false))
            {
                string result = null;
                NameCopy.Apply(session, text, (note, err) => { result = err != null ? "failed: " + err.Message : note; finished.Set(); });
                Assert.IsTrue(finished.WaitOne(20000), "timed out");
                return result;
            }
        }

        [TestMethod]
        public void Hostname_KeepsWhatAHostnameCanHold()
        {
            Assert.AreEqual("Street-Cul", NameCopy.Hostname("Street-Cul"));
            Assert.AreEqual("Front-Door-2", NameCopy.Hostname("  Front Door #2 "));
            Assert.AreEqual("Cafe-Sud", NameCopy.Hostname("Café_Süd"));
            Assert.AreEqual("", NameCopy.Hostname("正门"));
            Assert.AreEqual(63, NameCopy.Hostname(new string('a', 80)).Length);
            Assert.AreEqual(62, NameCopy.Hostname(new string('a', 62) + " b").Length, "no hyphen at the end");
        }

        [TestMethod]
        public void Copy_SetsBothNames_KeepingOtherScopes()
        {
            using (var camera = new FakeCamera())
            {
                Assert.AreEqual("Names copied", Copy(camera, "Front Door"));
                Assert.AreEqual("Front-Door", camera.Hostname);
                CollectionAssert.Contains(camera.Scopes, "onvif://www.onvif.org/name/Front%20Door");
                CollectionAssert.DoesNotContain(camera.Scopes, "onvif://www.onvif.org/name/General");
                CollectionAssert.Contains(camera.Scopes, "onvif://www.onvif.org/location/country/china");

                Assert.AreEqual("Names copied", Copy(camera, "Front Door"));
                Assert.AreEqual(1, camera.Requests("SetHostname").Count, "nothing to change the second time");
                Assert.AreEqual(1, camera.Requests("SetScopes").Count);
            }
        }

        [TestMethod]
        public void Copy_SaysSo_WhenTheOnvifNameIsFixed()
        {
            using (var camera = new FakeCamera { NameIsFixed = true })
            {
                StringAssert.Contains(Copy(camera, "Street-T"), "only ODM shows the new one");
                CollectionAssert.Contains(camera.Scopes, "onvif://www.onvif.org/name/General");
                Assert.AreEqual("Street-T", camera.Hostname);
            }
        }

        [TestMethod]
        public void Preview_ListsNames_AndWarnsAboutSharedAndMissingOnes()
        {
            Func<string, string, KeyValuePair<string, string>> camera = (a, t) => new KeyValuePair<string, string>(a, t);
            var text = NameCopy.Preview(new[] { camera(".200", ""), camera(".201", "Street-T"), camera(".202", "Attic NW"), camera(".203", "street-t") });
            StringAssert.Contains(text, ".201:  Street-T\n");
            StringAssert.Contains(text, ".202:  Attic NW  (hostname Attic-NW)");
            StringAssert.Contains(text, "More than one camera shows \"Street-T\"");
            StringAssert.Contains(text, "1 without OSD text is left as it is.");
            StringAssert.Contains(NameCopy.Preview(Enumerable.Range(0, 30).Select(i => camera("." + i, "Cam " + i)).ToList()), "…and 10 more");
        }
    }
}
