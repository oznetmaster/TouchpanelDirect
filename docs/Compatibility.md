# Touchpanel Direct • compatibility and field checks

**Pre-release · Version 1.1.0-rc.1 · Windows x64 and macOS.** One platform serves the home. Add a child for each participating room and assign its panels to that child. A room can run lighting and scene buttons without a media source. Use the [first-room walkthrough](FirstRoom.md) or [installer handbook](Handbook.html).

## Which touchpanels can I use?

**Check the panel first.** Crestron Home-only residential touchpanels (-R models, including TSW-1070R) cannot run a custom VT Pro-e project and are incompatible with Touchpanel Direct. Keep them on the native Home interface. For Direct, check the full model number and confirm that the panel supports User Project mode before ordering or reusing it.

Crestron lists the residential variants in its [70 Series firmware notes](https://www.crestron.com/release_notes/tsw-xx70_2.004.1026.001_release_notes.pdf). A compatible panel currently running the native Home app may also offer User Project mode. Check the hardware model before changing modes. The residential restriction applies to touchpanels. It does not exclude MC4-R or CP4-R processors.

## Which remotes need a gateway?

Only the **TSR-302** requires an external RF gateway dedicated to Touchpanel Direct for this release. Multiple TSR-302s can share that gateway across rooms. Give each remote a unique RF ID on its gateway. In testing, a CEN-GWEXER with both Home and Touchpanel Direct master entries kept only one online at a time, even on the same processor. A gateway restart changed which connection worked. A processor’s built-in radio remains unverified. [Assign TSR-302 remotes](Installer.md#assign-tsr-302-remotes).

The **TSR-310** connects directly over Wi-Fi. If you use only wired panels, TSR-310s or Crestron Go, skip RF gateway setup entirely.

## Which Home version do I need?

Touchpanel Direct 1.1 was built with Crestron Drivers SDK 29.0.10 and declares SDK **29.0000.0000**. Dealers do not need the SDK installed. Use Configure Pro for the Home version on the processor. Early Access is not required for Touchpanel Direct. Check the requirements of each equipment driver separately.

## Live grids

The platform uses SDK 29. The companion player betas require SDK 30 support in Home 4.013.0179 Early Access or later. Fixed buttons and existing single-page mappings remain available. Use the [subpage mapping](LiveGrids.md) only with a matching VT Pro-e project. Each display fetches its own images, including on remotes that use RF for joins. Startup time and image retention can vary by panel.

## Installer checks

On Apple silicon, the earlier 1.0.0-rc.1 installer opened in Safari, read a saved read-only processor and refreshed the profiles. With a fresh test app identity, the first network connection failed while macOS requested Local Network permission. After approval the installer retried once and loaded the profiles. Cancelling Quit kept the session open. Confirming Quit closed the fresh tab and stopped the local server. A separate simulation checked the guidance after two network failures. Native Intel Mac operation remains unverified.

## Evidence by build

Build 24 replaces the fixed startup Mute delay with room feedback. Use a matching room audio target. See [startup Mute](Installer.md#mute-during-room-startup) for the scope of event programming and recovery.

Build 21 was live-loaded over build 20 on an MC4-R running Home 4.013.0179. Five room children retained their identities. Simulated TSR-310 and TSW-760 inputs drove a physical LG webOS display. Early Mute survived startup, repeated taps generated one event, and Room Off cancelled a pending request. The timing depends on room feedback. These trials did not exercise an RF gateway.

The two trials below used build 19.

| MC4-R environment | Verified with the same driver package | Limits of that test |
| --- | --- | --- |
| Released Home 4.012.0194, Configure Pro 4.12.174.0 | Installer commissioned the platform and a child, assigned a TSW-760 and read back its profile. Three custom events drove a real dimmer to 25%, 60% and off. Removing the test devices restored the original inventory without restarting Home. | Commissioning used separate Home programming for the dimmer actions. No media, RF or full-site restore was tested here. |
| Early Access Home 4.013.0179, matching Early Access Configure Pro | Updated an existing platform. Five children, profiles, event lists, 120 programmed sequences and media wiring matched the baseline. TSW-760, TSW-560P and TSR-310 each played and paused an existing Fetch recording. Room Off paused playback and shut down the LG. | Apple TV playback and HDMI switching verified. Roku Play and Pause verified over the network while the display stayed on Fetch. No Roku video route was tested. |

On an MC4-R running Early Access Home 4.013.0179, the update from build 19 to build 20 retained both room children, all six endpoint assignments and 219 programmed sequences. The LG confirmed both Mute toggles from each of a TSR-310 and two TSR-302s. Intermittent missed TSR-302 inputs remain under investigation. This update did not repeat the released-firmware lighting trial.

These are tested combinations. The SDK declaration alone does not establish the oldest compatible firmware or support on CP4-R, other processors or every panel model. Check each source driver separately before offering a system.

## What to bring

- Windows x64, ASP.NET Core Runtime 10 x64, and a current default browser. Extract the entire ZIP first. Verify the published checksums before use. The Windows installer is unsigned. Separate Apple silicon and Intel Mac ZIPs include the runtime and use ad hoc signatures. See [first launch](GettingStarted.md) for verification and limitations.
- The installer includes CrestronHomeDevTools 1.37.0 as a library. Use the separate [DevTools console](https://github.com/oznetmaster/CrestronHomeDevTools/releases/tag/v1.37.0) for credential setup. Keep bindings private. Never share the local wizard URL.
- Use VT Pro-e for project design. Integrated project transfer supports TSW-760 and TSW-560P over SSH and SFTP with a verified CrestronDevice entry for each panel. Load other projects separately. The supplied [entrance profile](examples/Entrance.json) is a join map. Bring the matching editable project and compiled archive.
- Have a current Home backup, project archives and the original Windows PC or Mac used for commissioning available. Review [same-processor recovery](PlatformTransition.md#save-and-restore-on-the-same-home-processor) before a rebuild.

## Scope and limitations

| Area | What to check |
| --- | --- |
| Non-media controls | The eight custom events per room can start Home actions. Program the actions separately and test feedback at the actual equipment. A button mapping alone supplies no dimmer, thermostat or shade state. |
| Event visibility | Basic shows essential mapped controls. Advanced exposes the other mapped controls. Programmed events remain visible. Verify the target and any additional steps after edits in Configure Pro. |
| Panels | Allow time for automatic sign-in after assignment changes. A TSW-560P restarted during earlier screenshot diagnostics. The cause remains unresolved. Check physical input and feedback before handover. |
| Older panels and RF | A TSW-752 and TSR-302s have operated on the platform. Test each remote individually after wake. Two gateway sessions reusing an RF ID were simulated. Sharing one CEN-GWEXER with native Home failed. Physical multi-gateway operation and built-in gateway use remain unverified. |
| Crestron Go | Tested on an iPad with full Go-Tablet over a trusted LAN, SDK 29 build 20 and Home 4.013.0179. Verified project download, room control, icons, shutdown and reconnect. Check app licensing and project limits. Crestron also offers Go for [iPhone](https://www.crestron.com/Products/Catalog/Control-and-Management/Software/Programming-Commissioning/CRESTRON-GO) and [Android](https://www.crestron.com/Products/Catalog/Control-and-Management/Software/Programming-Commissioning/CRESTRON-GO-ANDROID). Touchpanel Direct operation on those devices and off-site access remain unverified. |
| Capacity | A profile allows 32 independent source slots. Nine rooms with nine sources each were simulated. These are not measured installation limits. |
| Media | Confirm both routing and player control. A selected HDMI input can remain available while cloud control is down. Fetch Mobi control, navigation and feedback require an active internet connection. Live TV may continue reporting LIVE after a pause request. Use a recording for transport checks. |
| Network | Use a trusted LAN. Keep unencrypted CIP and project HTTP off the public internet. Do not expose the installer or its local session link. |

## Before handover

Test a button on every panel. Confirm the intended room responds, the other rooms stay unchanged and feedback follows a second controller. Verify reconnect and room off. For media, test a recording, volume, mute and each wired input. Record firmware, equipment driver versions and the count of assigned panels. See the [installer guide](Installer.md) for checks and recovery.

For support include the panel model, Home version, driver build, steps, expected result and actual behaviour. Tell us which controls you expected to find in Basic. Remove customer details, credentials, project files and private network data.
