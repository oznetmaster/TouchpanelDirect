# Touchpanel Direct installer guide

**Check the panel first.** Crestron Home-only residential touchpanels (-R models, including TSW-1070R) cannot run a custom VT Pro-e project and are incompatible with Touchpanel Direct. Keep them on the native Home interface. For Direct, check the full model number and confirm that the panel supports User Project mode before ordering or reusing it.

Start with [two scene buttons in an entrance](FirstRoom.md) or open the **Help** button in the installer. For compatibility and the current test scope see [the compatibility guide](Compatibility.md).

For a retrofit, use [Moving a SIMPL installation to Home](SimplToHome.md). For a rebuild, use [platform backup and restore](PlatformTransition.md#save-and-restore-on-the-same-home-processor).

## Commissioning on a Windows PC or Mac

Both installers run locally in your browser. You can commission rooms, back up and restore configurations, and deploy compiled VTZ files from either computer. Use VT Pro-e on Windows to design or compile a project.

Use the following data folder for your signed-in account. On Windows paste the path into File Explorer. On Mac use **Finder → Go → Go to Folder**.

| Computer | Installer data folder |
| --- | --- |
| Windows PC | `%LOCALAPPDATA%\TouchpanelDirect` |
| Mac | `~/Library/Application Support/TouchpanelDirect` |

The folder contains `Processors.json`, commissioning records in `Commissioning` and panel rollback copies in `PanelProjects`. Keep these files private.

## Commission a room and panel

This kit commissions a new platform or edits an existing platform. The platform targets Crestron Drivers SDK 29. Early Access is not required for Touchpanel Direct. Check the requirements of each equipment driver separately. Use the matching Configure Pro for the installed Home firmware. Choose **Add processor** in the browser. Paste the full path to the bindings JSON. Access defaults to read only. For commissioning choose the existing DevTools binding with a verified certificate and SSH fingerprint, enable commissioning and select the original weather key file if weather is in use. The installer takes the web token from the selected processor. Home masks these values on readback, so the installer cannot compare them to the original secrets. Use this workflow only with the processor's own Web API token and the matching local weather key. The browser receives neither secret.

### Choose which events Configure Pro lists

Open the room and expand **Configure Pro events**. A new room starts in **Basic**. An older room keeps its existing list until you choose a view.

- **Basic** shows the directional buttons, Select, Menu, Guide, Back, Exit, Play, Pause, volume and mute where mapped.
- **Advanced** shows all mapped controls from every panel in this room. Use it to assign extra buttons, including number keys, Search and custom actions.
- Both views keep programmed events visible. Home can stop executing an assignment if its event is hidden. Readiness and optional device-selection events stay visible too.

Finish any Configure Pro edits before switching. Make the change through the installer and let it verify the result. Reopen the programming list if it was already open. You can switch back to Basic after adding assignments. A panel provides button events. Pick actions from the device you want to control. Changing views does not create any actions.

### Add independent source controls

Use **+ Source** in a new profile or on the first panel assigned to a room. The installer gives each source its own set of controls and preserves the numbers already assigned. For each additional panel, open its saved profile and choose the source by name to reuse the same slot and control set. Set its own page join and selector button. A controls-only page needs its own page join before applying. Apply the first panel before editing the others.

Banks 1 through 32 support independent navigation and transport. Use bank 0 to disable routed controls. Each room can reuse bank numbers. In **Set up Home actions**, choose a target for each slot, preview the assignments and verify the target and operation before applying. A bank already in use can have existing actions even when no panel is assigned. Check conflicts before using a new profile. Volume and mute remain shared within the room, as do Custom1 through Custom8.

## Install the platform and first room

On a commissioning-enabled processor without Touchpanel Direct, open **Install Touchpanel Direct**. Choose an existing room or **Create a new room**. Pick any optional device selection events now. The first room houses the platform and its first room child. The platform is shared across subsequent rooms.

Select **Review installation**. Check the processor, first room, package version and event count before confirming. Cancelling the review leaves Home unchanged. After verification, choose **Assign panel** for that child. Use **Add room** only for additional rooms. Installing the platform does not configure media routes, deploy the panel project or program events automatically.

The installer includes the reviewed SDK 29 platform package. It checks the local file digest and manifest before review and installation. On a clean catalogue DevTools imports the package. If Home already has one matching local entry, the review offers to use it instead. Home exposes manufacturer, model, version and catalogue ID. The installer cannot verify the remote package bytes against the local file. Confirm reuse only if you know the entry's provenance. A conflicting package, newer version, legacy driver, existing platform or orphaned room child blocks installation.

After confirmation the installer takes the processor lease and rechecks the review. In the installer data folder, records are under `Commissioning/<processor certificate>/<run>`. If interrupted, refresh Home and inspect the last recorded step. A created room, imported package or installed parent can remain after an interrupted operation. If a configured parent already lists the room as awaiting placement, inspect the child receipt before using **Finish placement**. If the parent is unconfigured, inspect its setup in Home before proceeding. There is no automatic removal or reboot.

A clean live installation from the existing local catalogue and a five-room restore passed on an MC4-R. See [save and restore](PlatformTransition.md#save-and-restore-on-the-same-home-processor) for migration steps, limits and evidence. The empty-catalogue import test used a simulated processor.

### Commission additional rooms and panels

1. Open **Start Touchpanel Direct** and choose a processor marked **Commissioning enabled**. Opening it reads its configuration.
2. Under **Add room**, choose an existing Home room or enter a new room name. Select any device events you want this child to expose. Confirm **Add room and child**. The installer creates a named room if requested, expands the platform catalogue and places the child. Use **Finish placement** if the descriptor already exists without a child. Changing an existing child's device list requires separate migration.
3. Choose **Assign panel** in the destination room. The editor starts from a dedicated profile in that room if available, otherwise from the wired panel starter. You can also use **Open saved profile** or a starter and select the room. Choose a touchpanel or TSR-310, enter a unique IPv4 address and two-digit hexadecimal IP ID, and match the primary source and event banks. Check the mappings and confirm **Assign panel** on the review screen.
4. For a later change, open the existing profile, edit it, review the target and select **Apply profile**. **Remove assignment** disconnects a panel and removes its saved profile. Save the original first. The installer keeps at least one assigned panel. Removing the first of several panels can change the room's shared source table.
5. Confirm the processor, room and panel in the prompt. With the 1.1 driver, button, feedback and grid edits keep existing sessions when the shared room setup is unchanged. The first pre-release can reconnect all panels. See [incremental profile updates](PlatformTransition.md#incremental-profile-updates) before changing a live installation. Use **Refresh** until the panel reports **Ready**. A verified save confirms the stored map, panel configuration and child identities. It does not confirm a live connection or picture.

For a blank TSW-760 or TSW-560P the installer can add the processor to an empty IP table. For other panels configure the processor address, matching IP ID and CIP port 49483 separately. Reserve its address on the trusted control LAN. Use the separate project deployment step for a commissioned TSW-760 or TSW-560P. Pairing and media routing are managed separately. A newly commissioned child can have no programmed actions.

A new Home room starts without media routes. Adding a child and assigning actions leaves routing unchanged. For media control, the primary source name in the profile must match an available source in the target Home room. Check routing in Home if the panel connects and shows weather but displays **Home unavailable**. **Ready** confirms the panel session only. A room name drawn into the VT Pro-e project will stay the same until you edit the project.

### First panel at a site

For a first assignment on a platform with no panel configuration, you can include `UtcMinutes` and the optional pair `Latitude` and `Longitude` in the local processor entry in `Processors.json`. Enter the offset from UTC in minutes (−720 through 840) and both coordinates in decimal degrees. Use negative values for south and west. If omitted, the offset defaults to zero and the coordinates remain unset. The weather key alone does not supply a location. Existing panel configurations keep their processor settings on subsequent assignments and profile changes. Restart the installer after changing the local entry.

### Deploy a VT Pro-e project

The installer uses SSH for the panel console and SFTP for file transfers. Integrated transfers work without Toolbox. This workflow supports the TSW-760 and portrait TSW-560P. Each panel needs its own Touchpanel Direct assignment and IP ID. Both can share a room child and its media actions. The installer checks the model in the incoming package, rollback package and the panel’s SSH identification. A TSW-560 landscape project is not interchangeable with the portrait project. Compile the project in VT Pro-e and keep the original compiled package for recovery. The editable `.vtp` is for join scanning. A fresh compile can differ from the installed files, especially for customised graphics.

#### First installation on a blank panel

The Home room and panel assignment must already exist. The installer reads the panel address and IP ID from this assignment. The panel must accept a username and password over SSH and SFTP. An open CTP console alone is insufficient. If panel authentication is disabled, arrange an authorised login or load the project manually. The installer never changes panel authentication or falls back to FTP.

Allow SSH and SFTP from the Windows PC or Mac running the installer. Verify the panel’s SSH SHA-256 fingerprint through a trusted independent source. Use the same private store as the processor and run `CrestronHomeDevTools.Console.exe credentials configure --kind CrestronDevice --name hall-panel`. Supply its address, panel login, SSH port and fingerprint. Use a unique entry per panel. Enter only the name `hall-panel` in **Panel SSH entry**, or leave it blank if `CrestronDevice` in the site bindings names that entry. The installer checks the address, entry purpose and both SSH connections. If a key changes, verify the hardware and update the saved entry before a fresh review. Never put a password into the browser. Leave any existing display files intact and use the replacement workflow below if a project is present.

1. In the assigned room expand **Deploy VT Pro-e project**, select **First installation on a blank TSW-760 or TSW-560P** and choose the compiled VTZ. No rollback VTZ is required.
2. Choose **Check panel and files**. Verify the hardware ID, address, room and IP ID. Review requires an empty display directory, allowing only the empty firmware marker. An unknown, incomplete or populated listing stops commissioning.
3. Check the proposed connection. With an empty table, the installer can change the default CIP port from 41794 to 49483 and add the assigned processor and IP ID. It also accepts an existing matching entry on port 49483. Conflicting entries and other ports block commissioning.
4. Choose **Commission and install** and confirm. The installer checks the panel again and establishes the connection. If the CIP port changes, the installer restarts the panel once and waits for SSH and SFTP to reconnect. It rechecks the hardware, display folder, master and Home assignment before sending the project. It reads back the staged VTZ, loads it once and verifies the active files and Ready status. Keep the VTZ for the next update.

Keep the panel powered and allow several minutes. The panel may respond to ping before its console is ready. First installation never erases a project. It saves no previous package. If a load stops, the new port or connection may already be present. Inspect the panel before retrying. Do not remove a valid matching entry. If files are already installed, use the replacement workflow.

#### Replace or reinstall a project

1. Open the commissioning-enabled processor. In the assigned room, expand **Deploy VT Pro-e project** beside the correct IP ID and address. The panel needs a single online IP table entry pointing to the selected processor on port 49483.
2. Choose the new **Project to install** (`.vtz`, up to 64 MiB). For a change, also choose the exact installed VTZ under **Current project for rollback**. Leave this second field empty only to reinstall the same package.
3. Choose **Check panel and files**. The installer reads the panel identity, IP table, project name and manifest timestamp and compares each rollback file against the panel by SHA-256. Check the displayed hardware ID, room, processor, IP ID, project and incoming digest. You can stop here without changing the panel.
4. Choose **Deploy project** or **Reinstall verified project** and confirm within 15 minutes. The installer rechecks the assignment and the panel before writing. It reads the staged VTZ back and checks its digest before requesting a single project load. Keep the computer, network and PoE connected. Leave the installer open until the result appears.
5. Success requires a new manifest timestamp, matching active files and the expected room and IP ID reporting Ready through Touchpanel Direct. Check the screen and controls after loading a new design. Deployment leaves the IP table, Home profile and bindings alone. If joins have changed, review and apply the profile separately.

**Recovery.** Each successful review keeps plain VTZ files and a review record under `PanelProjects/<record>/`. Keep this folder private. A completed deployment checks the SFTP readback in memory and saves `verified.json`. To undo a verified change, use `previous.vtz` as the project to install and `incoming.vtz` as the current project. Repeat the review. If a transfer or verification stops, inspect the active project and any staged file in /display before retrying. Restore the saved package through Toolbox if the panel cannot reconnect. The installer never loads a second time automatically.

A deployment test reinstalled the existing circular D-pad project on a TSW-760 running 3.002.1061. All 19 active files matched, the panel returned to Ready, the Home revision stayed unchanged and a repeated confirmation was rejected. A second live test installed the earlier cross-shaped D-pad package and restored the circular version from the installer's saved `previous.vtz`. Both packages use the same internal project name and join map. The graphics library hash changed and then returned to its original value. Each load produced a fresh manifest timestamp, 19 matching files and a Ready connection in the original room. The saved panel profile and Home revision remained unchanged.

A further live trial used a separately named copy of the compiled cross-shaped D-pad package. The installer deployed `AltTSW760.vtz` over `LabTSW760.vtz` and restored the original circular project from the saved `previous.vtz`. After each load, the panel's `PROJECTINFO` response and the active `.vtx` filename confirmed the expected internal name. All 19 files matched, the panel returned to Ready and the Home revision and panel profile remained unchanged. On the populated TSW-760, the installer rejected first-install mode before making changes. Removing and restoring the single lab processor entry confirmed the empty-table format and reconnection. A separate first-install trial began with a blank display directory, no loaded project, no IP-table entries and CIP port 41794 after reboot. The existing room child and panel assignment remained on the lab MC4-R. The installer set port 49483, added IP ID 39, restarted only the TSW-760 and reconnected before loading the saved circular D-pad package. All 19 installed files matched. Home reported Ready and retained the same profile, configuration revision and 48 action bindings. A panel screenshot confirmed the source selector, room state and weather. Media playback was left off. The trial covered a blank panel on an existing platform. Other models still need separate tests.

### Set up Home actions

Open a commissioned room with a dedicated panel profile. Expand **Set up Home actions** and select the actual source device for each slot. The installer suggests a device only if its name uniquely matches the source in that room. Verify the name, room and ID, particularly for shared sources. Choose the audio device separately for volume and mute. Leave unused or reserved slots on **Skip**.

Click **Preview actions**. The installer reads the child events and the selected drivers' supported operations. It combines the bindings from all dedicated IP profiles in this room and accounts for per-source aliases and event banks. The preview does not run a command on the equipment.

| Preview group | Meaning |
| --- | --- |
| Available to add | Home reports an empty event. Untick any commands you want to leave unassigned. |
| Already correct | One existing command matches the device, operation and arguments. |
| Different programming preserved | The existing mode or sequence differs. Review it separately in Configure Pro. |
| Shared event conflicts | The same child event would require different actions. Check source banks and aliases. |
| No automatic match | No supported mapping was found for this profile action and device. This can include controls that appear only on another source page. |

Choose **Bind selected actions** and confirm the room and number of events. Home receives only the selected empty events. The installer repeats the comparison, rechecks each event, writes a single sequence command and verifies the stored target, operation and arguments. It does not replace an existing sequence, including an empty sequence in a previously configured mode. Panel profiles, power handling and source routing remain unchanged. Volume uses pulse commands on press. Local page changes and room power or source selection are handled by the driver.

If the operation stops partway through, use **Preview actions** again. Home can retain completed commands or a newly selected empty sequence. Inspect such sequences before clearing them. The installer records the previous modes and verified sequence blocks in current-user encrypted files in the operation folder. There is no automatic rollback.

The lab preview on Home 4.013.0179 matched 14 Apple TV commands, 31 Fetch commands and 3 display audio commands. A separate three-event trial on a fourth room child wrote Right and Digit 1 and left Digit 2 empty. The installer rejected a replay of the stale review. The test verified stored programming without sending media controls. The original empty modes were restored and the temporary PC assignment removed. Roku action matching has not had a live test.

### Recovery

Each live change uses the DevTools processor lease. For room and panel configuration changes, the installer stores a protected backup for the current user. On macOS keep the original Keychain recovery key and local .sealed records. On Windows the installer uses `%LOCALAPPDATA%\TouchpanelDirect\Commissioning\<certificate>\<record>\before.dpapi` and retains creation receipts in the sibling `children` folder. Keep this directory private. The recovery file contains the previous map, panel setup, child identities and locally resolved credentials. It is not a whole-system backup. There is no automatic rollback or restore button.

If a request times out, refresh before attempting another change. Room creation, map expansion and placement are separate operations. A successful earlier step can persist. Reuse the existing room or finish placement after checking its identity. Retain any interrupted receipt for reconciliation. A stale revision or duplicate endpoint blocks the write.

### Factory TSW-560P as a second panel

Select **User Project**. The supplied welcome screen can remain visible until deployment. A factory screen such as shipwith-tsw-xx60 is an installed project. Preserve the display files and use a matching rollback VTZ with the replacement workflow. Use the panel’s own setup or Toolbox to configure an empty IP table separately, confirm the new port after restarting the panel, and check for **Ready**. Avoid clearing the display just to use the blank-panel option.

The lab MC4-R running Home 4.013.0179 and platform build 9 accepted a TSW-560P on firmware 2.003.0036 alongside the TSW-760. The installer verified the 19 factory files before replacement, the transferred archive and all 19 installed files. Both panels signed on to the same child with distinct profiles. The action preview matched 72 existing actions. The empty-folder commissioning path for this model has only been simulated.

### Blank TSW-760 with a new room child

A lab trial on an MC4-R used the installed SDK 30 platform build 6, DevTools 1.35.0 and a TSW-760 running 3.002.1061. The starting panel reported no project, an empty display directory, an empty IP table and port 41794 after a restart. The installer started with no assigned panel. Its local HTTP endpoints created a new room and child, assigned a saved profile, commissioned IP ID 39 on port 49483, transferred the VTZ and verified the archive and all 19 active files. It created 48 sequences. Independent readback checked all 165 events on both the new child and the original room child against the original programming. Each had the same 48 targets, operations and argument sets and 117 empty events. The review excluded 17 unsupported actions.

The new room had no media routes. The panel showed weather and **Home unavailable** while connected there. After restoring the original assignment with the lab backup, the panel reconnected and showed the original room state and weather. Allow time for the panel to reconnect after a reassignment. This trial verified installation and programming. It did not test installing the parent package, creating media routes or operating a TV.

## Optional live Roku icons

For a retained grid, review the [subpage assignments](LiveGrids.md) before importing the matching version 1 profile. [Live source setup](PlatformTransition.md#live-app-grids) uses the Home media source ID for the app list and launches.

For a dynamic Roku grid, set `RokuIcons` to `true` and set the playback source for the same slot to `roku:<private IPv4 address>`. Leave this option off for a names-only grid. The profile needs a graphic join. If the profile defines artwork for an app, that artwork takes priority.

The controller checks the player’s installed apps and retrieves icons on demand. For subpages, the processor fits each logo into an opaque image, preserving its proportions and adding padding where needed. For other layouts, it passes PNG and JPEG through and converts WebP to PNG in memory. The response Content-Type identifies the image format. A missing or unsupported icon leaves the app name available. A panel needs access to TCP 49482 on the controller. The URL identifies the player, app and reported app version. The processor can reuse prepared artwork in memory for up to 30 seconds across panels. A later request can fetch the image again. Clients can reuse the URL until the app version changes. Artwork changes with an unchanged app version may require a panel refresh.

## Assign TSR-302 remotes

Skip this section if you have no TSR-302s. Only TSR-302s require an external RF gateway dedicated to Touchpanel Direct. Several remotes can share it across rooms. The platform supports multiple gateways. In testing, a CEN-GWEXER with both Home and Touchpanel Direct master entries kept only one online at a time, even on the same processor. A gateway restart changed which connection worked. Check the gateway IP table and verify physical button presses. A sign-in during a retry can briefly look successful. Built-in radios remain unverified.

1. Reserve the gateway’s IPv4 address and pair each handset to its gateway. Configure the gateway’s master entry for the processor and matching hexadecimal IP ID. The gateway must be able to reach the platform CIP listener on TCP 49483. Leave gateways serving other systems in place.
2. Open a commissioned room and choose **Assign TSR-302**. Select a listed gateway or choose **New gateway**, enter its address and choose a unique IP ID. Use one IP ID per gateway across the entire platform.
3. Select **Add remote** for each paired RF ID that should start with the same profile. IDs range from 03 through FE. Choose up to 16 in one assignment, subject to the room configuration size. To add further handsets, repeat the assignment. Each handset gets its own saved profile.
4. Match the room’s primary source, source slots and control sets. Check the VT Pro-e joins, review the room, gateway and RF IDs, then confirm. Plan for all platform connections to reconnect. Pairing, the physical gateway setup and loading the handheld VT Pro-e file are separate steps.
5. **Gateway online** confirms the gateway session. The handset may still be asleep. Check a button and feedback on each remote before handover. To edit or unassign a single handset, open its profile under the matching child, IP ID and RF ID.

For example, gateway 35 can have RF 05 in one room and RF 06 in a second room. Gateway 37 can have a different RF 05 in either room. A second assignment of RF 05 to gateway 35 is rejected. Direct IP panels need their own addresses and IP IDs.

## Use controls without an HDMI route

The platform supports a player that is on the network but has no permanent connection to the room display. For example, two players might share one HDMI cable that the installer moves by hand.

1. In a secondary source on an IP panel, enter the player name. For a shared room, keep source names and banks consistent across its profiles.
2. In **Advanced routing**, choose **Controls only on this panel**, set the event bank and give the page a digital page join. Assign the source button to that slot in **Map buttons**.
3. In **Set up Home actions**, select the real player for the bank, preview its commands and add the desired available events. Check the volume target separately.
4. Select the player on that panel. The control page is local to its connection. Home retains the current media route and power state. Navigation and transport commands use the selected bank. The panel label identifies the controls in use and cannot confirm a picture.
5. Home, a routed source selection, a change in room feedback or a reconnect ends the local selection. Power always means Room Off on remotes and panels. If the room is already off, Power closes the local page. Older TogglePower bindings are treated as PowerOff. Select a source explicitly to start the room.

When a switcher provides a permanent route, confirm that Home lists the player as an available room source and that the profile uses its exact name. Clear **Controls only on this panel** to use Home routing. Apply the change to each affected panel.

## Edit an existing installation

1. Select the processor. Check its name and address in the header. The installer uses the assigned DevTools credential and certificate pin. Only the selected processor is queried. It requests device and room inventories, then reads an allowlist of settings for each compatible instance.
2. Under **Open from Home**, choose the relevant room and device. A line with multiple RF IDs is one shared profile. Check which IDs are active at the site. A configured ID can be dormant. An IP panel with a dedicated profile has its own line. An inherited profile is edited at the parent mapping. The Go connection test has no room profile.
3. Review the source names and page joins. Existing Home names and event banks are locked to avoid silently changing other controllers. If you have the editable VT Pro-e project, choose its .vtp. Scanning gives candidate joins. Verify each join's purpose, widget index and physical key in the actual project.
4. Search by join or action under **Buttons**. K identifies a physical key, D a digital join, and S a Smart Object with an item number. A volume hold usually needs the corresponding release assignment. **Source active** limits the command to an active source.
5. Review the scope. Save the original for recovery. **Save profile JSON** saves the editable mapping. **Export plan** re-reads the selected driver and compares the version, instance and retrieved settings to the opening snapshot. A changed installation blocks the export. Reopen Home before reconciling. Keep exported files private.

## Open a platform installation

Choose the processor and look under **Open from Home**. The room list shows each mapped room, its installed child ID, saved device list and any configured IP panels. **Ready** indicates that the platform reports a ready CIP session. It says nothing about the TV's power or selected input. A room can have an installed child before it has any panel.

The installer matches a child by parent, Home location, model and managed room key. It flags missing or ambiguous placement and lists unmatched children for review. It disables editing for unresolved rooms. The device list comes from the saved room map. Check live event assignments separately if a device has been replaced.

Choose **Open** beside a panel with a dedicated profile. **Save original profile** keeps a copy of the original mapping. After editing, **Export plan** checks the driver instance, version, room map, panel configuration and child identities again. A network reconnect alone will not block the export. Review any changes in Home by reopening the installation.

The exported `TouchpanelDirect.platform-edit.v1` file identifies the parent, location, child, panel IP ID, address, opening revision and edited profile. Keep it private. It is an offline change record. Applying it as the complete platform configuration would omit other rooms and connection settings. Exporting a plan leaves Home unchanged.

### Verification

In a subsequent live test with DevTools 1.35.0 the installer created a fourth Home room and placed its child. A simulated panel connected alongside the physical TSW-760. After a live profile update the new digital join reported Main. Stale revisions and duplicate IP IDs were rejected. Unassigning the simulated endpoint left the four children, the physical panel and all 48 original room assignments in place.

On a lab MC4-R running Home 4.013.0179, the reader found one build 6 platform, three commissioned rooms and one TSW-760 with 44 input mappings. A separate read-only check confirmed 48 Home assignments. Input mappings and Home assignments count different things. The offline SDK commissioning test covers 12 rooms with 10 selection events per room. That test measures software capacity only.

## Create a profile

Choose a starter mapping or Custom project. With a processor selected, use the room list and device name suggestions. An inventory device is not necessarily a routed video source. Use the exact Home media source name. Offline you can supply the room name and ID. Starter profiles use example joins. Verify each join against your project. They exclude site-specific playback targets and icon inventories. A mapping alone does not add controls to a panel.

Page joins let Home select the correct page after other controllers change sources. Main must have its own digital join if any button calls Main. Use different joins for source pages. The editor retains existing weather, playback, aliases, advanced bindings and icon grids. It does not infer their meaning or download app icons. The browser performs preliminary checks. The driver parser remains the final authority. Use the saved JSON for further edits.

For RF, record each gateway and RF ID. For IP panels, verify the reserved address and IP ID against the target room. Match the room's source names, slots, control sets and grids. Use a separate profile for a different join layout.

## Plan a site

Choose **Plan rooms**, add available rooms from Home or use manual entries. Add a layout name and device address or RF ID for each panel. Give each room its own list of sources, displays, switches and other equipment. The same screen label can refer to different equipment in different rooms. Verify the role before saving. The inventory does not validate actual capabilities or wiring. Layout names identify intended reuse and do not clone live bindings.

Save the design and reopen it under the same processor or offline mode. Drafts can be incomplete. A design file records intent. A profile file stores one join map. A commissioning plan identifies a target edit. The three files have different purposes.

## Mute during room startup

When starting a room from a panel, press Mute once. Home may select a source before the display is ready, and can clear mute while routing. Touchpanel Direct uses feedback from the shared media refresh, with no fixed wait before sending the first event.

- When Home reports the requested source on and unmuted, the room child raises `controlMute` once. The existing sequence runs, including any supplementary actions. Rapid repeat taps count as one request.
- If the room still reports unmuted, the driver can send up to eight discrete Mute requests to that Home media room. On the usual two-second refresh, expect retries roughly 2, 4, 8, 12, 16, 20, 24 and 28 seconds after the event. The driver uses the same shared refresh for slow and fast displays. These do not raise the event again. Check that the room’s audio output is the intended Mute target. Keep the Mute action on this event. For unrelated actions alone, use a custom button.
- During startup Home can report the mute state from standby for several refreshes. While it reports muted, the driver holds the pending request. If the room stays muted until the deadline, the toggle and any supplementary actions are skipped to avoid unmuting it. A distinct later tap while waiting on muted feedback returns control to the normal event.
- Once Home confirms mute after dispatch, Touchpanel Direct stops. Home does not identify who subsequently unmutes. A later automatic unmute and a deliberate one look the same. An unmute before confirmation can still be overridden.
- A source change, Room Off or a panel volume adjustment cancels the pending request. The startup button window remains 16 seconds from selection. An existing request can continue for up to 30 seconds from selection. Connection loss or a command error can end it earlier. The next ordinary press after confirmation uses the normal programmed event.

Enable diagnostic logging briefly and look in **Recent inputs** for `startup Mute pending`, the numbered `controlMute` event, any `room mute request` entries and `mute confirmed`. A request entry records an attempt. The next refresh can confirm a command that succeeded just before the deadline. No new command is sent after it. Check the actual audio. For silent startup, use the audio device’s own power-on mute setting where available.

## Trace a missing or repeated button press

From build 20, the platform setting **Enable diagnostic logging** defaults to off. Ordinary room control, connection state and controls-offline feedback remain available. This switch covers all rooms.

1. In Configure Pro, edit the **Touchpanel Direct** platform, enable the setting and save. Leave room programming unchanged. Leave Home’s separate **Enable Logging** off for routine checks. The installer reads button history with that switch off.
2. Press the suspect button once. Wait one second. In the installer choose **Open from Home → Refresh** and expand **Recent inputs** beside that panel. For RF handsets match both the gateway IP ID and RF ID.
3. Read from oldest to newest in UTC. For example, `K15+ pass room101/controlMute #7` means the room child raised its seventh control event. Check the Home binding and device feedback to confirm the effect. A following `K15+ duplicate` was filtered. A `K15- pass unbound` is normal for a press-only button.
4. Switch diagnostics off and save. This clears every room's live history. Refresh the installer to discard its displayed snapshot. This leaves any entries already written to Home’s logs intact.

Use Home’s **Enable Logging** only when you need the processor log. With both switches on, Home 4.013.0179 recorded connection debug messages and copies of the room’s `inputHistory` property. A later update can include presses captured before Home logging was enabled. Clear the live history before enabling Home logging if earlier presses should stay private. Turn Home logging off again when finished.

Each configured endpoint retains 24 transitions in memory, including filtered reports. A plus marks a press and a minus marks a release. `orphan` means the release arrived without a corresponding held key. `stale hold` means the previous hold expired. `hold repeat` represents an accepted volume repeat. `Inactive` means the current page or profile suppressed the control. A local page change or a route request has no numbered event. Missing entries alone cannot establish where a press was lost.

The room child's read-only `inputHistory` property groups entries by endpoint and batches changes for half a second. It does not poll panels. It covers physical keys and mapped digital controls, excluding ordinary feedback, raw packets, titles and credentials. A gateway reconnect preserves the history. Restarting the driver or replacing the panel setup clears it. Treat any displayed history as private usage data.

## Red warning over the source controls

In the profile editor, set **Controls offline join** to a free digital feedback join. Our example projects use 890. A blank field or zero disables the signal. The same profile field works with a direct Wi-Fi panel or handheld and with a gateway remote.

1. Put a red **Controls offline** label on a dark background above the affected controls on each media page. Leave room power, volume, Home and the source selector accessible.
2. Give it a digital visibility join matching the profile's `ControlOfflineJoin`. Leave its press join, text join and page flips empty. Reserve the join for this purpose.
3. Deploy the compiled project and apply the matching profile to the panel. Keep the room's source assignments. Configure each participating player with the same Home source ID the profile resolves for its slot.
4. With a source selected, check that a control outage raises the join and that recovery, room off or a switch to an available source clears it. With diagnostics enabled, the platform's `panelStatus` records the last join transition sent to each connected panel. A transition confirms transmission only.

The warning is advisory. It does not change Home availability, route the room, issue a player command or block hardware keys. A locally playable broadcast can continue when Fetch Mobi control is offline. A disconnected panel cannot receive a new warning.

Fetch 50, Apple TV 33 and Roku 15 send source-specific availability notifications to Touchpanel Direct on the same processor. The receiver uses UDP loopback port 49490. No external listener or credentials are needed. There is no additional Home polling. An active outage renews every 30 seconds. The receiver discards a stale notice after 75 seconds, so a missing driver, missed notification or stopped processor is not itself evidence of connectivity. One receiver owns this port. A participant without a mapped Home source ID cannot supply this indication.
