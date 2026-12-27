# From a blank project to two working scene buttons

**Check the panel first.** Crestron Home-only residential touchpanels (-R models, including TSW-1070R) cannot run a custom VT Pro-e project and are incompatible with Touchpanel Direct. Keep them on the native Home interface. For Direct, check the full model number and confirm that the panel supports User Project mode before ordering or reusing it.

This walkthrough is for a new site or a retrofit. It uses a wired panel and two actions without media. Use the [installer handbook](Handbook.html) in the extracted kit or choose **Help** at the top of the installer. For a retrofit, start with the [SIMPL conversion checklist](SimplToHome.md).

## 1. Agree on behaviour

In Home, identify an entrance lighting scene and a second safe scene that returns the lights to their previous working level. Test each with the owner. Confirm which other rooms are in scope. For first commissioning leave security, locks and unattended movement out of these examples.

| Screen label | VT Pro-e digital press | Profile action | Room child event | Example Home programming |
| --- | --- | --- | --- | --- |
| Arrive | 401 | Custom1 | `controlCustom1` | Recall entrance lights |
| Leave | 402 | Custom2 | `controlCustom2` | Recall agreed departure scene |

Create a project for the exact panel model and orientation. Place two momentary buttons on the default page and assign the digital press joins above. Leave release actions empty. Compile and keep the VTP and VTZ. The example is a profile for your project. It contains no customer artwork, drivers or device credentials.

## 2. Prepare the site

Use [a prepared computer](GettingStarted.md), running Windows or macOS and the compatible Configure Pro client. Design and compile the project in VT Pro-e on Windows. You can commission it on either platform. Verify the support table in [the compatibility guide](Compatibility.md). Prepare the Home room and equipment. Make a Home backup and schedule a maintenance window. Extract the complete kit. Open the installer and select the second chapter in **Help** for the private store, certificate and binding steps. The wizard runs locally on your Windows PC or Mac. Do not share its session link.

Select **Add processor**. Enter a display name, the exact saved address and the full local path to the DevTools bindings JSON. Use **Copy as path** in Explorer. For duplicates correct the address or cancel and select the saved entry. Select **Read only** for inspection or **Enable commissioning** to make changes. Supply the existing weather key file path if needed. Save and choose the new tile to read Home. For an existing platform, [save a protected copy](PlatformTransition.md#save-and-restore-on-the-same-home-processor) before changes.

## 3. Commission one child

1. For a clean installation choose **Install Touchpanel Direct**, the existing entrance room and **Review installation**. Leave optional device-selection events empty for this example. Confirm the correct site and package. Otherwise use **Add room** under the existing platform.
2. Refresh and verify one child for the entrance. Do not add a child for each button or panel. A missing receipt, duplicate or unmatched child needs investigation before proceeding.
3. Choose **Open saved profile** on the processor’s profile screen and select [Entrance.json](examples/Entrance.json). Choose the entrance Home room, Touchpanel, its reserved IPv4 address and an unused IP ID. For example, IP ID `41` is a hexadecimal identifier, independent of the address. Use the matching ID in the IP table.
4. On a new child, set the primary Home source to **House controls** using **Other source…** if necessary. The required name is a profile label in this example. Keep the control set Disabled. No route action is mapped. In a room with an existing media profile preserve the shared slot names and control sets and add the two bindings to that layout instead.
5. Verify **Map the controls** against the table. Both buttons should say Always. Review the assignment, verify processor, room and panel again and choose **Assign panel**. Keep the wizard open until readback completes.

## 4. Connect and program

For a TSW-760 or TSW-560P use **Deploy VT Pro-e project** in the room. Prepare a separate DevTools CrestronDevice entry with the panel’s SSH fingerprint. Follow the [blank or replacement procedure](Installer.md#deploy-a-vt-pro-e-project). For a manual load use Toolbox to select the correct custom project mode, install the VTZ and set the processor as the master with the assigned IP ID on CIP 49483. Preserve unrelated IP table entries. Wait for the client to reconnect. Refresh and check Ready.

Choose **Configure Pro events → Use Advanced** for the entrance. In the corresponding Configure Pro client open programming on the **Touchpanel Direct Room** child in the entrance. Assign the scene recall to each custom event. Check existing steps first. Save and test both buttons. An event can run several steps, depending on Home and the installed drivers. Saving a profile alone cannot create a scene or supply its state feedback.

## 5. Prove the handover

- With media off, tap each button once and verify exactly one intended scene. Verify the display stays off. Test a held press and release. Check the adjacent room.
- On a second panel for the same room, use the same custom numbers for the same actions, even if the joins differ. For another room, map its own child to its own scenes.
- Reopen the installer, refresh, and check the child IDs, event visibility and assignments. Choose Basic if desired and test again. Keep custom multi-step programming in the site records. A binding reference covers only the commands the installer can verify.
- For a media room, test the actual picture and sound, navigation, volume target and room off. Check that another panel follows the room and that another room stays independent.

Keep a private copy of the project, profile, Home backup, event worksheet and installer version. Document expected behaviour after a power outage. For a disconnected panel check mode, address, IP ID and port first. If the button reaches Home but nothing happens, check the child and sequence target before replacing any files.

