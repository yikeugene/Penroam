# Penroam 1.6.4

## Read alongside your notes

- Drag the divider to resize the read-only **Reference** pane, or focus it and use the left and right arrow keys. Use **Page Up** and **Page Down** to turn pages and **Esc** to return to writing.
- Ink, typed notes and paper guides stay sharp as you zoom. The pane redraws PDF pages and images for the new scale when zooming stops. **Fit width** now shows the full width of an extended page even in a narrow pane.
- Reopen the pane or choose **Refresh** to see recent edits. The pane keeps the selected page if it still exists.

## Organize pages by section

In **Manage pages**, choose one section or show the whole notebook. **Select all** selects only the pages in view and changes to **Clear selection**. The destination for moving pages is separate from the filter, so you can move pages to a different section without leaving the current view.

This release also fixes a preview issue where pages with different paper colors, spacing or rotation could share the wrong background.

## Installation and compatibility

Download `Penroam-1.6.4-Setup-win-x64.exe` and its companion `.sha256` file. The unsigned installer includes the .NET runtime and installs for the current Windows 11 x64 account. Penroam 1.2.0 and later can also use the built-in updater.

**Back up your notebooks before upgrading**, especially from 1.5.4 or earlier. This release keeps SQLite schema 6 and `.moye` backup format 6 from 1.6.3 and reads backup formats 1–6. Opening an older library upgrades it to schema 6. Penroam 1.5.4 and earlier cannot open the upgraded library or format 6 backups. Uninstalling does not reverse the migration.
