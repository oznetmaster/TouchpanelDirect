# Touchpanel Direct for Crestron Home

**Build a new interface or bring a familiar one into Crestron Home.** Touchpanel Direct connects custom VT Pro-e projects to Crestron Home. You choose the screens, labels, button layout and navigation. Home runs the equipment and automation. A household can use custom panels, handheld remotes and Crestron Go alongside the native Home interface.

![TSW-760 with twelve Roku apps beside a circular navigation pad, playback and volume controls](https://oznetmaster.github.io/TouchpanelDirect/images/tsw760-roku.png)

*On the TSW-760, the strip down the left selects a source. The grid on the right launches an app on the selected Roku.*

<p align="center"><img src="https://oznetmaster.github.io/TouchpanelDirect/images/tsr302-apple-tv.png" alt="TSR-302 showing Apple TV apps, Control Centre and the paused track" width="240" height="320"> <img src="https://oznetmaster.github.io/TouchpanelDirect/images/tsr302-roku.png" alt="TSR-302 showing six Roku apps above the source strip" width="240" height="320"> <img src="https://oznetmaster.github.io/TouchpanelDirect/images/tsr310-roku.png" alt="TSR-310 showing nine Roku apps" width="213" height="320"></p>

*Apple TV and Roku on the TSR-302, followed by Roku on the TSR-310. The extra row on the larger remote brings three more apps within reach.*

[Read the illustrated article on custom VT Pro-e designs and SIMPL migration](https://oznetmaster.github.io/TouchpanelDirect/)

Join the discussion on [DEV](https://dev.to/oznetmaster/custom-touchpanels-and-remotes-for-crestron-home-lik), [Crestron Home Early Access forum](https://community.crestron.com/s/feed/0D5Pp00001CuNVdKAN) or [the Crestron programmers’ group on Groups.io](https://groups.io/g/crestron/topic/touchpanel_direct_for/122951969).

## Two ways to design a Home installation

| Create a new VT Pro-e project | Migrate an existing VT Pro-e project |
| --- | --- |
| Start with what someone needs to do in a particular place. An entrance panel might put **Arrive**, **Leave** and the hall lights within one tap. A bedside remote might put **Reading** and **Good night** on physical buttons. | Start with what people already know. Keep a familiar layout, button positions and useful joins as the equipment and automation move from SIMPL to Home. |
| Choose a compatible panel, handheld remote or Crestron Go project, draw the pages in VT Pro-e, and assign joins. Map the presses in the installer and program the actions in Home. A room can control lighting and shades without any media equipment. | Trace each press and feedback signal in the original program. Map the joins, recreate the intended actions in Home and check the results with the owner. The installer does not convert SIMPL logic automatically. |
| [Build two scene buttons from a blank project](docs/FirstRoom.md) · [Example profile](docs/examples/Entrance.json) | [Work through a SIMPL migration](docs/SimplToHome.md) · [Join worksheet](docs/examples/SimplMapping.csv) |

### How we used both on our sample systems

We moved an existing VT Pro-e project from SIMPL to Home and designed new projects for the same rooms. Each interface had a different job.

- **Wall panels.** We kept the familiar layout on a TSW-752. We also used a TSW-760 and a portrait TSW-560P to select sources and control playback.
- **Handheld remotes.** We used TSR-302s over RF and a TSR-310 over Wi-Fi. In one room we selected a source on the wall panel, paused a recording on the portrait panel, resumed it with the TSR-310’s physical Play button and switched the room off with Power. In another room we selected Apple TV on a TSR-302 and used the TSR-310 to control the same TV.
- **Crestron Go.** We built a new iPad project with a source menu, player pages, Roku app icons and a **Room Off** button. We checked navigation, shutdown and feedback after reconnecting. Crestron offers Go for iPhone and Android and Go-Tablet for iPad. We tested Touchpanel Direct on iPad. [See mobile setup and test coverage](docs/PlatformTransition.md#go-and-app-grids).

**Only TSR-302s need an RF gateway.** If you use them, dedicate an external gateway to Touchpanel Direct. Several TSR-302s in different rooms can share it. A system with wall panels, TSR-310s or Crestron Go and no TSR-302s needs no RF gateway for Touchpanel Direct. [Plan the remote connections](docs/Compatibility.md#which-remotes-need-a-gateway).

Assign each interface to the same room child and give it a profile matching its joins. A wall button and an iPad tile can then trigger the same Home sequence without duplicating the programming.

## Live app grids

Use the same VT Pro-e layout for Apple TV and Roku. Each player supplies its installed apps. Touchpanel Direct updates each open grid when the player publishes a changed list. On a matching subpage project, changing pages usually takes a visibility change alone. Captions remain available while pictures load.

Use the [matching player versions](docs/LiveGrids.md#receiving-changes) for the new Home programming events. Enable the grid on each participating player. Match the Home media source ID and the profile joins before loading a project. Existing fixed grids can stay in place.

[Set up the player and grid](docs/PlatformTransition.md#live-app-grids) · [Plan the subpage joins and artwork](docs/LiveGrids.md)

## Download the installer

**Why a pre-release?** The installers still await production signing. Check the download and first-launch instructions for your platform.

Open [GitHub Releases](https://github.com/oznetmaster/TouchpanelDirect/releases), choose **1.1.0-rc.1** when available and expand **Assets**. Download the ZIP for your computer and `SHA256SUMS.txt`. [Verify the download](docs/GettingStarted.md) and extract the entire ZIP.

| Computer | ZIP filename ends in | Open |
| --- | --- | --- |
| Windows x64 | `win-x64-unsigned.zip` | `Start Touchpanel Direct.cmd` |
| Mac with Apple silicon | `osx-arm64-adhoc.zip` | `Touchpanel Direct.app` |
| Mac with Intel processor | `osx-x64-adhoc.zip` | `Touchpanel Direct.app` |

Use a **Windows PC or Mac** to commission rooms, back up and restore configurations, and deploy compiled VTZ files to supported panels over SSH/SFTP. Designing or compiling a project in VT Pro-e requires Windows. If you commission on a Mac, bring the compiled project with you.

Each ZIP includes the Touchpanel Direct installer, the Home driver, the handbook and examples. **For a new installation, start with the ZIP.** It includes everything you need from this release. The separate `TouchpanelDirect.pkg` is for Crestron Home. The **Source code** archives are for developers.

## Get the driver through NuGet

If you manage drivers through a NuGet feed, the [Crestron Home Driver Feed Installer for Windows](https://github.com/oznetmaster/Crestron-Home-Driver-Feed-Installer/releases/latest) can find, inspect and upload the same driver to a Home processor. Use version 1.1.0 or later for pre-release support.

Once the [Touchpanel Direct driver package](https://www.nuget.org/packages/CrestronHomeDriver.NeilColvin.TouchpanelDirect/1.1.0-rc.1) is listed on NuGet.org, follow these steps.

1. Open **NuGet feed** and select **Include prerelease**. This option starts off each time you open the program.
2. Search for `CrestronHomeDriver.NeilColvin.TouchpanelDirect`. Select `1.1.0-rc.1` and check the **Manifest** and **README** tabs.
3. Verify the target processor and upload the driver. Complete the installation or update in Configure Pro.

The NuGet package contains the driver and links to the installer ZIPs. For room setup, panel assignments, project deployment, backup and restore, use the [Touchpanel Direct installer for Windows or Mac](#download-the-installer). If you already have the ZIP, you can skip the NuGet steps.

## Before you start

> **Pre-release · Version 1.1.0-rc.1 · SDK 29 · Windows x64 and macOS.** Review the [tested Home versions and limits](docs/Compatibility.md) before planning a site.

**Before opening the installer** — Windows binaries are unsigned. Mac apps have local ad hoc signatures without Apple Developer ID or notarisation. See [download verification and first launch](docs/GettingStarted.md). The installer includes the matching Home platform driver.

**Check the panel first.** Crestron Home-only residential touchpanels (-R models, including TSW-1070R) cannot run a custom VT Pro-e project and are incompatible with Touchpanel Direct. Keep them on the native Home interface. For Direct, check the full model number and confirm that the panel supports User Project mode before ordering or reusing it.

[Changelog](CHANGELOG.md) · [Release notes](docs/ReleaseNotes.md)

## Across the house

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

Keep CIP and project HTTP on a trusted network. Keep backups, credentials, customer projects and site files private. The installer runs locally on Windows or macOS. After commissioning, the dealer can disconnect the Windows PC or Mac. The panels communicate with the processor directly during everyday use.
