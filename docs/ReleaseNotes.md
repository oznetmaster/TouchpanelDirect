# Touchpanel Direct 1.1.0-rc.1

This release candidate pairs a Crestron Home SDK 29 platform driver with a local, browser-based installer. A custom VT Pro-e project can put the controls a household uses most on one screen. For example, an entrance panel can recall a lighting scene or move shades through Home programming, while a handheld remote in the same house controls a media room.

One platform serves the house. Each participating room has its own child, panel assignments, join mappings and programmable events. The installer can review bindings, back up and restore Touchpanel Direct settings, and deploy compiled projects with rollback on supported panels. The included SIMPL migration guide and worksheet help map existing joins to Home actions. Review each action and test it with the actual equipment.

You can design a [new interface](FirstRoom.md) and [migrate existing panels](SimplToHome.md) in the same installation. We used both approaches on our sample systems, including a new [Crestron Go project for iPad](PlatformTransition.md#go-and-app-grids). See the [changelog](../CHANGELOG.md) for feature details.

## Changes in 1.1

The SDK 29 platform driver reports version **1.1.000.0151**.

- Switched panel feedback to event-driven updates and asynchronous CIP and image transfers. Each connection preserves write order.
- Reused prepared images across panels and accelerated Roku artwork resizing. Compatible Apple JPEGs can be served directly.
- Added shared Apple TV and Roku grids with optional preconfigured VT Pro-e subpages. The processor can serve artwork locally. A missing picture leaves the app name usable.
- When the app list changes, the driver clears displaced graphics and their old actions. It uses the current list when you reopen a grid or a panel requests its joins.
- Improved source following after quiet periods and reconnects. Repeated equivalent room snapshots no longer trigger duplicate status feedback.
- The installer accepts commissioning receipts and migration backups from 1.0.0-rc.1 (driver 1.0.000.0000). Existing site and device identity checks still apply.
- The project scanner reads indirect graphic path serial joins. Review the [grid setup](LiveGrids.md) before changing the panel profile.

## Choose your download

**Why a pre-release?** The installers still await production signing. Check the download and first-launch instructions for your platform.

| Computer | ZIP | Requirements |
| --- | --- | --- |
| Windows x64 | `TouchpanelDirect-1.1.0-rc.1-win-x64-unsigned.zip` | ASP.NET Core Runtime 10 x64 and a current browser |
| Mac with Apple silicon | `TouchpanelDirect-1.1.0-rc.1-osx-arm64-adhoc.zip` | Bundled runtime and a current browser |
| Intel Mac | `TouchpanelDirect-1.1.0-rc.1-osx-x64-adhoc.zip` | Bundled runtime. Native Intel operation remains unverified. |

Every ZIP includes the same Home platform package. Verify the exact manifest version and checksum against the release assets. The separate `TouchpanelDirect.pkg` is for Crestron Home. On a Mac, open **Touchpanel Direct.app**. Do not run the Crestron package in Apple Installer.

## Before you connect

1. Confirm you are on the publisher's release page. Compare your ZIP's SHA-256 with the matching entry in `SHA256SUMS.txt`. Extract the entire ZIP and read `docs/GettingStarted.md`.
2. Windows binaries are unsigned. Windows may warn about the publisher. Mac apps are ad hoc signed, without Developer ID or Apple notarisation. Gatekeeper can block first launch. Keep system protections enabled and follow [Apple's guidance](https://support.apple.com/en-au/102445) only for a verified download you trust. If your site requires a verified publisher, wait for the signed release.
3. Start with **Work offline**. For a live installation, use a matching Configure Pro version, make a current Home backup and prepare named DevTools credentials. The installer includes the DevTools 1.37.0 library. Credential setup requires a separate console. The guide includes Mac build instructions. macOS can request Keychain approval for each login. When you connect to your processor, allow Local Network access for Touchpanel Direct if you recognise the request. If the connection fails, check **System Settings → Privacy & Security → Local Network** and confirm the Mac is on the correct network.
4. Try one room and one action before expanding. Retain the backup recovery key, original VT Pro-e projects, credentials and other site assets separately. Use **Quit installer** to close the local service.

## Compatibility and feedback

- The driver targets SDK 29. Early Access is unnecessary for the platform itself. Consult `docs/Compatibility.md` for firmware, equipment and test coverage.
- Home-only residential touchpanels such as the TSW-1070R cannot run custom VT Pro-e projects. Check for User Project mode. Creating and compiling VT Pro-e projects requires Windows. Integrated SSH/SFTP transfer covers the TSW-760 and TSW-560P.
- **Basic** exposes essential events in Configure Pro. **Advanced** exposes all mapped events. Changing visibility preserves existing programming. Tell us which controls you expected to find in Basic.
- For feedback include the kit name, computer OS, panel model, Home version and steps to reproduce. Remove site details, credentials, processor lists, browser session links and customer projects.

The software is available free of charge under the MIT licence with Commons Clause and the installation exception in LICENSE.
