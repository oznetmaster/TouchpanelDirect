# Live app grids in VT Pro-e

Use one grid per source slot. Set `Player` to `apple:<id>` or `roku:<id>` using the Home media source ID. Enable the live app feed on that player. Touchpanel Direct shares a local subscription across panels. A change to the published list updates open grids. The next visit to a different source uses its current list. There is no periodic grid scan. A Roku grid can request a fresh list on entry if the player supports it.

## Matching a subpage project

For a profile that already works with a dynamic player, keep its `Press`, `Visible`, `Label`, `Graphic`, `Prev` and `Next` fields. The original join ranges remain reserved. Add these properties **only after** the matching project has been loaded on the panel.

```json
{
  "PageSize": 6,
  "SubpageBase": 4000,
  "SubpageCount": 5
}
```

This fragment describes five subpages of six apps. It belongs inside one grid entry. Set both subpage fields to zero or omit both for a project with one reusable set of tiles. Each subpage must have the same layout. Reserve a separate block of 400 join numbers per grid. In this example the next block could start at 4400.

| Object | Join | First subpage | Second subpage |
| --- | --- | --- | --- |
| Subpage visibility | Digital base + page | D4000 | D4001 |
| Text and text visibility | Serial and digital base + 100 + position | S/D4100–4105 | S/D4106–4111 |
| Indirect graphic URL and visibility | Serial and digital base + 200 + position | S/D4200–4205 | S/D4206–4211 |
| Press on either object | Digital base + 300 + position | D4300–4305 | D4306–4311 |

Page and position start at zero. Position runs across subpages. Set the caption and its graphic to the same rectangle with the image above the text. Bind both presses to the same digital join. Set the indirect graphic refresh interval to zero. Keep the artwork opaque over the caption. Use matching artwork and object proportions to avoid exposed text at the edges.

Choose a base from 1 through 32369. Page size must be 1 through 72, with no more than 100 positions across all subpages. When the catalogue exceeds the available positions, the same pages hold the next group of apps. Paging inside a prepared group changes which subpage is visible. A list change clears displaced positions before they can be selected again. An app with no available image keeps its text. A temporary loss of the feed does not mean that the player has removed all apps.

## Artwork

Static `Art` entries take precedence. Setting `AppleStores` opts into third-party app ID lookup with Apple. Subpage projects and RF remotes use the processor to fetch and serve matching artwork. Existing IP projects without subpages can fetch the Apple URLs directly. For live Roku artwork, set `"RokuIcons":true` and use `roku:<private IPv4 address>` as the playback source for the same slot. Keep the Home media source ID in `Player`. The [artwork setup](Installer.md) explains the two settings. Allow the panel to reach TCP 49482 on the processor for local artwork. The processor serves a common versioned transparent PNG for clearing. A panel may reuse an image locally or ask the server for it again.

An HTTP response or a serial join write cannot confirm what a panel displays. Verify initial entry, a changed list, deletion, the last partial page and reconnect on the installed project. Check that a press selects the app shown and that unused positions do nothing.

## Receiving changes

Use Apple TV V2 0.4.0-beta.1 or Roku V2 0.3.0-beta.1 for the new programming events. Each player establishes its initial list without firing `appListChanged`. Adding, removing or renaming an entry can fire the event. Home sequences are optional. Touchpanel Direct receives the list over the processor-local subscription even when no sequence uses that event.

Apple TV refreshes its list at connection and during its regular Companion check. Roku reads the list on connection, reconnection, grid entry, detection of an unfamiliar active app or **Refresh Apps**. If an installation elsewhere leaves an idle Roku page unchanged, reopen the grid or run **Refresh Apps**. These triggers concern app discovery. Room and playback feedback have separate update schedules.

## Artwork and reconnection

When the app list arrives, Touchpanel Direct queues first-page Apple artwork lookups in the background. Apple lookups are spaced out, so a caption can appear before its logo on a cold start. The panel can still select the app. An already fitted JPEG with no orientation correction can pass through without another encode. The processor prepares PNGs for Roku WebP artwork.

Subpage grids share a bounded in-memory cache of prepared images for up to five minutes. The cache holds at most 48 entries and 2 MiB of payloads. An entry can be evicted sooner if space runs short. A changed artwork address can trigger a new download. Repeated requests from a panel can still transfer cached bytes on the LAN.

A sleeping remote may miss a source or list change. On wake, the driver answers join requests using the current list. A delayed resend covers the visible image addresses when the same grid is still active. On an RF remote the gateway carries join feedback and Wi-Fi carries the artwork. Test both paths by leaving the handset asleep through a change and waking it without a source or page press.

## Troubleshooting

- **All names, no pictures** — Verify the profile’s artwork options and network access from the panel to the processor. RF can carry captions and URLs while Wi-Fi is unavailable for image downloads.
- **Old app in a new position** — Check the joins on every subpage, including the last partial page. Both text and image objects must send the same press join. A changed slot uses a shared transparent image while its new artwork is prepared.
- **Wrong page after waking** — Check the source page join and its feedback. A handset may be quiet while still awake. The driver sends the first page command and waits for fresh traffic before retrying on a quiet link. It answers requested joins from the current list.
