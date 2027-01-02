# Changelog

## 1.1.0-rc.1 - 2027-01-02

The SDK 29 platform driver reports version **1.1.000.0151**.

- Switched panel feedback to event-driven updates and asynchronous CIP and image transfers. Each connection preserves write order.
- Added live app grids for compatible source drivers. Panels can share one feed per source and use optional preconfigured VT Pro-e subpages.
- The processor caches and serves artwork across panels. It resizes images faster and serves compatible JPEGs without converting them. If artwork is unavailable, the app name remains selectable.
- Open grids update when the source changes its app list. Touchpanel Direct clears outdated images and button actions, then uses the latest list when a panel reopens the grid or requests its joins.
- Improved source following after quiet periods and reconnects. Repeated equivalent room snapshots no longer trigger duplicate status feedback.
- The installer accepts commissioning receipts and migration backups from 1.0.0-rc.1 (driver 1.0.000.0000). Existing site and device identity checks still apply.
- The project scanner reads indirect graphic path serial joins. Review the [grid setup](docs/LiveGrids.md) before changing the panel profile.

## 1.0.0-rc.1

**Why a pre-release?** The installers still await production signing. Check the download and first-launch instructions for your platform.

First public pre-release of the Touchpanel Direct platform driver and installer. The Home driver reports version **1.0.000.0000** and targets SDK 29. See the [release notes](docs/ReleaseNotes.md) for downloads, prerequisites and signing status.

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
- The Windows installer is unsigned. The Mac installers use ad hoc signatures without Developer ID or notarisation. Apple silicon was exercised in Safari. Native Intel Mac operation remains unverified.
- The [compatibility matrix](docs/Compatibility.md) distinguishes real equipment tests from simulated configurations.
