# Anti-Flicker (50/60 Hz)

The Imaging tab of [Bulk edit](bulk-edit.md) shows and sets anti-flicker: Off (outdoor), 50 Hz or
60 Hz, matched to the mains frequency where the camera is.

ONVIF has no such setting in the schema ODM ships, so this is ODM's one feature that uses a
vendor's API: the web API of Dahua-based cameras (IC Realtime, Amcrest and others). Other cameras
show — and are told so if a change is applied.

`odm/odm.ui.views/bulk/DahuaWeb.cs`, over `/cgi-bin/configManager.cgi`:

- **Read:** `action=getConfig` for `VideoInExposure` and `VideoInOptions`. Which table holds
  `AntiFlicker` depends on the firmware, so ODM uses the settings the camera itself lists, for the
  first channel only. When both tables have it, the newer `VideoInExposure` counts.
- **Set:** `action=setConfig` for exactly the settings that were read, one per day/night profile,
  then reads them back. A camera that answers OK but keeps its value is reported as a failure.
- **Values:** 0 outdoor, 1 50 Hz, 2 60 Hz, from Amcrest's HTTP API document. That
  `VideoInExposure` uses the same values, and that newer firmware keeps the setting there, is an
  assumption not yet checked on a camera.

**Login:** the ONVIF session's, by HTTP digest only, so the password itself is never sent. The web
login of these cameras can differ from the ONVIF login, and they lock an account after a few
failures, so a refused login is not tried again until ODM restarts or the login changes. The column
then shows "Web login refused".

Tests: `odm/odm.tests/DahuaWebTests.cs`, against `FakeCamera`.
