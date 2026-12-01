# HVMC release approval

HVMC has two central release channels: `launcher` and `modpack`. Neither channel is published automatically to clients.

## Launcher release

1. Build and publish the GitHub release for the target `vX.Y` tag.
2. Wait until both release workflows have finished attaching all assets.
3. In the HVMC Account Dashboard, create a candidate:
   - Channel: **HVMC Launcher**
   - Version: `X.Y`
   - Source: the matching tag, for example `v3.63`
4. The API checks that the stable GitHub release exists and contains the legacy Windows installer/executable, all cross-platform packages and the SHA-256 manifest.
5. Review the candidate and press **Goedkeuren & publiceren**. Only then do installed launchers see it through `/v1/launcher/releases/launcher/current`.

The launcher client downloads the approved tag and verifies the cross-platform archive against `HVMC-SHA256SUMS.txt`. The legacy Windows client uses the approved tag as well.

## Central modpack release

1. Commit the complete central modpack and its generated `content-index.json` to GitHub.
2. Copy the full 40-character commit SHA that contains that index.
3. In the dashboard, create a candidate:
   - Channel: **Centrale modpack**
   - Version: the modpack release number
   - Source: the full commit SHA
4. The API checks the index structure and file hashes before the candidate can be saved. It derives the Minecraft version from the version markers in the mod JAR filenames, rejects mixed/ambiguous mod lists, and verifies that the bundled Fabric profile matches the detected Minecraft version. The selected Minecraft/Fabric versions are returned to launchers; they are no longer fixed in the cross-platform launcher.
5. Review and approve the candidate. Every organization then receives the same published modpack from that immutable commit through `/v1/launcher/releases/modpack/current`.

## Safety behavior

- Candidate creation never publishes a release.
- Publishing revalidates the source before switching the channel's active release.
- The dashboard shows the latest three versions by default (including the selected modpack folder, such as `26.2`). Use the GitHub search field to find older versions; matching search results show the full result set. Use the GitHub search field to find older stable launcher releases or earlier commits that changed `content-index.json`, then import the selected source as a pending candidate. The stored release history is searchable as well. The previous published release remains in history as **Eerdere versie**; select **Instellen als huidige versie** to roll back to it. The launcher updater applies the selected older launcher release automatically on the next launcher start.
- Rejected candidates remain in history.
- If no approved release exists, launcher updates are not downloaded and modpack synchronization does not follow the moving `main` branch.
- Organization accounts, PCs and permissions remain separate; release channels are global to the shared server.
