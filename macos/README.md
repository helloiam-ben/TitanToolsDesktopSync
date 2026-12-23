# TitanTools Desktop Sync for macOS

Desktop Sync for Mac is a preview targeting macOS 14 or later on Apple silicon and Intel. It uses the Windows v1.3.3 SavedVariables parsers and Tracker routes for guild recipes, profession skills and loot. The app keeps the device key in the macOS Keychain and includes the native exporter in the app bundle.

## Before testing

The macOS preview workflow builds and checks both packages. GitHub makes the test ZIPs and SHA-256 files available under **Artifacts** on a successful run. Use a Developer ID-signed and notarized package for guild testing and normal installation. Apple explains the signing and notarization requirements in its [Developer ID guide](https://developer.apple.com/developer-id/).

## Guild tester checklist

1. Note your macOS version and whether your Mac uses Apple silicon or Intel. Open the notarized app from Applications.
2. Log out of WoW or run `/reload`. On the setup screen, select your WoW account. If discovery misses it, use **Browse** and choose the account folder containing SavedVariables.
3. Sign in to the Tracker with Discord. Under **Settings → Misc → TitanTools Desktop Sync**, get a device key and paste it into the Mac app. If the account has several saved characters, select the character you intend to sync.
4. Start background sync. Confirm a known recipe and an eligible loot history entry appear on the Tracker. Check **Last sync report** for recipes, profession ranks and loot. New data syncs automatically. Local changes never remove recipes or loot from the site.
5. Minimise to the helmet in the menu bar. Right-click the notice to dismiss it. Open the app again from the helmet. Close the app and confirm its menu-bar icon goes away.
6. If you want to test startup, turn on **Launch TitanTools Desktop Sync when I log into macOS** and **Start minimised in menu bar**, then sign out and back in. Check that the helmet appears and the window opens from its menu.
7. Share the Mac model or processor type, macOS version and what you saw. Keep device keys, raw WoW saves, and private guild data out of feedback.

## Build

On a Mac with Xcode Command Line Tools and the .NET 10 SDK, run `bash macos/build.sh` at the repository root. It builds for the Mac’s CPU, runs fixture checks and writes a ZIP and checksum to `macos/dist`. Set `TITAN_DEVELOPER_ID` and `TITAN_NOTARY_PROFILE` on an authorised signing machine to produce a Developer ID-signed, notarized package. The script uses the named Keychain profile and leaves signing credentials out of the source tree.

## Signing

The CI downloads are build artifacts for technical verification. For a guild testing link, use an Apple Developer Program team with a **Developer ID Application** certificate and an authorized Mac signing environment. The certificate and private key stay in that environment's Keychain. Set up a notarytool Keychain profile there, then build with the two variables documented above. A signed test build stays a preview until Apple silicon and Intel volunteers verify pairing, account discovery and live sync. The preview does not change the Windows download.
