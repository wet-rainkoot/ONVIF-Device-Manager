using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using odm.ui.bulk;

namespace odm.tests
{
    /// <summary>The connection check against a camera whose clock, login or events go wrong.</summary>
    [TestClass]
    public class ConnectionCheckTests
    {
        internal static ConnectionMonitor.Timing Fast()
        {
            return new ConnectionMonitor.Timing {
                PullSeconds = 1, ReadClock = TimeSpan.FromMilliseconds(100), Renew = TimeSpan.FromMilliseconds(100),
                RetryFirst = TimeSpan.FromMilliseconds(50), RetryLast = TimeSpan.FromMilliseconds(200) };
        }

        sealed class Check : IDisposable
        {
            public readonly List<CheckEntry> Entries = new List<CheckEntry>();
            public readonly ConnectionMonitor Monitor;

            public Check(FakeCamera camera, string password = "right")
            {
                Monitor = new ConnectionMonitor(camera.DeviceUri, new NetworkCredential("admin", password), e => { lock (Entries) Entries.Add(e); }, Fast());
            }

            public List<CheckEntry> Of(string what) { lock (Entries) return Entries.Where(e => e.What == what).ToList(); }

            public CheckEntry Wait(string what, int count = 1)
            {
                WaitFor(() => Of(what).Count >= count, what);
                return Of(what)[count - 1];
            }

            public void WaitFor(Func<bool> condition, string what)
            {
                for (int i = 0; i < 500 && !condition(); i++) Thread.Sleep(20);
                lock (Entries) Assert.IsTrue(condition(), "timed out waiting for " + what + ": " + string.Join(" | ", Entries.Select(e => e.What + ": " + e.Detail).ToArray()));
            }

            public void Dispose()
            {
                Monitor.Dispose();
                Assert.IsTrue(Monitor.WaitUntilStopped(10000), "the check stops");
            }
        }

        [TestMethod]
        public void HealthyCamera_ConnectsRenewsAndReceivesMotion()
        {
            using (var camera = new FakeCamera { OnvifPassword = "right", TimeZoneText = "CST6CDT,M3.2.0,M11.1.0" })
            {
                using (var check = new Check(camera))
                {
                    check.Wait("Events connected");
                    camera.Motion();
                    check.WaitFor(() => check.Monitor.Snapshot().Events.StartsWith("1 (1 motion)"), "motion");
                    check.WaitFor(() => camera.Requests("Renew").Count > 1, "renewals");
                    var state = check.Monitor.Snapshot();
                    Assert.AreEqual("Connected", state.Status);
                    Assert.AreEqual("Accepted", state.Login);
                    Assert.IsFalse(state.IsProblem);
                    Assert.AreEqual("", state.Finding);
                    lock (check.Entries) Assert.IsFalse(check.Entries.Any(e => e.IsProblem));
                }
                Assert.AreEqual(0, camera.Subscriptions, "the subscription is given back");
                Assert.AreEqual(0, camera.LoginFailures);
            }
        }

        [TestMethod]
        public void ClockAnHourOff_LoginRefused_IsBlamedOnTheClock_AndNotRepeated()
        {
            using (var camera = new FakeCamera { OnvifPassword = "right", ClockOffset = TimeSpan.FromHours(1) })
            using (var check = new Check(camera))
            {
                var refused = check.Wait("Login refused because of the clock");
                StringAssert.Contains(refused.Detail, "1 h 0 min ahead");
                StringAssert.Contains(refused.Exchange, "Sender not Authorized");
                StringAssert.Contains(refused.Exchange, "#PasswordDigest\">(removed)<", "the digest stays out of the log");
                StringAssert.Contains(check.Of("Clock").Single().Detail, "whole number of hours");
                check.WaitFor(() => camera.Requests("GetSystemDateAndTime").Count > 6, "more clock readings");
                Assert.AreEqual(1, camera.LoginFailures, "more could lock the account");

                camera.ClockOffset = TimeSpan.Zero;     // as when daylight saving ends
                check.Wait("Events connected");
                Assert.AreEqual("Accepted", check.Monitor.Snapshot().Login);
            }
        }

        [TestMethod]
        public void ClockJumpingWhileConnected_ShowsTheDropAndItsCause()
        {
            using (var camera = new FakeCamera { OnvifPassword = "right" })
            using (var check = new Check(camera))
            {
                check.Wait("Events connected");
                camera.ClockOffset = TimeSpan.FromHours(-1);    // as when daylight saving starts
                var dropped = check.Wait("Events dropped");
                StringAssert.Contains(dropped.Detail, "Sender not Authorized");
                check.Wait("Login refused because of the clock");
                StringAssert.Contains(check.Wait("Clock jumped").Detail, "1 h 0 min behind");
                Assert.AreEqual(1, check.Monitor.Snapshot().Drops);
            }
        }

        [TestMethod]
        public void ClockOff_ButLoginNotChecked_FindsTheExpiryAndEventTimes()
        {
            using (var camera = new FakeCamera { ClockOffset = TimeSpan.FromHours(-1) })
            using (var check = new Check(camera))
            {
                StringAssert.Contains(check.Wait("Subscription expiry").Detail, "in the past by this PC's clock");
                camera.Motion();
                StringAssert.Contains(check.Wait("Event times").Detail, "behind this PC");
                StringAssert.StartsWith(check.Monitor.Snapshot().Status, "Connected, but the clock is 1 h 0 min behind");
            }
        }

        [TestMethod]
        public void NtpThatDoesNotWork_IsPointedOut()
        {
            using (var camera = new FakeCamera { ClockOffset = TimeSpan.FromSeconds(116) })
            using (var check = new Check(camera))
            {
                StringAssert.Contains(check.Wait("Time server").Detail, "1 min 56 s ahead of this PC. It probably isn't reaching the server.");
                camera.ClockOffset = TimeSpan.Zero;
                Assert.AreEqual("Fine again", check.Wait("Time server", 2).Detail);
            }
        }

        [TestMethod]
        public void WrongPassword_IsNotAClockProblem_AndIsTriedOnce()
        {
            using (var camera = new FakeCamera { OnvifPassword = "right" })
            using (var check = new Check(camera, "wrong"))
            {
                check.Wait("Login refused");
                check.WaitFor(() => camera.Requests("GetSystemDateAndTime").Count > 6, "more clock readings");
                Assert.AreEqual(1, camera.LoginFailures);
            }
        }

        [TestMethod]
        public void LostSubscription_IsLoggedAndReconnected()
        {
            using (var camera = new FakeCamera { OnvifPassword = "right", RenewWorks = false })
            using (var check = new Check(camera))
            {
                check.Wait("Events connected");
                check.Wait("Renew not supported");
                camera.DropSubscriptions();
                StringAssert.Contains(check.Wait("Events dropped").Detail, "The subscription does not exist");
                check.Wait("Events connected", 2);
            }
        }

        [TestMethod]
        public void ZoneMismatch_CatchesTheReversedSign()
        {
            var utc = new DateTime(2026, 7, 1, 18, 0, 0, DateTimeKind.Utc);
            var text = ConnectionMonitor.ZoneMismatch(utc, utc.AddHours(-5), "GMT-06:00PDT,M3.2.0/02:00:00,M11.1.0/02:00:00", true);
            StringAssert.Contains(text, "means UTC+07:00, but the camera's local time is UTC-05:00");
            StringAssert.Contains(text, "12 h 0 min off");
            Assert.IsNull(ConnectionMonitor.ZoneMismatch(utc, utc.AddHours(-5), "CST6CDT,M3.2.0,M11.1.0", true));
            Assert.IsNull(ConnectionMonitor.ZoneMismatch(utc, null, "CST6CDT,M3.2.0,M11.1.0", true));
        }

        [TestMethod]
        public void WholeHours_AndDurations()
        {
            Assert.IsTrue(ConnectionMonitor.IsWholeHours(TimeSpan.FromMinutes(-59.5)));
            Assert.IsTrue(ConnectionMonitor.IsWholeHours(TimeSpan.FromHours(12)));
            Assert.IsFalse(ConnectionMonitor.IsWholeHours(TimeSpan.FromMinutes(75)));
            Assert.IsFalse(ConnectionMonitor.IsWholeHours(TimeSpan.FromSeconds(20)));
            Assert.AreEqual("in sync with this PC", ConnectionMonitor.Offset(TimeSpan.FromSeconds(-1)));
        }

        [TestMethod]
        public void Log_IsASafeTable_WithExchangesBesideIt()
        {
            var folder = Path.Combine(Path.GetTempPath(), "odm-check-" + Guid.NewGuid().ToString("N"));
            try
            {
                using (var log = new ConnectionLog(folder))
                {
                    log.Write("Street, \"Cul\"", "10.0.0.1", new CheckEntry { Utc = new DateTime(2026, 7, 1, 18, 0, 0, DateTimeKind.Utc), What = "Clock", Detail = "=cmd()", Offset = TimeSpan.FromHours(-1), IsProblem = true, Exchange = "POST x" });
                    log.Dispose();
                    log.Write("late", "", new CheckEntry());
                    var lines = File.ReadAllLines(log.TablePath);
                    Assert.AreEqual(2, lines.Length);
                    StringAssert.Contains(lines[1], ",2026-07-01 18:00:00,\"Street, \"\"Cul\"\"\",10.0.0.1,yes,Clock,'=cmd(),-3600,");
                    StringAssert.Contains(File.ReadAllText(log.DetailsPath), "POST x");
                }
            }
            finally { Directory.Delete(folder, true); }
        }
    }
}
