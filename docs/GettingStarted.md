# Start Touchpanel Direct 1.1.0-rc.1

## Verify the pre-release before opening it

Use the ZIP for your computer from the publisher's GitHub release. Before extracting it, compare its entire SHA-256 with the matching entry in SHA256SUMS.txt. For example, in the download folder run `Get-FileHash .\TouchpanelDirect-1.1.0-rc.1-win-x64-unsigned.zip` in PowerShell or `shasum -a 256 TouchpanelDirect-1.1.0-rc.1-osx-arm64-adhoc.zip` in Terminal. On Intel use the osx-x64 filename. A matching hash confirms the downloaded bytes. Verify the source separately. Stop if anything differs.

Windows may show Unknown publisher or a SmartScreen warning. The Windows kit has no publisher signature. The Mac apps have local ad hoc signatures and lack Developer ID signing and Apple notarisation. If you need a verified publisher, wait for a signed release. Leave system security settings enabled.

On a Mac, extract the ZIP in Finder, move the entire Touchpanel Direct folder to a permanent location and open the app. If macOS cannot verify the developer, proceed only if you have checked the download and trust its source. After the first attempt, open **System Settings → Privacy & Security** and select **Open Anyway** for Touchpanel Direct if available. Confirm the app name. Stop if macOS reports damage or malware, or if device policy blocks the app. See [Apple's guidance](https://support.apple.com/en-au/102445).

The installer opens in your default browser and runs on your computer. Keep the local session link private. Use **Work offline** to explore layouts without a processor. The platform driver runs on Home after commissioning, so the computer can leave the site.

## Choose a kit

* **Windows x64** needs the [ASP.NET Core Runtime 10 x64](https://dotnet.microsoft.com/download/dotnet/10). Extract the full ZIP before running **Start Touchpanel Direct.cmd**. Keep the Installer folder intact.
* **Mac** users can check the chip under **About This Mac**. Use osx-arm64 for Apple silicon or osx-x64 for Intel. The Mac app includes its runtime. Extract the whole ZIP, retain the documentation and open **Touchpanel Direct.app**. Use **Quit installer** when finished. Closing a tab can leave the local server running.
* **TouchpanelDirect.pkg** is the Crestron driver. The installer already contains it. Do not open it with the macOS package installer.

Start with **Work offline**. Before connecting a live site, confirm the processor identity and make a backup.

## Prepare a live connection

Keep the controller and panels on a trusted network. Verify addresses and device identities independently. Make a current Home backup first. Use Configure Pro matching the Home firmware. VT Pro-e project creation and compilation take place separately on Windows. The Mac can deploy a compiled VTZ over SSH/SFTP on supported panels.

Already have a DevTools processor entry and JSON bindings on this account? Skip to **Add processor**. For a new installation, use the [DevTools 1.37.0 release](https://github.com/oznetmaster/CrestronHomeDevTools/releases/tag/v1.37.0). The public console ZIP is for Windows. On Mac use a matching native build of the console. The installer includes its own library but does not install a standalone console.

On Windows open a terminal in the extracted console folder. Run the first command only when creating a new store.

```powershell
.\CrestronHomeDevTools.Console.exe credentials create
.\CrestronHomeDevTools.Console.exe credentials configure --kind Processor --name house
.\CrestronHomeDevTools.Console.exe credentials configure --kind CrestronDevice --name hall-panel
```

On Mac open Terminal in the native console folder. Run the first command only for a new store. Skip the panel entry if you are only connecting to Home.

```sh
./CrestronHomeDevTools.Console credentials create
./CrestronHomeDevTools.Console credentials configure --kind Processor --name house
./CrestronHomeDevTools.Console credentials configure --kind CrestronDevice --name hall-panel
```

If you need to build that console, install the .NET 10 SDK and Git. From a new folder, use the published source tag and verify the commit before building.

```sh
git clone --branch v1.37.0 --depth 1 https://github.com/oznetmaster/CrestronHomeDevTools.git
cd CrestronHomeDevTools
test "$(git rev-parse HEAD)" = a3ad732a7055fb580e69b531e133285eb7cb4447 &&
dotnet publish CrestronHomeDevTools.Console/CrestronHomeDevTools.Console.csproj -c Release -o "$HOME/DevTools137"
cd "$HOME/DevTools137"
```

Enter passwords only in private credential prompts. Confirm the processor HTTPS certificate and commissioning SSH fingerprint, plus the panel SSH fingerprint if needed. Use separate named entries for each device. Keep a private JSON file with the actual absolute store directory and the names just configured. For example, for a Mac user named dealer using the default store, verify the path before saving.

```json
{"storeDirectory":"/Users/dealer/Library/Application Support/CrestronHomeDevTools/PrivateStore","processor":"house","crestronDevice":"hall-panel"}
```

On Windows see the path example in **Help**. Use **Add processor** to enter a name, the saved host and the full bindings file path. Start with read-only access for inspection. For changes select commissioning and supply the original weather key file if the site uses weather. Check the selected site and [walk through one room](FirstRoom.md).

## Returning to a site

Save processor remembers the site. Keep the original account, bindings file and store. On a Mac use **Quit installer** before handing the computer to someone else. Keep protected backups on the original computer and account. They depend on DPAPI on Windows and a separate recovery key in Keychain on Mac. They cannot be transferred between operating systems. Keep a separate Home backup and original project files. See [recovery](PlatformTransition.md).

## First connection on a Mac

macOS may ask for two permissions. Keychain lets the installer read a saved login. Local Network lets it reach the processor. If you recognise the installer and want to connect, allow both. If the network is unreachable when you select a processor or refresh, the installer retries that inventory read once after four seconds. If the prompt took longer, select the processor again. Check **System Settings → Privacy & Security → Local Network → Touchpanel Direct** if it still cannot connect.

Use **Quit installer** to end the session. Safari may keep the tab open. A tab labelled **Closed** is safe to close with **⌘W**.

## Recognising Keychain prompts on a Mac

**Save processor** remembers the system on this Mac. Choose that system on the next visit. Keep its DevTools bindings file and named store in place. The installer saves references to logins. A copied project does not grant access on a different Mac.

When you connect, macOS can ask for the login Keychain password. Enter it only in the macOS prompt for the installer you opened. The long name starting with `CrestronHomeDevTools.PrivateStore.` identifies the DevTools store. It can look identical for a processor and a panel because each uses a separate item in the same store. Creating another store changes the suffix. If the request is unexpected, deny it and check the application and bindings.

* **Allow** (or **Allow Once**) authorises one read. During the installer session each login can be reused for up to ten minutes after its last use. Review and apply still check the target and its saved identity.
* **Always Allow** can authorise this app for that item on future visits. Use it only on a trusted Mac. A different app build or a replacement item can prompt again. This permission follows the login, so two projects using the same login share its permission. Use distinct named entries if projects require separate approval.
* **Quit installer** clears the session, including logins still in use by the cache. Closing a browser tab alone leaves the installer running. To change lasting permission, review the item's Access Control in Keychain Access. See [Apple's Keychain access guide](https://support.apple.com/en-gb/guide/mac-help/kychn002/26/mac/26).

Windows continues to use DPAPI. The separate local recovery key for protected records has its own access rules.
## Adding a live app grid

First confirm room selection and Room Off. Back up the project and profile, then configure one [live source](PlatformTransition.md#live-app-grids) and check the [tile assignments](LiveGrids.md) before adding it to other panels.
