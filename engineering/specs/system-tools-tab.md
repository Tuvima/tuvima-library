# Spec: Tools become a tab of System

> **Status:** Locked · **Version:** 1 · **Last updated:** 2026-12-02 · **Related docs:** [Settings and setup simplified](settings-and-setup-simplified.md) · [Mobile versions of films](mobile-versions-of-films.md) · [Playback path](playback-path.md) · [Plugins v5](plugins-and-integrations-v6.md) · [Mock-ups](../design/mockups/tools-review.html)

## Goal
One clear place to see whether this computer and the programs Library needs are ready, the same in Settings and in first-run setup, with each feature's settings living in exactly one place.

## Scope
**In:** Move Tools into System as a tab. New page sections This computer, Programs, Features. One status line and one Check again. Graphics test lives only here. Local AI as a Features row. Restore official plugins moves to Plugins. Wording fix. Setup Tools step uses the same parts.
**Out:** The Mobile versions settings page itself (owned by the Mobile versions spec, at Playback > Mobile versions). Local AI page content. Provider and plugin changes beyond moving one button.

## Decisions made (Shy, 2026-12-02)
- **D1.** Tools is a tab of System, between Health and Scheduled tasks (System: Health · Tools · Scheduled tasks · Logs · Advanced). Tools leaves the Server menu (eight entries). The old address is not found, no redirect.
- **D2.** The graphics card and speed live on the Tools tab only: one card, one "Test this computer" button that runs the encoding check and the speed measurement. Playback > Quality drops its Graphics hardware card and shows one line pointing to System > Tools. Health keeps processor, memory and storage and points to Tools in one line.
- **D3.** Restore official plugins moves to the Plugins page (amends Plugins v5 D57).
- **D4.** Local AI is one Features row (status Off, Later in setup, On when models are loaded, with Manage) in Settings and in setup. The AI runtime program row and the "Local AI models" group on Tools go away; the Local AI page is unchanged.
- **D5.** Page sections: This computer, Programs, Features. Only Programs rows offer Install, Locate, Download again. Features rows have name, one line, status, a switch when the feature has one, and Manage.
- **D6.** One status line at the top ("All ready" · "1 needs a fix" · "Downloading 1", with Checked time) and one Check again, same words and place in setup. The old summary line and per-row/footers Check again go away. The message after Check again clears when you leave or check again.
- **D7.** Status wording: Ready, Not installed, Downloading n%, Needs a fix (replaces "Broken").
- **D8.** Mobile versions settings live at Playback > Mobile versions (supersedes "Settings > Tools > Mobile versions" in Mobile versions Version 11). Tools and setup show only its Features row; Manage opens the Playback tab. A feature waiting for a program says "Waiting for FFmpeg"; a feature that cannot work yet says why and is hidden in setup until it can.
- **D9.** Mock-up screens 9 and 10 of the Mobile versions mock-ups are replaced by screens 2 to 5 of the Tools review mock-ups.

## UI behaviour
Per mock-ups 2 to 7. Loading: "Checking your tools" bar. Error: "Could not check the tools" with Try again. Phone: same rows, full-width 44 px buttons under each row, the computer card keeps the gauge and three numbers together. Setup: same status line, same computer card (no test button, the test runs by itself), same Features rows (Mobile versions shows Change hours; hidden until a Managed film library exists). Administrators only, as today.

## Data/model changes
None to stored data. Wording moves into the wording file (Last checked, messages). Settings menu map loses Tools and gains a System tab. Contracts unchanged unless the capacity and graphics test are combined into one Engine action (to be confirmed in WP2).

## Work packets
1. **Menu and tab move.** Tools tab under System, remove the Server menu entry, route and tests. Files: SettingsNav.cs, Settings.razor, nav tests (to be confirmed). Depends: none. Mechanical. Done when: System shows five tabs, Tools address not found, menu has eight Server entries.
2. **This computer card.** Merge capacity panel and graphics card into one with one Test button; remove the Playback > Quality card and add the pointers. Files: ComputerCapacityPanel.razor, GraphicsHardwareCard.razor, Playback pages, Engine test action (to be confirmed). Depends: 1. Standard. Done when: one button runs both checks on Tools; Playback shows only a pointer.
3. **Programs and Features rows.** Sections, one status line and Check again, Features row component, Local AI row, remove AI runtime row and models group, wording and "Needs a fix". Depends: 1. Standard.
4. **Restore official plugins to Plugins.** Depends: none. Mechanical.
5. **Setup Tools step.** Same parts, phone parity, Features rows (Mobile versions row hidden until a Managed library). Depends: 2, 3. Standard.
6. **Docs and mock-ups.** Replace Mobile versions screens 9 and 10; presentation rules; public docs pages for Settings. Depends: 1 to 5. Mechanical.

## Local checks
Tools tab on SHY-DESKTOP with real tools missing and downloading (Tesseract); Test this computer once; phone width 1024/1280/1440/phone proof; setup on a clean data store.

## Risks and open questions
- The Mobile versions thread must finish moving its page to Playback before packet 3 shows its Manage link; until then the row is hidden.
- Combining the two tests may need an Engine change (WP2).
- Open: none from Shy.

## Plain English summary
Tools becomes the health tab of System, sorted into your computer, the programs it needs and the features that use them. One check button, one set of words, same page in setup. Each feature's settings live in one place and Tools just links to them.
