# Touchpanel Direct for Crestron Home

**Design the controls around the way people use the house.** Touchpanel Direct connects custom VT Pro-e projects on compatible Crestron touchscreens and remotes to Crestron Home. Home runs the equipment and automation. The dealer decides what each person sees, which controls belong together and what a press should do.

> **Pre-release · Version 1.0.0-rc.1 · SDK 29 · Windows x64 and macOS.** Review the [tested Home versions and limits](docs/Compatibility.md) before planning a site.

**Before opening the installer** — Windows binaries are unsigned. Mac apps have local ad hoc signatures without Apple Developer ID or notarisation. See [download verification and first launch](docs/GettingStarted.md). The installer includes the unchanged 1.0.000.0000 Home driver.

**Check the panel first.** Crestron Home-only residential touchpanels (-R models, including TSW-1070R) cannot run a custom VT Pro-e project and are incompatible with Touchpanel Direct. Keep them on the native Home interface. For Direct, check the full model number and confirm that the panel supports User Project mode before ordering or reusing it.

## When the standard interface leaves a gap

On a new installation the customer may want the entrance screen to answer a simple question. “What do I need as I walk out?” A dealer can put **Leave**, **Lights** and **Shades** on one page, use the customer’s own names and arrange the controls for that particular wall. A Leave button can run a Home sequence that recalls a lighting scene and moves selected shades, where those actions are available.

The same approach can run through the house.

| Where | What the owner sees | What the installer programs |
| --- | --- | --- |
| Entrance | Arrive and Leave | Two room events linked to the owner’s Home sequences |
| Bedrooms | Reading and Good night within reach | The same layout with different actions for each bedroom |
| Kitchen | A few frequently used scenes alongside music controls | Custom events for scenes and mapped player commands |
| Living room | A dedicated page for each player, a keypad where needed and a consistent way back | Home routing, separate player targets and shared volume controls |
| Guest areas | A short list of clearly labelled choices | A simplified project with only the intended inputs |

A custom screen can reduce the number of taps, make frequent actions easy to find and let someone use a familiar physical button in the dark. Leaving a control off a screen is a design choice. Use the system’s actual access controls for permissions.

## For the dealer

- **Keep the Home installation.** Native Home clients can continue to operate the same rooms. Direct panels can follow Home media selection and room off. Different rooms can have different equipment and different projects.
- **Use one platform for the house.** One shared CIP listener and a shared media reader serve the participating rooms. Each room has its own child device, programmable events and panel assignments. Additional panels in a room use that same child.
- **Reuse work on a retrofit.** Audit the existing VT Pro-e project and join list. Retain suitable hardware and layouts, map their inputs, and rebuild the intended actions in Home. This includes projects for older panels such as the TSW-752. There is no automatic SIMPL logic conversion.
- **Commission in stages.** The installer reads the site, creates the platform and room children, edits profiles, previews supported bindings and can check previously saved commands for changes. Configure Pro lets you add custom sequences and handle unmatched commands.
- **Choose the driver that fits the equipment.** Standard Home commands depend on the capabilities a driver exposes. The system has no blanket requirement to install a particular family of media drivers. Playback details, app launch and control-availability warnings require compatible feedback or operations.

## What crosses the connection

A VT Pro-e button sends a join over CIP. A panel profile maps that join to a command or a room event. Home executes the programmed steps. For example, digital join 401 can raise Custom1 in the hallway while the same join on another room’s panel runs that room’s own sequence.

Each room has eight general-purpose custom events. These can trigger actions for lights, shades, scenes and other equipment where Home permits them. **Feedback has to be designed separately.** Assigning a scene button does not automatically supply a light level, shade position or thermostat state. Check the available feedback before promising a particular screen.

## Try one room first

[Start on Windows or Mac](docs/GettingStarted.md) covers prerequisites, credentials and backup storage.

1. Read the [installer guide](docs/Handbook.html) or open **Help** in the wizard. The extracted kit includes a printable copy. The [written walkthrough](docs/FirstRoom.md) includes a complete two-button example.
2. Verify the processor and client versions, take a backup and prepare a private DevTools binding. Launch **Start Touchpanel Direct.cmd** on Windows or **Touchpanel Direct.app** on Mac and choose **Add processor**. Explore **Work offline** without a site.
3. Add one child to an existing Home room. Match the panel’s project, address, IP ID and joins. Review the destination before applying.
4. Program one scene or a single player action. Test it at the equipment with media off and on. Add the other panels and rooms after checking isolation and recovery.

The SDK 29 platform runs on released Home firmware. We verified lighting on Home 4.012.0194 with build 19 and tested media controls on Home 4.013.0179 Early Access. Use the matching Configure Pro for each processor. Check each equipment driver separately. See the [hardware matrix and test scope](docs/Compatibility.md).

## Moving a SIMPL site to Home

Start with the [room-by-room migration guide](docs/SimplToHome.md) and [join worksheet](docs/examples/SimplMapping.csv). Keep working projects where practical. Trace the original logic and feedback, reproduce the actions in Home, and prove one room before moving shared equipment. Keep a recoverable copy of both systems.

## Installer resources

- [First room and whole-house commissioning](docs/FirstRoom.md)
- [Button assignments, room setup and panel transfer](docs/Installer.md)
- [Platform backup and restore, app grids and feedback](docs/PlatformTransition.md)
- [CrestronHomeDevTools 1.37.0](https://github.com/oznetmaster/CrestronHomeDevTools/releases/tag/v1.37.0)
- [License terms](LICENSE)

Keep CIP and project HTTP on a trusted network. Keep backups, credentials, customer projects and site files private. The installer runs locally on Windows or macOS. A dealer PC is not needed for everyday operation.

