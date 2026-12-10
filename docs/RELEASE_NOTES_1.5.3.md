# Penroam 1.5.3

Penroam 1.5.3 gives the paper more room, reduces background work during writing and strengthens touch rejection around pen input.

## Fixes and improvements

- The notebook header now uses one row for writing tools, favorite pens and common actions. A single **Menu** button opens all nine feature categories. Page layout, reference, fit and zoom controls sit in the status bar below the paper, and **Manage pages** is beside the sidebar's Pages heading.
- Favorite pens appear as compact color dots, with a short bar for highlighters and a ring around the active preset. Names, widths and number shortcuts remain available in tooltips and accessible labels. The header adjusts to narrower windows and long notebook titles.
- Home, sidebar, menus, settings and shared controls use updated spacing, colors and focus indicators. Icon buttons retain accessible names, tooltips and 44-DIP targets. Fit Page and Fit Spread commands now follow the selected interface language.
- Pen contact and reported hover activity reject new touches across the page, sidebar and toolbars. Rejected contacts stay blocked until lifted, including their promoted mouse events. A short quiet period follows pen exit; missing exit events expire after the last reported activity. Unusually wide or tall contacts are rejected when the device supplies contact dimensions.
- Thumbnail generation waits during pen activity and briefly after edits. On-screen thumbnails reuse frozen bitmaps without a PNG encoding and decoding round trip.
- Editor autosave and recovery snapshots reuse immutable ink arrays while still copying editable metadata. Public save scheduling retains its defensive copies.
- Fit Width avoids unnecessary refits after each stroke or unrelated viewport-height changes, resumes a pending refit after input settles, and shares the zoom transform across realized page editors.

## Installation and compatibility

Download `Penroam-1.5.3-Setup-win-x64.exe` and its companion `.sha256` file. The installer includes the .NET runtime, installs for the current Windows account and creates desktop and Start menu shortcuts. Windows 11 x64 is required. The installer is unsigned.

Back up existing notebooks before upgrading. SQLite schema **5** and `.moye` backup format **5** are unchanged; backup formats **1–5** remain readable. Existing installation identity and the default `%LOCALAPPDATA%\Moye` library location are preserved.

Penroam 1.2.0 and later can use the built-in updater. Install manually when upgrading from 1.1.0 or earlier.

## Verification and limits

The release workflow runs the Windows test suite, English and Traditional Chinese detached layout checks, self-contained SQLite package checks, and installation/reinstallation/uninstallation checks in a disposable Windows runner. See the matching [GitHub Actions run](https://github.com/yikeugene/Penroam/actions) for the published build's results.

Desktop checks with synthetic notes covered the compact toolbar, category menus, Fit Width and sidebar switching, paper-only tools, preset selection and the pen-settings popup. These checks do not establish hardware performance, pressure response, touch or palm rejection. Physical pen/touch validation and broader IME testing remain outstanding. Native Windows dialog buttons follow the Windows language; upstream release notes and technical error details may retain their original language.
