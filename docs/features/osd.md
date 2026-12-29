# On-Screen Display (OSD)

ODM can read and change the text cameras burn into their video: a name or other text, and the
date and time. Used by the OSD tab of Bulk edit, and by the overlay editor that tab and each
channel's **On-screen display (OSD)** link open. See [bulk-edit.md](bulk-edit.md) for the user side.

---

## Why the calls are built by hand

ONVIF defines `GetOSDs`, `GetOSDOptions`, `SetOSD`, `CreateOSD` and `DeleteOSD` in both Media1
(`ver10/media/wsdl`) and Media2 (`ver20/media/wsdl`), with the same `tt:OSDConfiguration` type.
ODM's generated Media proxies predate them. Regenerating the proxies would touch every media
call, so they are built by hand (`Media2Video.cs` does the same for H.265 encoder settings):

- `onvif/onvif.services/Osd.cs`: `OsdXml` builds each request body and parses each reply
  with LINQ to XML. Replies are matched by element local name, so a vendor that binds the
  schema namespace oddly still parses. `OsdConfig` and `OsdOptions` are the parts ODM edits.
- `IOnvifRawPort` sends a hand-built body (`Message` in and out, `Action="*"`), using the same
  binding and login as every other ONVIF client (`CreateChannelFactory`, `SetupUserNameToken`).
- `NvtSession.fs`: `GetOSDs`/`GetOSDOptions`/`SetOSD`/`CreateOSD`/`DeleteOSD` on
  `INvtSession`. One raw client is kept per service address for the session, like the other
  clients. A SOAP fault is raised as a `FaultException`, as the generated proxies raise it.

## Media2 first, then Media1

Per [principles.md](../principles.md), each OSD call goes to Media2 when the camera offers it, and
to Media1 if Media2 fails. A timeout is not retried on Media1, because a write may already have
been carried out.

## Changing an OSD keeps what ODM doesn't model

`SetOSD` sends the camera's own element back, as read by `GetOSDs`, with only the fields ODM edits
changed: position, text type, plain text, date/time formats and font size. Colours,
`IsPersistentText` and vendor extensions are kept. New children are inserted in
schema order.

## Custom positions

Some cameras (Dahua-based ones, for example) offer only the `Custom` position, with coordinates
from -1 to 1. Picking a corner for such a camera sends coordinates near that corner
(`OsdRules.CornerCoordinates`). How much room a text needs depends on the camera's font, so
these are approximate; the overlay editor takes exact X and Y. Overlays stay where they are
unless a corner is picked.

## Testing

- `odm/odm.tests/OsdAndCapabilitiesTests.cs` covers request shapes, reply parsing, update in
  place, schema order and options.
- `H265CameraTests.cs` and `BulkWindowTests.cs` run the session, the OSD tab and the overlay editor
  against `FakeCamera`, which takes only custom positions.
- The session calls were also run under Mono against a fake camera: with Media2 refusing (each call
  fell back to Media1) and with Media2 answering (Media1 untouched). Mono's WCF can't attach the
  WS-Security login, so that run was anonymous; the login uses the same code as every other call.
