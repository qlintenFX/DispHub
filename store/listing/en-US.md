# Microsoft Store listing (English)

Paste these into Partner Center > DispHub > Store listings > English (United States). The other languages
(de, es, fr, it, ja, ko, nl, pl, pt-BR, tr and zh-Hans .md) go in the same way, or all at once: Export listings gives a CSV
with one column per language, where uploaded pictures appear as Partner Center URLs that other columns can reuse;
fill the columns and use Import listings.

Partner Center: app Store ID `9N5183BRLX34` (https://apps.microsoft.com/detail/9N5183BRLX34), package identity in
`packaging/identity.json`; the `pro` add-on is Store ID `9NMJ1WGTW0B8`.
Field limits are noted in brackets.

## Product name

DispHub: Display Profiles & Vibrance (in every language; reserved in Partner Center so Store search
matches what people look for). The app and the package are still called DispHub.

## Short description [up to 270 characters shown in search]

Display profiles for Windows. Tune gamma, contrast, brightness, colour temperature and vibrance for every display,
and switch with a hotkey, per app or on a schedule like Night light.

## Description [10,000 characters]

DispHub puts your display's look one hotkey away.

Make a profile for each situation (brighter shadows and stronger colours for competitive games, warm and dim for
late-night reading, neutral for photo work) and switch between them instantly. A small on-screen message confirms
the change without stealing focus from your game.

PROFILES THAT FIT HOW YOU USE YOUR PC
• Brightness, contrast, gamma and colour temperature for every connected display
• Your screen's own brightness, on laptops and most monitors, without reaching for its buttons
• Vibrance (colour saturation, like NVIDIA's Digital Vibrance) on NVIDIA, Intel and AMD graphics, including the built-in
  screen of most laptops
• Stream-friendly: OBS, Discord and screenshots capture your normal colours (a capture card shows your profile)
• Global hotkeys for each profile, plus on or off, next and previous
• Quick switching from the notification area

TEMPLATES AND SHARING
• Start from ready-made profiles for games, films and night reading
• Share your own profile as a link; anyone with DispHub can add it in one click

AUTOMATION (DISPHUB PRO, FREE FOR THE FIRST WEEK)
• Per-app profiles: your game or app gets its look while it's in front, and your desktop goes back to normal when
  you switch away (one app is included free)
• Schedules like Windows' Night light, for less blue light in the evening: from sunset to sunrise or set hours, with a
  smooth fade
• Shadow boost: see into dark corners without washing out the rest of the picture
• Different settings for each display
• Profiles that set your monitor's brightness, refresh rate and HDR
• A lower refresh rate on battery for laptop screens
• Unlimited profiles

SAFE AND LIGHT
• Your original colours are saved before anything changes and restored when you turn DispHub off or quit, even after a crash
• Runs quietly in the notification area and uses very little memory
• No account, no ads, no telemetry

Try every Pro feature free for 7 days. After that DispHub stays free with three profiles and one per-app profile;
the one-time Pro upgrade keeps profiles for every app, schedules, per-display settings and unlimited profiles, and
supports development. DispHub is open source on GitHub.

Notes: gamma-based adjustments aren't available while Windows HDR is on. Windows limits how far colours can change
by default; DispHub can lift that limit with your permission for very warm night profiles.

## What's new in this version [1,500 characters]

Leave empty for the first release.

## Product features [up to 20, 200 characters each]

1. Profiles for brightness, contrast, gamma, colour temperature and vibrance
2. Global hotkeys to switch profiles, even in games
3. Vibrance on NVIDIA, AMD and Intel graphics, including laptop screens
4. Works on every connected display
5. Profile templates and shareable links
6. Per-app profiles that switch automatically (one free, every app with Pro)
7. Schedules that switch profiles at sunset, at sunrise or at set times, with smooth fades (Pro)
8. Shadow boost to see into dark areas (Pro)
9. Different settings per display (Pro)
10. Original colours restored on pause, exit or after a crash
11. Light and dark theme, starts with Windows
12. Your screen's own brightness, on laptops and most monitors
13. Refresh rate and HDR in each profile (Pro)
14. A lower refresh rate on battery for laptop screens (Pro)
15. Stream-friendly: OBS, Discord and screenshots capture your normal colours

## Search terms [7 terms, 30 characters each, 21 words in all]

Words in the product name (vibrance, display profiles) are matched already, so the terms add what people type besides.

digital vibrance, saturation, blue light filter, screen brightness dimmer, night light, color temperature, gamma contrast refresh rate

## Screenshots

Use `store/screenshots/*.png` in numbered order: 1920 x 1080 in git; the 3840 x 2160 originals and their PhotoCraft
files are kept outside git (artifacts/store-screenshots-v5). Captions:

1. Change your screen colours in one click
2. A profile for each app (Pro)
3. Switch with a hotkey
4. Schedule your profiles (Pro)
5. Fine-tune the colours
6. Brightness, refresh rate and HDR in each profile (Pro)
7. Small and light

The photos are public-domain U.S. National Park Service pictures (see THIRD_PARTY_NOTICES.md); there are no game
pictures.

## Store art and trailer

- 16:9 Super hero art: `store/art/super-hero-1920x1080.png` (no text; the Store puts the title over its left side)
- 1:1 Box art: `store/art/box-art-2160.png`
- 9:16 Poster art: `store/art/poster-1440x2160.png`
- Trailer: the showcase video, the same one as on YouTube: 25 s, 1920 x 1080 (the Store's required size, scaled down
  from the 4K render), 30 fps, H.264 High at 50 Mbps with AAC-LC 384 kbps at -16 LUFS, made in After Effects from the
  real app and the same photos (artifacts/teaser-ae2, `DispHub-teaser2-store.mp4` and `DispHub-teaser2-thumbnail.png`).
  It is uploaded once to the English listing and picked from the existing trailers in the other languages; not kept in
  git.
- Trailer music: "GAMECUBE" by yung brownie (prod. brownie.), released by the producer as free for profit; the
  credit goes in descriptions, not in the video. Photos: U.S. National Park Service, public domain.

## Store logo

`store/icon-1024.png` (1:1 box art, also used for the 300x300 logo).

## Other fields

- Privacy policy URL: https://getdisphub.com/privacy/
- Website: https://getdisphub.com/
- Support contact: https://github.com/qlintenFX/DispHub/issues
- Copyright: © 2026 qlintenFX
- Category: Utilities & tools
- Additional system requirements: Windows 10 version 2004 or later. Vibrance needs an NVIDIA, Intel or AMD (beta) GPU
  driving the display.

## Notes for certification (restricted capability: runFullTrust)

DispHub is a desktop (WPF) app that adjusts display gamma ramps and GPU colour settings, registers global hotkeys and
runs in the notification area. These need the full-trust desktop runtime. DispHub doesn't install drivers or services
and makes no changes outside its own data folder, except, when the user explicitly asks for it, a Windows gamma-range
registry value set through a UAC prompt.

## Pro add-on

- Product type: Durable, no expiry
- Product ID (in-app offer token): `pro` (the app looks for this token)
- Title: DispHub Pro
- Description [200 characters]: Profiles for every app, schedules with smooth fades, shadow boost, refresh rate and HDR in
  profiles, settings per display and unlimited profiles. One-time purchase.
- Price: USD 5.99 with Microsoft's automatic regional pricing, plus a "Launch price" sale at USD 3.99 until 15 December
  2026; shown in the app's listing and bought from within the app.

## Tip add-ons

- `tip-small`, `tip-medium`, `tip-large`: developer-managed consumables at USD 1.99, 4.99 and 9.99, hidden in the
  Store and bought from within the app only (About page). The app reports each one fulfilled straight away.
- Titles: Small tip, Medium tip, Large tip. Description: the app's About_TipHint line in each language.

The add-on listings exist in the app's first seven languages (German titles: Kleines, Mittleres, Großes
Trinkgeld; the Pro description in each language is in the add-on's listing in Partner Center).
