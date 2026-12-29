using System;
using System.Collections.Generic;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using odm.ui.bulk;
using Onvif = onvif.services;

namespace odm.tests
{
    /// <summary>
    /// The parts of the bulk edit window that don't need a camera or a screen: the job queue
    /// that limits how many cameras are contacted at once, the helpers that combine ONVIF
    /// calls, and the text shown in the grid.
    /// </summary>
    [TestClass]
    public class BulkEditTests
    {
        sealed class Flag : IDisposable
        {
            public bool Disposed;
            public void Dispose() { Disposed = true; }
        }

        // ------------------------------------------------------------------
        // BulkQueue
        // ------------------------------------------------------------------

        [TestMethod]
        public void Queue_RunsAtMostMaxParallel_AndEveryJobEventually()
        {
            var queue = new BulkQueue();
            var waiting = new List<Action>();
            int active = 0, maxActive = 0, started = 0;
            for (int i = 0; i < 20; i++)
            {
                queue.Add(done =>
                {
                    started++;
                    active++;
                    maxActive = Math.Max(maxActive, active);
                    waiting.Add(() => { active--; done(); });
                    return new Flag();
                });
            }
            Assert.AreEqual(BulkQueue.MaxParallel, started, "only MaxParallel jobs start at first");

            while (waiting.Count > 0)
            {
                var next = waiting[0];
                waiting.RemoveAt(0);
                next();
            }

            Assert.AreEqual(20, started);
            Assert.AreEqual(BulkQueue.MaxParallel, maxActive);
            Assert.IsTrue(queue.IsIdle);
        }

        [TestMethod]
        public void Queue_DoneCalledTwice_FreesOneSlotOnly()
        {
            var queue = new BulkQueue();
            Action first = null;
            int started = 0;
            queue.Add(done => { started++; first = done; return null; });
            for (int i = 0; i < BulkQueue.MaxParallel; i++)
                queue.Add(done => { started++; return null; });
            Assert.AreEqual(BulkQueue.MaxParallel, started);

            first();
            first();

            Assert.AreEqual(BulkQueue.MaxParallel + 1, started, "a second done must not start another job");
        }

        [TestMethod]
        public void Queue_JobThatFinishesImmediately_OrThrows_DoesNotStall()
        {
            var queue = new BulkQueue();
            int ran = 0;
            for (int i = 0; i < 10; i++)
                queue.Add(done => { ran++; done(); return null; });
            for (int i = 0; i < 10; i++)
                queue.Add(done => { ran++; throw new InvalidOperationException("boom"); });
            queue.Add(done => { ran++; done(); return null; });

            Assert.AreEqual(21, ran);
            Assert.IsTrue(queue.IsIdle);
        }

        [TestMethod]
        public void Queue_Dispose_CancelsRunningAndDropsPending()
        {
            var queue = new BulkQueue();
            var running = new List<Flag>();
            int started = 0;
            for (int i = 0; i < BulkQueue.MaxParallel + 3; i++)
                queue.Add(done => { started++; var f = new Flag(); running.Add(f); return f; });

            queue.Dispose();
            queue.Add(done => { started++; return null; });

            Assert.AreEqual(BulkQueue.MaxParallel, started);
            Assert.IsTrue(running.TrueForAll(f => f.Disposed));
        }

        // ------------------------------------------------------------------
        // Bulk.All / Bulk.Sequence
        // ------------------------------------------------------------------

        static Func<Action<Exception>, IDisposable> Part(List<Action<Exception>> parts)
        {
            return d => { parts.Add(d); return new Flag(); };
        }

        [TestMethod]
        public void All_EverySucceeded_ReportsNull()
        {
            var parts = new List<Action<Exception>>();
            Exception result = new Exception("not called");
            Bulk.All(e => result = e, Part(parts), Part(parts));
            parts[1](null);
            parts[0](null);
            Assert.IsNull(result);
        }

        [TestMethod]
        public void All_SomeFailed_ReportsPartial_EveryFailed_ReportsTheError()
        {
            var parts = new List<Action<Exception>>();
            Exception result = null;
            Bulk.All(e => result = e, Part(parts), Part(parts));
            parts[0](new Exception("no NTP"));
            parts[1](null);
            Assert.IsInstanceOfType(result, typeof(PartialLoadException));

            parts.Clear();
            var boom = new Exception("offline");
            Bulk.All(e => result = e, Part(parts), Part(parts));
            parts[0](boom);
            parts[1](new Exception("offline too"));
            Assert.AreSame(boom, result);
        }

        [TestMethod]
        public void All_IsReportedOnceOnlyAfterEveryPart()
        {
            var parts = new List<Action<Exception>>();
            int calls = 0;
            Bulk.All(e => calls++, Part(parts), Part(parts));
            parts[0](null);
            parts[0](null);
            Assert.AreEqual(0, calls, "a part reporting twice must not count as two parts");
            parts[1](null);
            Assert.AreEqual(1, calls);
        }

        [TestMethod]
        public void All_PartsThatFinishAtOnceAndReturnNull_DoNotThrow()
        {
            // Regression: Capabilities probes for features a camera doesn't offer finish at
            // once and return null. Bulk.All passed that to CompositeDisposable.Add, which
            // threw on the UI thread and closed ODM as the Bulk edit window opened.
            Exception result = new Exception("not called");
            var pending = new List<Action<Exception>>();

            Bulk.All(e => result = e,
                d => { d(null); return null; },
                d => { pending.Add(d); return new Flag(); },
                d => { d(null); return null; });
            pending[0](null);

            Assert.IsNull(result);
        }

        [TestMethod]
        public void Guard_AnErrorWhileHandlingAReply_GoesToOnError()
        {
            // Regression safety net: a mistake reading one camera's reply must become that
            // camera's failure, not an exception on the UI thread.
            Exception reported = null;
            var boom = new NullReferenceException("vendor sent no time zone");
            var handler = Bulk.Guard<int>(v => { throw boom; }, e => reported = e);

            handler(42);

            Assert.AreSame(boom, reported);
        }

        [TestMethod]
        public void Sequence_RunsInOrder_AndStopsAtFirstFailure()
        {
            var order = new List<int>();
            var pending = new List<Action<Exception>>();
            Exception result = new Exception("not called");
            var steps = new List<Func<Action<Exception>, IDisposable>>();
            for (int i = 0; i < 3; i++)
            {
                int n = i;
                steps.Add(d => { order.Add(n); pending.Add(d); return new Flag(); });
            }

            Bulk.Sequence(e => result = e, steps);
            CollectionAssert.AreEqual(new[] { 0 }, order, "the second step waits for the first");
            pending[0](null);
            var fail = new Exception("SetNTP refused");
            pending[1](fail);

            CollectionAssert.AreEqual(new[] { 0, 1 }, order, "a failure stops the sequence");
            Assert.AreSame(fail, result);
        }

        [TestMethod]
        public void Sequence_AStepThatFinishesAtOnce_DoesNotCancelTheNext()
        {
            // Regression: copying a name a camera already had never finished.
            var second = new Flag();
            Action<Exception> finishSecond = null;
            Exception result = new Exception("not called");
            var all = Bulk.Sequence(e => result = e, new List<Func<Action<Exception>, IDisposable>> {
                d => { d(null); return null; },
                d => { finishSecond = d; return second; }
            });
            Assert.IsFalse(second.Disposed, "the second step is still running");
            finishSecond(null);
            Assert.IsNull(result);
            all.Dispose();
            Assert.IsTrue(second.Disposed);
        }

        [TestMethod]
        public void Sequence_AllSucceed_ReportsNull()
        {
            Exception result = new Exception("not called");
            var steps = new List<Func<Action<Exception>, IDisposable>> {
                d => { d(null); return null; },
                d => { d(null); return null; }
            };
            Bulk.Sequence(e => result = e, steps);
            Assert.IsNull(result);
        }

        // ------------------------------------------------------------------
        // BulkFormat
        // ------------------------------------------------------------------

        [TestMethod]
        public void ClockOffset_ReadsNaturally()
        {
            Assert.AreEqual("in sync", BulkFormat.ClockOffset(TimeSpan.FromMilliseconds(900)));
            Assert.AreEqual("+4 s", BulkFormat.ClockOffset(TimeSpan.FromSeconds(4)));
            Assert.AreEqual("-1 min 15 s", BulkFormat.ClockOffset(TimeSpan.FromSeconds(-75)));
            Assert.AreEqual("+8 h 0 min", BulkFormat.ClockOffset(TimeSpan.FromHours(8)));
            Assert.AreEqual("-2 days", BulkFormat.ClockOffset(TimeSpan.FromDays(-2.5)));
        }

        [TestMethod]
        public void ToNetworkHost_TellsAddressesFromNames()
        {
            var v4 = BulkFormat.ToNetworkHost("192.168.1.10");
            Assert.AreEqual(Onvif.NetworkHostType.iPv4, v4.type);
            Assert.AreEqual("192.168.1.10", v4.iPv4Address);

            var v6 = BulkFormat.ToNetworkHost("2001:db8::1");
            Assert.AreEqual(Onvif.NetworkHostType.iPv6, v6.type);
            Assert.AreEqual("2001:db8::1", v6.iPv6Address);

            var name = BulkFormat.ToNetworkHost("pool.ntp.org");
            Assert.AreEqual(Onvif.NetworkHostType.dns, name.type);
            Assert.AreEqual("pool.ntp.org", name.dnSname);
        }

        [TestMethod]
        public void TimeServers_ShowsDhcpManualOrNone()
        {
            var dhcp = new Onvif.NTPInformation {
                fromDHCP = true,
                ntpFromDHCP = new[] { BulkFormat.ToNetworkHost("10.0.0.1") }
            };
            Assert.AreEqual("DHCP: 10.0.0.1", BulkFormat.TimeServers(dhcp));

            var manual = new Onvif.NTPInformation {
                fromDHCP = false,
                ntpManual = new[] { BulkFormat.ToNetworkHost("pool.ntp.org"), BulkFormat.ToNetworkHost("10.0.0.2") }
            };
            Assert.AreEqual("pool.ntp.org, 10.0.0.2", BulkFormat.TimeServers(manual));

            Assert.AreEqual("none", BulkFormat.TimeServers(new Onvif.NTPInformation { fromDHCP = false }));
        }
    }
}
