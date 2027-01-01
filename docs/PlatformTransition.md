# Platform backup, restore and feedback

Touchpanel Direct 1.1 targets SDK 29.0.10. Check the package against the checksums for your release. Retain the exact installed kit and receipt. For a SIMPL retrofit use the [migration guide](SimplToHome.md).

## Incremental profile updates

The earlier 1.0.0-rc.1 can reconnect every panel when a profile changes.

- Back up the current profile. Check the target room, IP ID and, for a TSR-302, RF ID. Match the new joins to the compiled project before choosing **Apply profile**.
- With the same connection and room setup, only the changed endpoint reloads its mapping and feedback. An unchanged panel keeps its current page and connection. Other handsets on the same dedicated gateway keep their sessions. A project upload is a separate operation and may restart the target panel.
- Changing an endpoint address, IP ID, device type or Go project can disconnect that endpoint. Removing the last handset on a gateway closes that connection.
- Use an idle window for a driver reload, platform credentials or site settings, changes to the rooms served, and changes to shared media routing. The first profile defines the room source slots, names and retention policy. Changing those, or switching a room between media and non-media operation, can rebuild the bridge and reconnect all panels.
- Refresh the installer, verify the saved profile, then test a button and its feedback. For troubleshooting, compare the platform status before and after the edit. An in-place update increases the revisions counter. A profile-only edit on an existing connection should leave the sign-on and restart counts unchanged. Removing a connected panel counts as a deliberate restart. To roll back, apply the previous profile and check the button again.

## What belongs where

- The platform owns the shared CIP listener, the media reader, weather, optional playback and offline notifications, HTTP listeners and per-panel profiles. Each room child owns its Home events. The installer and runtime use the same profile parser.
- Wired panels and handhelds keep their own VT Pro-e projects. The matching profile supplies joins, sources and device actions. Only Go downloads its project from the platform. App grids can use custom PNGs or live artwork.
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

For icons, supply PNGs with names such as `aabbccddeeff.png` using 12 lowercase hexadecimal characters. Only configured keys are served on port 49482. Use new names for updated content. Successful PNG responses allow each panel to cache that URL privately for a year. The panel decides how long it keeps the image. The driver sends the grid in one update and skips unchanged graphic joins when you return to a page. Reconnecting or requesting a full refresh replays the joins. Go project downloads and missing files are never cached. The installer checks existing bytes, verifies uploaded files and never replaces a different asset with the same name. Limits are 128 KiB per PNG, 1 MiB per manifest, 64 MiB per ZIP and 96 MiB combined. Storage is `/user/TouchpanelDirect` with lowercase user.

The command line accepts `TouchpanelDirect.exe --assets sites.json host folder` for local inspection. Append `--apply` to upload the reviewed directory to that saved, commissioning-enabled host.

## Live app grids

Use one source slot for each physical player, including two Rokus in the same room. A slot identifies the same player on every panel in that room. Set the player's Home media source ID in its video driver. Use that ID in `Player` with the prefix `roku:` or `apple:`. A device ID, room ID or position in a list will give the wrong result. For the new programming events, pair Touchpanel Direct 1.1 with Apple TV V2 0.4.0-beta.1 and Roku V2 0.3.0-beta.1. Use **Enable Touchpanel Direct app grid** on each participating player. See [live grid joins](LiveGrids.md) for retained subpages.

Import this fragment with **Import feedback and app grids** after editing the sample IDs, slots and joins for the installation.

```json
{
  "Grids": [
    { "Slot":1, "Player":"apple:101", "PageSize":9,
      "Press":3010, "Visible":3060, "Graphic":3120, "Label":3180,
      "Prev":"D3254", "Next":"D3253", "PageLabel":3255,
      "Toggle":"D3250", "ControlsVisible":3251, "AppsVisible":3252,
      "StartControls":true },
    { "Slot":3, "Player":"roku:102", "PageSize":9,
      "Press":2010, "Visible":2060, "Graphic":2120, "Label":2180,
      "Prev":"D2254", "Next":"D2253", "PageLabel":2255,
      "Art":[{"Id":"12","Icon":"aabbccddeeff"}] }
  ]
}
```

In VT Pro-e, make one image and one text control per visible tile. The first tile uses the four base joins, and each following tile adds one to each. Set the digital press and visibility joins on both objects. Use a serial path on the image and indirect serial text on the caption. A label-only design can omit Graphic and Art. Add paging buttons or handheld keys and optionally display PageLabel. For two views, wire Toggle to a button and assign ControlsVisible to the keypad or transport controls and AppsVisible to the paging controls. Leave the toggle accessible in both views. The app grid opens first unless StartControls is true. Each endpoint has its own view and page size.

The player supplies its installed apps. The next inventory change replaces the list, disables stale presses and clamps the page number. A tile launches by app ID through the video driver. Fixed Home app events do not fire for live tiles. A control-only slot can operate a player even with the room off. Confirm the player ID before testing. Keep fixed grids for custom per-app sequences.

The optional Art array maps Roku app IDs or Apple bundle IDs to versioned PNG keys. Stage the PNGs as described above. A new app can be selected by name without artwork. Changing accounts does not require changing images. By default there are no requests to public artwork services. Allowing HTTP caching cannot guarantee that a panel will retain previous images when a join changes.

### Downloading Apple TV icons

The app list and launch buttons work with no artwork service. To opt in to Apple lookup, add `"AppleStores":"au,gb,us"` to the live Apple grid. Supply one to six distinct lower-case two-letter country codes in the desired order. Remove the field to disable new lookups. This setting belongs to the panel profile. Apple TV accounts and the active storefront are never read for this purpose.

When preparing a tile without a local match, Touchpanel Direct sends that third-party app's bundle ID and a country code to Apple's public lookup service. It tries the standard listing, then the TV listing, then the next country. An exact ID match is required for the artwork lookup. BroadwayHD Legacy uses the verified BroadwayHD LLC iOS listing for its picture. Its original tvOS bundle ID still launches the app. With `AppleStores` enabled, supported built-in apps such as Settings and App Store use local symbols. Other apps without a match retain their text button. To override an icon, map its app ID to your own versioned PNG in `Art`. A local match takes priority.

Allow outbound HTTPS from the processor to itunes.apple.com for lookups. On subpage projects and RF remotes the processor also retrieves matching images from Apple’s mzstatic.com hosts and serves them to panels on TCP 49482. Other IP projects retrieve those images directly from Apple. A successful download proves delivery to the HTTP client only. The first page can show some names for more than a minute while artwork is found. The processor spaces new Apple lookup requests at least 3.2 seconds apart across the installation. Additional storefronts can require more requests. Put the most common storefront first. You can select an app by its name while the picture loads. Later page views reuse positive results for one day, missing results for six hours and failed attempts for five minutes. There is no periodic artwork polling. With platform diagnostics enabled, **Apple icons** reports matched lookups, missing results and errors at the last status update. Select the source again to refresh the counters. A match confirms a URL, not display or download success. Test your actual panel firmware with a live image.

### Paging in an existing layered project

For new retained grids, use the [subpage layout](LiveGrids.md). The following alternative describes projects already using `ImagePages`.

For Apple TV and Roku, keep the existing label and button joins. To retain pictures, place separate dynamic graphics at the same coordinates for each page. Use `"PageSize":12, "Graphic":3120, "ImagePages":3, "ImageVisible":3300` for three layers of twelve graphic objects each. Assign the first layer S3120–3131 and D3300–3311, then S3132–3143 and D3312–3323, then S3144–3155 and D3324–3335. Reuse the same twelve press joins for each layer. Leave the default graphic path empty. Use the graphic's visibility join for the layer and keep the grid's original visibility joins for the label buttons. Give each label the same digital press join as the image above it so either opens the app.

The writer skips unchanged URL joins during normal updates and answers explicit panel requests. Switching pages hides the previous layer. On the next visit to a changed page the new occupant's URL replaces the old one, or the join clears if the picture is unavailable. A graphic's refresh rate is separate from this behaviour. A project can retain two to eight layers. Further pages share the last layer. Omit both settings for projects with a single set of graphics. A panel restart, reconnect or full feedback reset can require a fresh download.

On the tested TSW-760, enable Background Loading on each image and set a long refresh interval. Set `ImageRevealMs` to 800 for local PNGs or 1400 for Apple artwork as a starting point. The driver shows the changed graphic after this delay, without blocking navigation, app names or unchanged pictures. The delay is a timing allowance, not download confirmation. An unusually slow image may need another page visit. Leave the setting at zero for foreground loading. Use `LabelSize` from 10 to 40 for a formatted caption or omit it for plain text.

For a media panel, `HomeFollowsSource` at the profile root sends the Main action to the current room source when that source has a page join. With no mapped source it returns to Main. Other profiles retain their existing Main action. A local controls-only selection clears on Main. In a paging-only profile, remove any existing bindings for the two paging keys. Use K4 and K5 on the tested wall panel, or K13 and K14 for the handheld channel keys. Keep volume on the source pages. For Go use on-screen Previous and Next buttons.

If **Apps unavailable** persists, check the player, driver versions, source ID and control readiness. Each player reserves a TCP port on the processor loopback interface only, 20000 plus the remainder of its source ID divided by 10000. A conflicting port prevents subscription. The client checks the full player type and source ID before enabling tiles. No LAN firewall rule is needed. No additional Home polling is required.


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
