using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using odm.core;
using odm.ui.bulk;
using odm.ui.core;

namespace odm.tests
{
    /// <summary>
    /// Opens the real Bulk edit and overlay windows against a fake camera: every tab must load,
    /// and edits must reach the camera. Saves screenshots to ODM_SCREENSHOTS when it is set.
    /// </summary>
    [TestClass]
    public class BulkWindowTests
    {
        static void OnUiThread(Action test)
        {
            Exception failure = null;
            var thread = new Thread(() =>
            {
                var dispatcher = Dispatcher.CurrentDispatcher;
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
                // In ODM an exception here closes the program.
                dispatcher.UnhandledException += (s, e) => { failure = failure ?? e.Exception; e.Handled = true; };
                try { test(); } catch (Exception e) { failure = failure ?? e; }
                dispatcher.InvokeShutdown();
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            if (failure != null) ExceptionDispatchInfo.Capture(failure).Throw();
        }

        static void Pump() { Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ContextIdle, new Action(() => { })); }

        static void WaitUntil(Func<bool> condition, string what)
        {
            var end = DateTime.UtcNow.AddSeconds(20);
            while (!condition())
            {
                Assert.IsTrue(DateTime.UtcNow < end, "timed out waiting for " + what);
                Pump();
                Thread.Sleep(15);
            }
            Pump();
        }

        static void Screenshot(Window window, string name)
        {
            var folder = Environment.GetEnvironmentVariable("ODM_SCREENSHOTS");
            if (string.IsNullOrEmpty(folder)) return;
            Directory.CreateDirectory(folder);
            var content = (FrameworkElement)window.Content;
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                var area = new Rect(0, 0, content.ActualWidth + 16, content.ActualHeight + 16);
                dc.DrawRectangle(Brushes.White, null, area);
                dc.DrawRectangle(new VisualBrush(content) { Stretch = Stretch.None }, null, new Rect(8, 8, content.ActualWidth, content.ActualHeight));
            }
            var bitmap = new RenderTargetBitmap((int)content.ActualWidth + 16, (int)content.ActualHeight + 16, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bitmap));
            using (var file = File.Create(Path.Combine(folder, name + ".png"))) png.Save(file);
        }

        static IEnumerable<T> Find<T>(DependencyObject root) where T : DependencyObject
        {
            foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            {
                if (child is T) yield return (T)child;
                foreach (var deeper in Find<T>(child)) yield return deeper;
            }
        }

        static BulkEditWindow Open(FakeCamera camera)
        {
            var session = new NvtSessionFactory(null).CreateSession(camera.DeviceUri);
            var window = new BulkEditWindow(new[] {
                new DeviceDescriptionHolder { session = session, Name = "General", Address = "192.168.193.202", Manufacturer = "General", DeviceModel = "IPC-Color4K-T" },
                new DeviceDescriptionHolder { Name = "Offline camera", Address = "192.168.193.250" } });
            window.Show();
            return window;
        }

        static BulkTab Show(BulkEditWindow window, string title)
        {
            var tabs = (TabControl)window.FindName("tabs");
            var item = tabs.Items.OfType<TabItem>().Single(t => (string)t.Header == title);
            tabs.SelectedItem = item;
            var tab = (BulkTab)item.Content;
            WaitUntil(() => tab.Rows.All(r => r.Pending == 0 && r.State != RowState.Busy), title + " to load");
            return tab;
        }

        static TextBox BeginEdit(BulkTab tab, string path)
        {
            var row = tab.Rows.First(r => r.Camera.IsConnected);
            var column = tab.Grid.Columns.Single(c => c.SortMemberPath == path);
            tab.Grid.Focus();
            tab.Grid.CurrentCell = new DataGridCellInfo(row, column);
            Assert.IsTrue(tab.Grid.BeginEdit(), "the cell opens for editing");
            return (TextBox)column.GetCellContent(row);
        }

        static void Press(UIElement target, Key key)
        {
            target.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(target), 0, key) { RoutedEvent = Keyboard.KeyDownEvent });
            Pump();
        }

        /// <summary>Edits a cell and commits or cancels it.</summary>
        static void EditCell(BulkTab tab, string path, string text, bool commit)
        {
            var row = tab.Rows.First(r => r.Camera.IsConnected);
            BeginEdit(tab, path).Text = text;
            if (commit) tab.Grid.CommitEdit(DataGridEditingUnit.Row, true);
            else { tab.Grid.CancelEdit(DataGridEditingUnit.Cell); tab.Grid.CancelEdit(DataGridEditingUnit.Row); }
            Pump();
            WaitUntil(() => row.Pending == 0, path + " to save");
        }

        [TestMethod]
        public void EveryTab_LoadsWithoutFailing()
        {
            using (var camera = new FakeCamera())
                OnUiThread(() =>
                {
                    var window = Open(camera);
                    var titles = ((TabControl)window.FindName("tabs")).Items.OfType<TabItem>().Select(t => (string)t.Header).ToList();
                    foreach (var title in titles)
                    {
                        var tab = Show(window, title);
                        Screenshot(window, "bulk-" + title.Replace(" ", "").Replace("&", "-"));
                        var row = tab.Rows.First(r => r.Camera.IsConnected);
                        Console.WriteLine(title + ": " + row.State + " " + row.Status);
                        Assert.AreNotEqual(RowState.Failed, row.State, title + ": " + row.Status);
                    }
                    var video = (VideoStreamingCategory.Row)Show(window, "Video streaming").Rows.First(r => r.Camera.IsConnected);
                    Assert.AreEqual("H.265", video.Encoding);
                    Assert.AreEqual("3840x2160", video.Resolution);
                    Assert.AreEqual("6144", video.Bitrate);
                    window.Close();
                });
        }

        [TestMethod]
        public void EditedCells_SaveToTheirCamera_AndEscDoesNot()
        {
            using (var camera = new FakeCamera())
                OnUiThread(() =>
                {
                    var window = Open(camera);
                    var tab = Show(window, "Identification");
                    var row = (IdentificationCategory.Row)tab.Rows.First(r => r.Camera.IsConnected);

                    EditCell(tab, "Name", "Not this", commit: false);
                    Assert.AreEqual("General", row.Name);
                    Assert.AreEqual(0, camera.Requests("SetScopes").Count, "Esc sends nothing");

                    EditCell(tab, "Name", "Front gate", commit: true);
                    Assert.AreEqual("Name saved", row.Status);
                    Assert.IsTrue(camera.Scopes.Contains("onvif://www.onvif.org/name/Front%20gate"), string.Join(" ", camera.Scopes.ToArray()));
                    Assert.IsFalse(row.Camera.IsSelected, "the camera needn't be ticked");

                    EditCell(tab, "Name", "", commit: true);
                    StringAssert.StartsWith(row.Status, "Not saved");
                    Assert.AreEqual("Front gate", row.Name);

                    tab = Show(window, "OSD");
                    EditCell(tab, "Text", "Street-N", commit: true);
                    CollectionAssert.AreEqual(new[] { "", "Street-N", "North gate" }, camera.OsdTexts, "only the overlay the cell shows");
                    Screenshot(window, "bulk-OSD-saved");
                    window.Close();
                });
        }

        [TestMethod]
        public void EnterKey_AndClickingOutOfTheGrid_Save()
        {
            using (var camera = new FakeCamera())
                OnUiThread(() =>
                {
                    var window = Open(camera);
                    var tab = Show(window, "Network");
                    var row = tab.Rows.First(r => r.Camera.IsConnected);
                    var box = BeginEdit(tab, "Hostname");
                    box.Text = "gate-1";
                    Press(box, Key.Enter);
                    WaitUntil(() => row.Pending == 0, "Enter to save");
                    Assert.AreEqual("gate-1", camera.Hostname);

                    window.Activate();
                    Pump();
                    box = BeginEdit(tab, "Hostname");
                    box.Focus();
                    box.Text = "gate-2";
                    var outside = Find<Button>(window).First(b => (string)b.Content == "All");
                    outside.Focus();
                    Pump();
                    if (window.IsActive)    // no desktop focus, nothing to leave
                    {
                        WaitUntil(() => row.Pending == 0 && camera.Hostname == "gate-2", "leaving the grid to save");
                        Assert.AreEqual("Hostname saved", row.Status);
                    }
                    window.Close();
                });
        }

        /// <summary>What Apply does after its confirmation prompt, on the connected camera.</summary>
        static string Apply(BulkTab tab)
        {
            var row = tab.Rows.First(r => r.Camera.IsConnected);
            var problem = tab.Category.PrepareApply(new[] { row });
            Assert.IsNull(problem, problem);
            string result = null;
            tab.Category.Apply(row, (note, err) => result = err != null ? "failed: " + err.Message : note ?? "Applied");
            WaitUntil(() => result != null, "the change to apply");
            return tab.Category.Describe() + " -> " + result;
        }

        [TestMethod]
        public void TimeZone_CanBeTypedInTheCell_AndInTheBox()
        {
            using (var camera = new FakeCamera())
                OnUiThread(() =>
                {
                    var window = Open(camera);
                    var tab = Show(window, "Date & time");
                    var row = tab.Rows.First(r => r.Camera.IsConnected);
                    EditCell(tab, "TimeZone", "CST6CDT,M12.1.0,M2.1.0", commit: true);
                    Assert.AreEqual("Time zone saved", row.Status);
                    Assert.AreEqual("CST6CDT,M12.1.0,M2.1.0", camera.TimeZoneText);
                    Assert.AreEqual("NTP", (string)camera.Requests("SetSystemDateAndTime").Single().Body.Elements().First(), "the clock stays on its time server");

                    EditCell(tab, "TimeZone", "Central", commit: true);
                    StringAssert.StartsWith(row.Status, "Not saved: \"Central\" is not a POSIX time zone");
                    Assert.AreEqual("CST6CDT,M12.1.0,M2.1.0", ((DateTimeCategory.Row)row).TimeZone);

                    Find<ComboBox>(tab).First().Text = "CST6CDT,M3.2.0,M11.1.0";
                    StringAssert.EndsWith(Apply(tab), "-> Applied");
                    Assert.AreEqual("CST6CDT,M3.2.0,M11.1.0", camera.TimeZoneText);
                    window.Close();
                });
        }

        [TestMethod]
        public void Apply_ChangesAnH265Stream_AndPlacesText_OnThisKindOfCamera()
        {
            using (var camera = new FakeCamera())
                OnUiThread(() =>
                {
                    var window = Open(camera);
                    var tab = Show(window, "Video streaming");
                    Find<TextBox>(tab).ElementAt(2).Text = "4096";
                    Assert.AreEqual("set bitrate 4096 kbps on profile 1 -> Applied", Apply(tab));
                    var encoder = global::onvif.services.Media2Video.ParseConfiguration(camera.EncoderState("enc0"));
                    Assert.AreEqual(global::onvif.services.VideoEncoding.h265, encoder.encoding);
                    Assert.AreEqual(4096, encoder.rateControl.bitrateLimit);

                    tab = Show(window, "Imaging");
                    Assert.AreEqual("Off (outdoor)", ((ImagingCategory.Row)tab.Rows.First(r => r.Camera.IsConnected)).AntiFlicker);
                    Find<ComboBox>(tab).Last().SelectedIndex = 3;
                    Assert.AreEqual("set anti-flicker 60 Hz -> Applied", Apply(tab));
                    Assert.AreEqual("2", camera.Web["VideoInOptions[0].NightOptions.AntiFlicker"]);
                    Assert.AreEqual(0, camera.Requests("SetImagingSettings").Count, "only what was asked");

                    tab = Show(window, "OSD");
                    var choices = Find<ComboBox>(tab).ToList();
                    choices[0].SelectedIndex = 2;   // Show this text:
                    Find<TextBox>(tab).First().Text = "Site 12";
                    choices[1].SelectedIndex = 2;   // Upper right
                    Assert.AreEqual("show \"Site 12\" at the upper right -> Applied", Apply(tab));
                    CollectionAssert.AreEqual(new[] { "", "Site 12", "North gate" }, camera.OsdTexts);
                    window.Close();
                });
        }

        [TestMethod]
        public void CopyTextToNames_ShowsThePlan_ThenRenamesTheTickedCamera()
        {
            using (var camera = new FakeCamera())
                OnUiThread(() =>
                {
                    var window = Open(camera);
                    Assert.AreEqual("General", ((IdentificationCategory.Row)Show(window, "Identification").Rows.First(r => r.Camera.IsConnected)).Name);
                    var tab = Show(window, "OSD");
                    var row = tab.Rows.First(r => r.Camera.IsConnected);
                    row.Camera.IsSelected = true;
                    string asked = null;
                    var button = Find<Button>(tab).Single(b => (string)b.Content == "Copy text to names");

                    tab.Confirm = (question, disruptive) => { asked = question; return false; };
                    button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    Pump();
                    StringAssert.Contains(asked, "192.168.193.202:  Street-Cul");
                    Assert.AreEqual(0, camera.Requests("SetScopes").Count + camera.Requests("SetHostname").Count, "No means no");

                    tab.Confirm = (question, disruptive) => true;
                    button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    WaitUntil(() => !tab.IsApplying && row.State != RowState.Busy, "the names to copy");
                    Assert.AreEqual("Names copied", row.Status);
                    Assert.AreEqual("Street-Cul", camera.Hostname);
                    Screenshot(window, "bulk-OSD-names");

                    Assert.AreEqual("Street-Cul", ((IdentificationCategory.Row)Show(window, "Identification").Rows.First(r => r.Camera.IsConnected)).Name,
                        "a tab read earlier is read again");
                    Assert.IsTrue(window.NeedsDeviceListRefresh);
                    window.Close();
                });
        }

        static string TempFolder() { return Path.Combine(Path.GetTempPath(), "odm-check-" + Guid.NewGuid().ToString("N")); }

        [TestMethod]
        public void ConnectionCheck_ShowsWhichCameraHasAClockProblem_AndLogsIt()
        {
            using (var healthy = new FakeCamera { OnvifPassword = "right", TimeZoneText = "CST6CDT,M3.2.0,M11.1.0" })
            using (var shifted = new FakeCamera { OnvifPassword = "right", ClockOffset = TimeSpan.FromHours(1), LocalOffset = TimeSpan.FromHours(-6),
                TimeZoneText = "GMT-06:00PDT,M3.2.0/02:00:00,M11.1.0/02:00:00" })
                OnUiThread(() =>
                {
                    var login = new System.Net.NetworkCredential("admin", "right");
                    var window = new ConnectionCheckWindow(new[] {
                        new ConnectionCheckWindow.Target { Name = "Street-Cul", Address = "192.168.193.202", Device = healthy.DeviceUri, Login = login },
                        new ConnectionCheckWindow.Target { Name = "Attic-NW", Address = "192.168.193.203", Device = shifted.DeviceUri, Login = login } },
                        TempFolder(), ConnectionCheckTests.Fast());
                    window.Show();
                    WaitUntil(() => window.Rows[0].Status == "Connected" && window.Rows[1].Login == "Refused: clock", "both cameras' results");
                    healthy.Motion();
                    WaitUntil(() => window.Rows[0].Events.StartsWith("1 (1 motion)"), "motion");
                    Assert.IsFalse(window.Rows[0].IsProblem);
                    Assert.IsTrue(window.Rows[1].IsProblem);
                    StringAssert.Contains(window.Rows[1].Finding, "12 h 0 min off");
                    Assert.IsTrue(window.Lines.Any(l => l.What == "Login refused because of the clock"));
                    Screenshot(window, "connection-check");

                    var path = window.LogPath;
                    window.Confirm = question => false;
                    window.Close();
                    Assert.IsTrue(window.IsRunning, "No keeps it running");
                    window.Confirm = question => true;
                    window.Close();
                    WaitUntil(() => { try { return File.ReadAllLines(path).Count(l => l.Contains("Check stopped")) == 2; } catch (IOException) { return false; } }, "the log to finish");
                    Directory.Delete(Path.GetDirectoryName(path), true);
                });
        }

        [TestMethod]
        public void ConnectionCheckButton_OpensForTheTickedCamera_AndOutlivesTheBulkWindow()
        {
            using (var camera = new FakeCamera())
                OnUiThread(() =>
                {
                    var window = Open(camera);
                    window.CheckLogFolder = TempFolder();
                    Show(window, "Capabilities").Rows.First(r => r.Camera.IsConnected).Camera.IsSelected = true;
                    Find<Button>(window).Single(b => (string)b.Content == "Connection check…").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    Pump();
                    var check = PresentationSource.CurrentSources.OfType<PresentationSource>().Select(s => s.RootVisual).OfType<ConnectionCheckWindow>().Single();
                    window.Close();
                    WaitUntil(() => check.Rows.Single().Status == "Connected", "the check to connect");
                    check.Confirm = question => true;
                    check.Close();
                });
        }

        [TestMethod]
        public void OverlayEditor_ListsEveryOverlay_ChangesAddsAndMoves()
        {
            using (var camera = new FakeCamera())
                OnUiThread(() =>
                {
                    var session = new NvtSessionFactory(null).CreateSession(camera.DeviceUri);
                    var window = new OsdEditorWindow(session, "vsc0", "General (192.168.193.202)");
                    window.Show();
                    WaitUntil(() => window.Items.Count == 3 && window.IsEnabled, "the overlays");
                    var grid = Find<DataGrid>(window).Single();
                    var text = Find<TextBox>(window).First();
                    Action<string> click = label => { Find<Button>(window).Single(b => (string)b.Content == label).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); Pump(); };

                    grid.SelectedIndex = 2;
                    Pump();
                    Assert.AreEqual("North gate", text.Text);
                    Screenshot(window, "overlay-editor");
                    text.Text = "South gate";
                    click("Save");
                    WaitUntil(() => window.IsEnabled && window.Status.StartsWith("Saved."), "the change: " + window.Status);
                    CollectionAssert.AreEqual(new[] { "", "Street-Cul", "South gate" }, camera.OsdTexts);
                    Assert.AreEqual(0.5, window.Items[2].Osd.Y, "an untouched position stays put");

                    click("Add text");
                    text.Text = "Camera 7";
                    click("Save");
                    WaitUntil(() => window.IsEnabled && window.Items.Count == 4 && !window.Items[3].IsNew, "the new overlay: " + window.Status);
                    Assert.AreEqual("Camera 7", window.Items[3].Osd.PlainText);
                    Assert.AreEqual("Custom", window.Items[3].Osd.Position, "this camera takes only custom positions");
                    window.Close();
                });
        }
    }
}
