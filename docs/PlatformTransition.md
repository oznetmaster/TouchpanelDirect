# Platform backup, restore and feedback

Version 1.0.0 uses driver 1.0.000.0000 and SDK 29.0.10. The bundled package SHA-256 is `6A44A58297C43352D93319F1DF20B7727744D50F8EE27998E637B14A7D9027B2`. Retain the exact installed kit and receipt. For a SIMPL retrofit use the [migration guide](SimplToHome.md).

## What belongs where

- The platform owns the shared CIP listener, the media reader, weather, optional playback and offline notifications, HTTP listeners and per-panel profiles. Each room child owns its Home events. The installer and runtime use the same profile parser.
- Wired panels and handhelds keep their own VT Pro-e projects. The matching profile supplies joins, sources and device actions. Only Go downloads its project from the platform. App grids use small, separately installed PNGs.
- Choose a stable address and IP ID for each IP panel or gateway. RF IDs are unique within a gateway. Use a trusted local network. CIP and asset HTTP are unencrypted. IP checks do not authenticate users. Keep these ports off the public internet.
- Start with Home events and normal source routing. A compatible feedback sender is needed for playback and offline warnings. A launch binding needs a target advertising the matching command. These enhancements are optional.

## Save and restore on the same Home processor

Use a maintenance window. Keep Configure Pro idle. The installer saves the room map, panel assignments, profiles and supported Home sequences under your local account. The encrypted copy requires this computer, this account, the original Mac Keychain recovery key when using macOS and the original processor address and certificate. Keep the original driver package, VT Pro-e projects, Go resources, icons, site settings and weather key separately. Keep a Home backup for recovery.

1. Open the processor and choose **Platform backup and restore → Save backup**. Record the counts and archive ID. Stop if any count is unexpected. A missing selection ID remains in the saved copy.
2. Verify the saved copy appears in the installer before retiring the original. The installer never removes the existing driver. If a rebuild is needed, remove just the reviewed children and parent during the maintenance window. Keep the Home rooms and controlled equipment intact.
3. Refresh. Choose the saved installation by time and first room. Use **Fill first room**, inspect its device events and choose **Review installation**. Verify the package and confirm. If Home already has the same local build, verify the catalogue entry's provenance before reusing it.
4. Open **Platform backup and restore** again, choose the same copy and select **Review restore**. Check the target processor and counts. If a device is missing, the installer offers to omit its selection events during a fresh restore. Omission applies across rooms and requires every affected event to be unprogrammed. Keeping the event preserves its original ID. Confirm and keep the installer open. Home may spend several minutes recreating the sequences. Every successful programming request restarts the 15-minute inactivity timer. If a restore stops, inspect any empty or incomplete sequence against your backup before resuming. The installer skips matching sequences and stops on conflicting programming. Check each panel's connection and event visibility, then test control and feedback at the equipment.
5. When you review the original copy again, the installer recognises selections omitted from the restored room map. A retry with matching settings and child receipts skips identical sequences. An incomplete, redirected or extra sequence requires review. If a command fails partway through, inspect the affected event in Configure Pro before retrying. The installer has no automatic rollback. An interrupted first installation may need manual reconciliation of the parent or child receipt.

Only complete sequences of recognised commands are supported. Home can store volume and mute on the room itself. The installer recognises the room’s native Volume Up and Volume Down pulses and Toggle Mute. It verifies the room and command target before restoring them. The installer compares the target, operation and arguments in order. It rejects unsupported arguments, unrecognised modes, missing command targets and programming on the platform parent. It cannot discover every external reference to a retired Home device ID. Check other automation separately. This workflow does not transfer programming to a different processor.

### What the protected copy cannot replace

| Need | Recovery material |
| --- | --- |
| Correct a panel mapping | Save the original profile JSON, review the same assignment and reapply it. |
| Restore a changed command | Use **Check and restore buttons** with an original saved after equipment verification. Compare extra actions first. |
| Rebuild the platform on this processor | Keep the protected copy and its original computer, account and recovery key. Verify room identities, target IDs and command order. |
| Recover the entire processor or move to different hardware | Use the full Home backup and the appropriate Home recovery process. Retain separate project archives, gateway settings, assets and credentials. |

After restore, record new device IDs. Check external references, device visibility, custom scenes, hold and release actions, feedback after sleep and room isolation. A successful restore readback confirms the configuration. Check equipment operation separately.

### Validation

On an MC4-R running Home 4.013.0179 with DevTools 1.35.0, build 17 was installed after removing the prior five children and parent. The local catalogue already contained the package. The new parent and all five children received new IDs. Both touchscreens and a TSR-310 signed in. The saved map and profiles matched exactly. Independent readback matched 72 and 48 single-command sequences across the two programmed rooms. Repeating the restore retained the new IDs and command counts. The 17 unrelated inventory entries were unchanged. The tests exercised commissioning and programming readback without operating AV equipment. The platform empty-catalogue import test used a simulated processor.

A second clean installation omitted two unprogrammed selection events for one retired display. Both events disappeared. The room map matched the expected filtered copy, panel settings matched the original, and all three panels signed in. Independent readback matched all 120 commands, including their targets and arguments. All 17 unrelated devices retained their identities.

## Go and app grids

On the processor page select **Go projects and app icons**. Upload matching `Name_Manifest.xml` and `Name.zip` files from an actual Go project. Use a short base name beginning with a letter or digit and containing only letters, digits, hyphens and underscores. Stage before assigning where possible. A missing-at-startup diagnostic describes the initial check. A subsequent download reads the new files without a reload.

Select **Assign panel → Crestron Go**, enter the project base name, stable client address and IP ID, and use the joins from your project. The iPad opens both connections. Reserve its Wi-Fi IPv4 address in DHCP and enter that address in the panel assignment. In Go use the processor address, the same hexadecimal IP ID, CIP 49483, HTTP 49484, SSL off and Use Local Project off on a trusted LAN. If the iPad address changes, check the reservation and assignment. Reopen Go and verify Ready and current feedback. The manifest and archive are limited to that assigned peer. A new project name requires a new assignment. Keep the previous pair for rollback.

For icons, supply PNGs with names such as `aabbccddeeff.png` using 12 lowercase hexadecimal characters. Only configured keys are served on port 49482. Use new names for updated content. The installer checks existing bytes, verifies uploaded files and never replaces a different asset with the same name. Limits are 128 KiB per PNG, 1 MiB per manifest, 64 MiB per ZIP and 96 MiB combined. Storage is `/user/TouchpanelDirect` with lowercase user.

The command line accepts `TouchpanelDirect.exe --assets sites.json host folder` for local inspection. Append `--apply` to upload the reviewed directory to that saved, commissioning-enabled host.

## Feedback

Use **Import feedback and app grids** with a version 1 profile. It replaces only the chosen feedback sections of a draft. Match output joins and graphic objects to VT Pro-e. The following fragment illustrates one slot in a profile with matching source and button definitions. Replace the example host and icon key.

```json
{
  "Version": 1,
  "ControlOfflineJoin": 890,
  "Players": [{
    "Slot": 1,
    "Source": "roku:192.0.2.10",
    "IconIds": ["12"],
    "Outputs": [
      {"Join": "S900", "Field": "Media.Title"},
      {"Join": "S901", "Field": "Media.State"},
      {"Join": "A902", "Field": "Media.Progress"}
    ]
  }],
  "Grids": [{
    "Slot": 1, "FirstEvent": 7, "PageSize": 1,
    "Press": 920, "Visible": 930, "Graphic": 940, "Icons": ["aabbccddeeff"]
  }]
}
```

Use the sender's actual playback source key. The shared receiver listens on processor loopback UDP 49485 when a profile needs it. Samples expire at eight seconds. Progress is 0–100. Put a red offline overlay on the indicated visibility join and provide matching control availability feedback on loopback UDP 49490. The installer can map this example's `controlApp7` to `launchApplication` with ID 12 when supported. A grid uses one event per application, up to 72 per room. Reuse an event number across panels only for the same slot and app.

## Go connection test

To check a Go connection without operating the room, use a dedicated panel profile with the following bindings. The project needs Send test on D1, Reset on D2, held feedback on D3 and a status label on S1.

```json
{
  "Version": 1,
  "Name": "Go connection test",
  "StatusJoin": 1,
  "Bindings": [
    {
      "Input": "D1",
      "Press": "Local.ConnectionTest"
    },
    {
      "Input": "D2",
      "Press": "Local.ResetTest"
    }
  ]
}
```

The counter belongs to the connected session. Holding Send test counts once. Release it to see the count and time. Reset clears the count. This profile sends no room events. Assign a separate control profile when you add room controls.

## Verification scope

The [build 19 test matrix](Compatibility.md) separates release-firmware lighting from Early Access media tests. Build 19 used SDK 29 for both trials. Each physical panel played and paused a Fetch recording. Selecting HDMI alone cannot prove cloud control is ready. Check both the player and the display.

Build 20 ran a full Go-Tablet project on a physical iPad over the LAN. The iPad downloaded four pages, selected Apple TV, Fetch and Roku, navigated Apple TV, opened and closed the Fetch guide, displayed Roku icons and turned the room off. The app reconnected with current feedback and the room stayed off. Roku directional taps and individual app launches were outside this test. The earlier five-room restore tests above do not qualify a cross-processor transfer.
