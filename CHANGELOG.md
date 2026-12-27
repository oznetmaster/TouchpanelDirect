# Changelog

## 1.0.0-rc.1 (unreleased)

**Why a pre-release?** We are waiting only for production signing of the Windows and Mac installers. We plan to ship the same driver and installer in 1.0.0, with Windows code signing and Apple Developer ID signing and notarisation. Signing changes the download checksums.

First public release candidate for the Touchpanel Direct platform driver and installer. The Home driver reports version **1.0.000.0000** and targets SDK 29. See the [release notes](docs/ReleaseNotes.md) for downloads, prerequisites and signing status.

### Custom interfaces

- Create a new VT Pro-e project, reuse an existing layout during a SIMPL migration, or combine both on one Home system. Different panels in a room can share the same Home programming.
- Assign compatible touchscreens, TSR-310 remotes, gateway-connected TSR-302 remotes and Crestron Go on iPad. See [hardware and test coverage](docs/Compatibility.md) before specifying a device.
- Use eight custom events per room to run Home programming for lighting, shades, scenes and other supported actions. Design and verify feedback separately.
- Map media controls to individual sources. Follow room selection and shutdown across panels and use compatible equipment feedback for information such as playback details and app icons.

### Platform and commissioning

- One platform serves the participating rooms. Each room has its own child, profiles and panel assignments. The platform shares media reads and refreshes after commands.
- Choose Basic or Advanced event visibility in Configure Pro while preserving existing programming. Review bindings for changes and restore supported commands in the installer.
- Design offline or connect with read-only or commissioning access. Review the destination before applying a change.
- Back up and restore platform configuration and programming. Keep compiled projects, artwork, credentials and recovery keys separately.
- Deploy and roll back compiled projects on supported panels using SSH and SFTP. Project design and compilation still require VT Pro-e on Windows.

### Installer

- Windows x64 and macOS installers use a local browser interface and CrestronHomeDevTools 1.37.0. Mac builds use Keychain and reuse credentials during a session.
- On Mac, selecting a processor or refreshing inventory retries an unreachable network once after four seconds. If the second attempt fails, the installer shows where to check Local Network access.
- The browser tab identifies the selected system. On Mac, confirming **Quit installer** ends the session and requests closure of a fresh tab. If the browser keeps it open, its title begins with **Closed**.

### Limits

- Home-only residential touchpanels such as the TSW-1070R cannot run these custom projects.
- The Windows candidate is unsigned. Mac candidates use ad hoc signatures without Developer ID or notarisation. Apple silicon was exercised in Safari. Native Intel Mac operation remains unverified.
- The [compatibility matrix](docs/Compatibility.md) distinguishes real equipment tests from simulated configurations.
