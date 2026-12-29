# Bulk Edit: Settings Grid for Many Cameras

ODM's pages show and change one camera at a time. **Bulk edit** shows a setting page as a grid,
one row per camera, and applies a change to every ticked camera at once. Typical uses: set the
time zone on all cameras of one model, change a user's password everywhere, or compare firmware
versions across a site.

---

## Opening it

The **Bulk edit** button in the device list footer opens the window for the cameras the list
currently shows, so the list's search box (name, location or address) narrows them first.

The window is modal. When it closes after a change the device list only shows after a refresh
(new names, new passwords), the list refreshes itself.

---

## Layout

- **Selection bar** (top, shared by every tab): All, None, or "Select only these" for a
  manufacturer and model. Cameras ODM couldn't connect to are listed but can't be ticked.
- **One tab per ONVIF page.** Each tab reads its values from every camera when first shown, in a
  grid with the camera's name, address and model, the page's values, and a Status column.
- **Cells marked ✎** (name, location, time zone, hostname, OSD text) change one camera: double-click, type,
  and it saves to that camera on Enter or on leaving the cell. Esc cancels. The camera needn't be
  ticked. If the camera refuses, the cell goes back to what the camera has and Status says why.
- **Under the grid**, the tab's editor changes many cameras. **Apply** asks for confirmation,
  then sends the change to every ticked camera. Each row shows its own result: green for applied,
  orange for applied with a note (a value limited to the camera's range), red for failed.
- **Copy text to names** (OSD tab) gives each ticked camera's ONVIF name and hostname the text it
  shows on its video, often the only name a person chose. The prompt lists what each camera would
  be called. See "Copying the OSD text to names" below.
- **Select failed** ticks just the cameras whose last action failed, to retry them.
- **Connection check…** (selection bar) watches the ticked cameras for clock, login and event
  problems; see [connection-check.md](connection-check.md).
- **Copy table** copies every row with headers, to paste into a spreadsheet.

| Tab | Shows | Changes |
|---|---|---|
| Capabilities | ONVIF profiles claimed (S, T, G, M…), services and versions, and for each feature whether its read call works: ✓, ✗ with the camera's reason, or — not offered | Nothing: read-only |
| Identification | Name, location, firmware, serial, hardware, MAC, IP | Name and location per cell, or one location for all |
| Date & time | Time zone, DST, NTP/manual clock, camera time, clock offset from this PC, time servers | Time zone per cell (POSIX, such as `CST6CDT,M3.2.0,M11.1.0`), or time zone and DST for all; optionally set clocks to this PC's time, or switch to NTP with a given server |
| Network | Hostname, IP addresses, MAC, DNS, time servers, ports, discovery mode | Hostname (per cell), DNS servers, time servers, discovery mode |
| Users | The login ODM signs in with; every user on the camera | One user's password on all ticked cameras, creating the user where missing if asked |
| Video streaming | Profile 1, 2 or 3: encoding, resolution, frame rate, bitrate, GOP, quality | Any of resolution, frame rate, bitrate, GOP, quality |
| Imaging | Brightness, contrast, saturation, sharpness, IR cut filter, WDR, backlight compensation, anti-flicker (50/60 Hz, Dahua-based cameras only) | Any of those |
| Motion | The motion module or rule with a Sensitivity setting on profile 1 (e.g. `tt:CellMotionEngine`), and the motion rule's alarm delays | Sensitivity, alarm on/off delays |
| OSD | Text overlay and position, date/time overlay, formats and position, other overlays, what the camera allows | Text per cell; each camera's ONVIF name or one text for all; show the date/time; remove either; **Edit overlays…** for every overlay on one camera |
| Maintenance | Firmware, hardware, serial | Reboot |

Firmware upgrade and settings restore for many cameras already have their own windows (Batch
upgrade and Batch restore, under Background tasks), so Maintenance doesn't repeat them.

A camera that doesn't offer a tab's feature at all (no analytics configuration, no OSD over
ONVIF) shows a grey **Not offered** status rather than a failure, and Apply skips it. Each
channel's link list also has **On-screen display (OSD)**, which opens the overlay editor for that
channel's video source.

---

## Design decisions

### Every call is one the single-camera page already makes

Each tab sends the same ONVIF requests as the matching page, built the same way:

- **Date & time** sends `SetSystemDateAndTime` with the time zone string the Date/Time page
  would send for the same choice (`TimeZoneViewModel`, including `custom-time-zones.xml`).
  "Keep each camera's clock setting" keeps NTP cameras on NTP, and sends manual cameras their
  own clock, moved on by the time since it was read.
- **Video streaming** keeps the encoding (H.265 included, see
  [h265-hevc.md](h265-hevc.md)), and limits frame rate, GOP and quality to the ranges
  from `GetVideoEncoderConfigurationOptions`, as `VideoSettingsActivity` does. A resolution the
  camera doesn't offer is an error for that camera rather than a guess.
- **Imaging** reads the current `ImagingSettings20`, changes only the chosen fields, and writes
  it back, as `ImagingSettingsActivity` does. Values are limited to `GetOptions` ranges.

So if a change works on one camera's page, the bulk tab does the same thing to every ticked
camera. If a camera rejects it there, it rejects it here.

### Each camera uses its own session and login

Rows use the session the device list created for the camera, which signed in with the stored
login that worked for it (see [credentials.md](../credentials.md)). Different cameras can
have different passwords.

### Changing a password

The Users tab reads each camera's users first, so `SetUser` keeps each account's level. When
the changed user is the one ODM signs in with, that camera's session is marked stale: nothing
more is sent to it, and its row says it reconnects when the device list refreshes. With "Save
this login" ticked (the default), the new login is added to the stored logins as soon as the
first camera accepts it, so closing the window early can't strand cameras on a password ODM
doesn't know.

### Copying the OSD text to names

A camera has several unrelated names: the ONVIF name (Identification tab; some cameras report only
a brand there), the hostname (Network tab), and the text on its video. `NameCopy` copies the text
to the other two and reads both back:

- The hostname is the text with accents dropped and everything but letters and digits turned into
  hyphens, up to 63 characters. A text with nothing usable leaves the hostname alone.
- Where the ONVIF name is fixed, `SetIdentity` stores ODM's own name (an `odm:name:` scope) beside
  it. The status then says that only ODM shows the new name.
- One name failing doesn't stop the other; the status says which one failed.
- Other tabs read their values again when next opened, and the device list refreshes on close.

### Not editable in bulk: IP addresses and gateways

A wrong address or gateway applied to many cameras could cut them all off. The Network tab
shows addresses but leaves changing them to each camera's Network page.

### A few cameras at a time

`BulkQueue` runs at most 6 cameras' jobs at once, so a long camera list doesn't open hundreds
of connections. All jobs start, and their callbacks return, on the UI thread, so the queue
needs no locks.

---

## Code

| File | Role |
|---|---|
| `odm/odm.ui.views/bulk/Bulk.cs` | `BulkCamera`, `BulkRow`, `BulkQueue`, `BulkCategory` (the tab contract), call helpers |
| `odm/odm.ui.views/bulk/BulkTab.cs` | One tab's grid, editor area, load and apply flow |
| `odm/odm.ui.views/bulk/BulkEditWindow.xaml(.cs)` | The window and selection bar |
| `odm/odm.ui.views/bulk/*Category.cs` | One class per tab |
| `odm/odm.ui.views/bulk/BulkFormat.cs`, `BulkForm.cs` | Display text and editor layout helpers |
| `odm/odm.ui.views/bulk/BulkOnvif.cs` | Reading claimed profiles, service names, event topics and motion configs |
| `odm/odm.ui.views/bulk/OsdEditorWindow.cs`, `OsdRules.cs` | The overlay editor; what a camera allows and where corners go |
| `odm/odm.tests/BulkEditTests.cs`, `OsdAndCapabilitiesTests.cs` | Queue, call-combining, formatting, OSD XML and capability parsing tests |
| `odm/odm.tests/BulkWindowTests.cs`, `FakeCamera.cs` | Opens the real windows against an in-process camera: every tab loads, cells and overlays save. CI uploads the screenshots as `ui-screenshots` |

To add a tab, subclass `BulkCategory` (columns, `Load`, editor, `PrepareApply`, `Describe`,
`Apply`, `SaveCell` for editable columns, and `Extra` for a second button) and add it to the list in `BulkEditWindow`.

---

See also [osd.md](osd.md) for how the OSD calls are made, and
[metadata-overlay.md](metadata-overlay.md) for drawing standard metadata on live video.

---

## Known limitations

- The window's text is English only; it isn't in the localization files yet.
- Anti-flicker works only on Dahua-based cameras, through their own web API; see
  [anti-flicker.md](anti-flicker.md).
- Imaging uses each camera's first video source; Motion and OSD use profile 1 (the OSD link on a
  channel uses that channel's video source).
- The Motion tab changes settings the camera already has; it doesn't create a motion module or
  rule on cameras that have none set up.
