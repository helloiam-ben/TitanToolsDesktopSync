# TitanTools Desktop Sync

**Find a guild crafter sooner.** Keep recipes and profession ranks in Titan’s Profession Hub up to date from your TitanTools save. Guild members can look up who can craft an item or help with gathering.

> [!NOTE]
> **macOS preview.** The guild download currently supports Windows. Test builds for Apple silicon and Intel are available through GitHub Actions. A regular Mac download will follow Apple Developer ID signing, notarisation and testing by Mac guild members. [Track the Mac preview](https://github.com/helloiam-ben/TitanToolsDesktopSync/issues/3).

## Download

- [Latest Windows release](https://github.com/helloiam-ben/TitanToolsDesktopSync/releases/latest)
- [Profession Hub and device requests](https://forever.titan-guild.com.au/#profession-sync)

The app uses the .NET Framework that ships with Windows 10 22H2 and Windows 11. It runs under your Windows account without administrator access. The build is tested on Windows 11 x64. Other Windows versions and architectures have not been tested on real hardware.

The executable is unsigned. Windows may show an unknown publisher warning. The release publishes a SHA-256 checksum so you can check the file you received. If your computer blocks unsigned software, leave that protection in place.

## Get started

1. Log out of WoW or type `/reload` in game to save your TitanTools data.
2. Sign in to the Tracker with Discord and open **Settings → Misc → TitanTools Desktop Sync → Get device key**. Guild members with an approved Raider List link receive a key. Keep it private.
3. Run **TitanToolsDesktopSync.exe** and follow the setup guide. Choose your WoW account, choose a character if prompted, and paste the key. Choose **Pair this PC**.
4. Choose **Start Background Sync** when ready. The app checks every five minutes while it is open or minimised to the notification tray. Open **Last sync report** to see what reached the Tracker.

Existing users can run the downloaded update. The app keeps the saved device key and disables the older Windows task when the new window opens. Choose **Start Background Sync** to start the new session. The installed app lives at `%LOCALAPPDATA%\TitanToolsRecipeSync\TitanToolsDesktopSync.exe`. To uninstall, choose **Settings → Wipe Config**, exit Desktop Sync, and remove the TitanToolsRecipeSync folder from your local app data. Ask the guild owner to revoke your key if you also want to remove its access to the Tracker.

## Data and controls

The home screen shows whether background sync is running and the time of the last successful check on **Last sync report**. Use the minus button to minimise to the helmet icon in the notification tray. Right-click the minimise message to dismiss it. Right-click the helmet to open the window, start or stop background sync, or exit. The close button exits Desktop Sync and ends syncing for the session.

**Settings** has separate switches for launching with Windows and starting sync whenever Desktop Sync launches. Both start off. Turn on Windows startup to reveal **Start minimised in tray** below it. That option sends Windows launches straight to the helmet in the notification tray. Opening Desktop Sync manually shows the window. **Change Setup** opens the account controls. **Enter a new key** asks for confirmation before showing a field. The existing key stays saved until the Tracker verifies the replacement. **Wipe Config** asks for confirmation, clears the local pairing, preferences and report, and returns to first-time setup.

Open **Last sync report** to see the latest attempted check, the last successful upload and any errors. Use **Previous** and **Next** for longer reports. A successful check advances the button time even when there are no changes to upload.

The app sends character names, learned recipe IDs, reported profession ranks and caps, and eligible loot awards to the Tracker over HTTPS. It reads the local file as data, runs no Lua, and collects no analytics. Windows encrypts the stored key for your Windows user. The guild owner can revoke it.

The Tracker saves member recipe additions for their linked characters and skips ambiguous matches. The guild owner reviews proposed removals, restored recipes and guild collector changes under **Officer Hub → TitanTools imports → Recipe sync**. Desktop Sync skips unchanged data.

Keys requested by members can update recipes and skills only for characters linked to the requesting Tracker account. For an owner-managed guild collector, select **Include guild reports** during pairing to submit cached guild recipes for owner review. Automatic skill updates require a linked member device key. Use a separate key for each device you authorise.

### Guild loot history

Desktop Sync includes guild loot history for the selected WoW account. It checks that your key can upload and that the Tracker supports officer review before sending loot. Pause background sync to stop all scheduled uploads. If you replace a member device key in the Tracker, the old key stops working and the new key is shown once.

Desktop Sync sends up to 500 eligible delivered awards from the selected addon save in TitanTools History format. The Tracker queues new desktop awards under **Officer Hub → Admin & Maintenance → TitanTools imports → Review synced loot**. An officer publishes checked awards to Loot History. The Tracker ignores duplicates, including awards already added by an officer. Removing a local award does not delete it from the Tracker. **Legacy Loot History Import** in Officer Hub accepts a History code from TitanTools → Raid Loot → Settings → Export → History.

## Build and verify

On Windows, run Build.ps1 from this repository. Add the -Verify switch to compile and run the offline checks. Building uses the system Windows .NET Framework compiler. The app binaries are separate from the test binary.

If you find a security issue, use [private vulnerability reporting](https://github.com/helloiam-ben/TitanToolsDesktopSync/security/advisories/new) if available. Keep real SavedVariables, device keys and guild data out of issues.
