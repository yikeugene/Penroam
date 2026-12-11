# Penroam 1.5.4

This update brings a consistent layout to Penroam's dialogs, with grouped controls, clearer labels and action buttons in a common location.

## What changed

- PDF import and export page selection brings the page count, checkboxes, page thumbnails and large preview together. The print layout dialog groups its options and highlights the sheet count next to the settings.
- Workspace settings group writing options and automatic backups, with switches for on/off options and the allowed ranges listed under the backup interval and retention fields.
- Manage pens groups pen type, ink and behavior settings and uses labeled icon buttons to reorder, duplicate and delete presets. Changes take effect when you choose **Save and Use**.
- Notebook creation, page management, search, study, backup and recovery dialogs use more consistent headings, spacing, focus indicators and action placement. Longer forms scroll within the dialog so the main actions stay visible.

## Installation and compatibility

Download `Penroam-1.5.4-Setup-win-x64.exe` and its companion `.sha256` file. The installer includes the .NET runtime and requires Windows 11 x64. It installs for the current Windows account and is unsigned.

Back up existing notebooks before upgrading. This release uses SQLite schema **5** and `.moye` backup format **5** and reads backup formats **1–5**. The default library remains at `%LOCALAPPDATA%\Moye`.

Penroam 1.2.0 and later can use the built-in updater. Install manually when upgrading from 1.1.0 or earlier.

## Verification

The [Windows workflow](https://github.com/yikeugene/Penroam/actions/workflows/windows.yml) checks the test suite, English and Traditional Chinese layouts, packaged SQLite storage, and installation, reinstallation and removal in a disposable Windows runner.
