# Moving a SIMPL installation to Crestron Home

**Check the panel first.** Crestron Home-only residential touchpanels (-R models, including TSW-1070R) cannot run a custom VT Pro-e project and are incompatible with Touchpanel Direct. Keep them on the native Home interface. For Direct, check the full model number and confirm that the panel supports User Project mode before ordering or reusing it.

Start with one familiar task in one room. For example, keep the entrance panel and its Arrive and Leave buttons while Home takes over the actions behind them. This lets the homeowner try the new system before you repeat the process across the house.

Touchpanel Direct connects a compatible VT Pro-e project to Home. It can reuse a layout and many of its join numbers. **The installer does not read or execute SIMPL logic, convert a compiled program, discover every feedback dependency or create the Home system from that program.** You must commission equipment, reproduce the intended behaviour and verify the result. Keep the original system recoverable throughout the work.

## 1. Survey the working system

With permission, demonstrate the existing controls with the owner. Record what a tap, hold, release, repeated press, source change and room off do. Identify commands that operate outside the room. Agree which custom behaviours need exact equivalents and which can change.

- Save the original editable SIMPL Windows project and archive, custom modules and dependencies, working loads, VT Pro-e source and compiled files, firmware versions, network and RF assignments, addressing and gateway setup. Confirm the original tools can open the files and that you can return to the working loads. Store credentials separately.
- In SIMPL Windows trace each panel input from its panel symbol to the final action. Trace the return path from equipment or logic to each indicator, page, level, list and text field. Include timers, interlocks, shared resources, source selection, retained variables and any SIMPL+ or C# logic.
- In VT Pro-e check page names, join directions, Smart Object items, local page flips and hard keys. Match the project actually installed. If only a compiled file is available, obtain the sources or treat the interface as a redesign until the joins are proven.
- Copy the [mapping worksheet](examples/SimplMapping.csv) for each room. Its rows are examples. Keep completed worksheets private. Record the panel and room even when several panels share the same joins.
- Check [hardware and firmware scope](Compatibility.md), Home drivers and supported commands. Identify the original control processor, every master entry and port, and which system currently owns each device. Record the rollback steps before moving a panel or changing a gateway.

## 2. Decide what to keep

| Existing behaviour | Home design | Acceptance check |
| --- | --- | --- |
| A momentary button runs a lighting sequence | Map the press to a room custom event. Program a scene or a sequence in Home. | One press runs once with the media room off. The correct loads change. |
| One set of arrows controls several players | Map the directional joins once. Give each independently controlled source its own control set and target. | Right operates only the selected player. |
| Holding a physical key repeats volume | Verify the key number on that model. Map the matching pressed and released actions. | A short press is predictable and a released key stops changing volume. |
| A button lights when an output is on | Identify an available feedback path and corresponding output join. Test a change from another controller. | The indication follows the equipment. If feedback is unavailable, remove the misleading indication or redesign it. |
| SIMPL logic arbitrates a shared lift, blind, lock or other interlocked equipment | Preserve equipment safety controls. Confirm Home can express all prerequisites and stop conditions before moving control. | Defer cutover if an interlock, permission or necessary feedback has no verified equivalent. |

Each room has eight custom events. Two panels mapped to Custom1 in the same room operate the same event. Different rooms have separate children. Count distinct actions before committing to the old layout. A single room event can run multiple Home steps. Check whether added steps are appropriate for every panel that raises it.

## 3. Prepare Home before redirecting a panel

1. Create or select the destination Home rooms. Commission the equipment and verify it directly in Home. For media, configure sources, display inputs, switcher paths and the volume target. Prove wake, changes and off without the custom panel first.
2. Take a current Home backup. Agree a maintenance window, who can restore each system and a time to stop if the pilot fails. Keep an independent way to control the equipment.
3. Extract the complete kit. Start with **Work offline** and **Plan rooms**. Use **Check your joins** with an editable `.vtp` file to suggest join numbers. Verify each suggested join against the worksheet. A scan cannot tell what a press meant in SIMPL.
4. Follow [first room setup](FirstRoom.md) to verify the processor identity, enable commissioning and install one platform. Place one child in the pilot room. Use the existing child for additional panels there. Keep the current profile and a [platform backup](PlatformTransition.md#save-and-restore-on-the-same-home-processor) before changing an existing installation.

## 4. Map a pilot room

Suppose the old entrance panel sent digital 401 for Arrive and 402 for Leave. The SIMPL program switched the hall lights and recalled a scene. Keep the visible labels and joins if they still match the intended behaviour.

1. Open [Entrance.json](examples/Entrance.json) with **Open saved profile**. Choose the room and panel. In a controls-only room use **House controls** as the primary label, disable the control set and omit route actions. In a room already serving media, add the mappings to its existing profile instead.
2. In **Map the controls**, set D401 to Custom1 and D402 to Custom2. Choose **Always** and leave release empty. Confirm there is no second action from an old page flip or duplicate mapping. Review the assignment before applying it.
3. In the matching Configure Pro version, find the room child. Program Custom1 for the agreed Arrive behaviour and Custom2 for Leave. Start with a harmless action such as setting one dimmer to 25%. Verify the actual light before enabling the full sequence. A custom event by itself has no effect on equipment.
4. For a media room, map a verified input such as D301 to Right with **Source active**. Under **Set up Home actions** select the correct player for each control set, review the target and command, then apply. Keep room volume on the intended audio device. Confirm page and feedback joins separately. Use **Advanced** if a mapped event is absent from Basic.
5. Compare other projects with the first panel's source slots, names and control sets. Earlier SIMPL installations may have reused digital 401 differently on every panel. The correct mapping belongs in each profile.

## 5. Move one endpoint

Record the old IP table before editing it. Avoid leaving two systems able to command the same equipment. If a panel has multiple masters, identify every dependency before changing one. A shared gateway can affect several rooms at once.

- **Wired touchscreen or Wi-Fi TSR-310** • Match the reserved panel address and hexadecimal IP ID to the assignment. Set the intended Home processor as master on CIP 49483. Use the custom project application. Keep the existing project if its joins and behaviour already match. If necessary, edit and compile a copy, then follow [project deployment](Installer.md#deploy-a-vt-pro-e-project). A new profile alone does not change the artwork.
- **TSR-302** • Inventory the external gateway, its IP ID and every handset RF ID. Use [RF commissioning](Installer.md#assign-tsr-302-remotes). Check the effect of changing the gateway master on all paired remotes. Do not assume sharing with native Home or an integrated gateway will work.
- **Crestron Go** • Review the [project and connection instructions](PlatformTransition.md#go-and-app-grids). Preserve the original location and project for rollback. Test on a trusted LAN before handing it over.

## 6. Prove the result and keep a way back

Wait for **Ready** after changes. Check the child's event and the actual equipment. Repeat with a second controller and then a different room. Confirm page selection, command targets, feedback, hold and release, wake after sleep, and recovery after a disconnect. Check that a scene with media off leaves the display off. For Play and Pause use a recording with visible motion. Record the result and owner approval in the worksheet.

| Symptom | First check |
| --- | --- |
| No sign-in | Application mode, master address, reserved panel address, IP ID, port and gateway identity |
| Ready but no event | Input type, page context, Smart Object item, key number and profile assignment |
| Event arrives but equipment does nothing | Home sequence, target ID, driver availability and command support |
| Two actions or the wrong room responds | Duplicate sequences, shared custom event, old master, source slot and gateway plus RF ID |
| Equipment works but a label or indicator is wrong | Feedback source, output join, local logic and availability of the required data |

Stop if a command reaches the wrong equipment, a critical behaviour is missing or the owner cannot operate the room. Disable the new control path before restoring the original masters, ports, projects and control ownership. Restore the old configuration from the commissioning records where needed. Verify the original controls and isolation. A Touchpanel Direct copy restores supported programming on the same Home processor only. It cannot restore a SIMPL processor or replace a full Home backup.

After the pilot passes, repeat room by room. Recheck shared actions and gateways after each change. Hand over the current projects, join worksheet, profile exports, Home backup, tested installer version and recovery instructions through a private channel.
