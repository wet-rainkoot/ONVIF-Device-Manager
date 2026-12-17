# Standard Metadata on Live Video

Live video draws what the camera's metadata stream reports. Until now ODM understood only
Synesis's own topics (`tns1:VideoAnalytics/tnsx:...`, the camera brand ODM was first written
for), so other cameras showed nothing. Live video now also reads:

| Metadata | Shown as | Code |
|---|---|---|
| Scene objects (`tt:VideoAnalytics/tt:Frame/tt:Object` bounding boxes) | A box per object | `SceneMetadataProcessor`, which the analytics-engine view already used |
| `tns1:VideoSource/MotionAlarm` (`State`), `tns1:RuleEngine/CellMotionDetector/Motion` (`IsMotion`), `tns1:RuleEngine/MotionRegionDetector/Motion` (`State`) | A **Motion** label while motion lasts | `StandardMotionMetadataProcessor` |

Details:

- **Prefixes:** topics are matched by path with namespace prefixes ignored, because cameras
  bind the ONVIF topic namespace to different prefixes.
- **Multi-sensor cameras:** motion from another video source is ignored.
- **The Motion label stays up:** cameras report motion state only when it changes, so the label is
  exempt from the 5-second clean-up that removes objects a camera stopped reporting
  (`VAEntity.Expires`).
- **Missing centre point:** objects with no centre of gravity use their box's centre.

## What a camera needs

The profile being viewed must include a metadata configuration, and the camera must put events
and/or scene objects in it. The Capabilities tab's Metadata column shows whether profile 1 has
one. Graphic annotation must be on in App settings (the default).

Tests: `odm/odm.tests/StandardMetadataTests.cs` parses a standard metadata stream end to end.
