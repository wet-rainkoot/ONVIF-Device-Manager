# Connection Check

Finds out why software such as a VMS loses a camera's events, or can't log in, while live video
works. The usual cause is the camera's clock: ONVIF logins and event subscriptions carry times,
video logins don't.

Tick cameras in [Bulk edit](bulk-edit.md) and press **Connection check…**. It opens in a window of
its own that can run for days, and stays open when Bulk edit is closed. The PC is kept awake while
it runs, as a sleeping PC would look like dropped connections.

## Why ODM doesn't show this elsewhere

ODM's own sessions stamp their logins with the camera's clock (`GetSecurityUserNameToken`), so they
work however wrong it is. Its event page subscribes again after a failure without saying so.

## What it does, per camera

`ConnectionMonitor`, on a thread of its own, over `OnvifProbe`, a small SOAP client that lets the
caller choose the login's time:

1. **Clock**, every minute: the camera's UTC against this PC's. Reported when it is over 30 seconds
   off, and when it jumps by more than 10. A whole number of hours points to a time zone or
   daylight saving fault, since UTC must not change with either.
   A camera on NTP that is off by some other amount probably isn't reaching its time server.
2. **Time zone text**: whether the POSIX string means the same as the camera's own local time.
   `GMT-06:00…` means UTC+6 in that format, so software that goes by the text is 12 hours off.
3. **Login** with this PC's clock. If it is refused and the clock is off, the same login is tried
   once more, stamped with the camera's clock. If that works, only the clock is to blame.
4. **Events**: a pull-point subscription, read continuously and renewed every minute. The expiry
   time the camera gives and the times on its events are checked against this PC's clock. A drop
   is logged with the camera's reason, then it reconnects.

**Account locking:** a refused login isn't repeated until the camera's clock changes, and events
refused three times in a row aren't either.

The check takes one of the camera's event subscriptions while it runs, and gives it back when
stopped. It judges everything by this PC's clock; when every camera is off by the same amount, the
window says to check the PC first.

## The log

In `Documents\\ODM connection checks`, written as things happen:

- `connection-check <date>.csv`: every entry with local and UTC time, camera, what happened, the
  camera's clock offset in seconds and its time zone.
- `… details.txt`: the request and reply behind each problem, for the camera's vendor. The
  password digest and nonce are removed.

## Limits

- It logs in with a WS-Security user name token, as ODM does. Software that uses HTTP digest
  instead has no time in its logins, but its event subscriptions still do.
- HTTPS cameras are reached with .NET's own TLS, not ODM's workaround for cameras that need a
  request in one piece ([https-tls.md](https-tls.md)).

Tests: `ConnectionCheckTests.cs`, and `BulkWindowTests` for the window, against `FakeCamera` with a
clock an hour off.
