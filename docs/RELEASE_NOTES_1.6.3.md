# Penroam 1.6.3

**Back up your notebooks in your current version before upgrading.** Opening a library in 1.6.3 upgrades it to SQLite schema 6. Penroam 1.5.4 and earlier cannot open that library or new format 6 backups. Keep your earlier `.moye` backup separately. Uninstalling does not undo the migration.

## Drawing and editing

- Choose **Shapes** (`S`) to draw lines, arrows, rectangles, ellipses and triangles. Press the tool again to choose a shape or use a ruler or protractor. The resulting strokes are editable ink. The guides stay out of your saved pages and PDF exports.
- Draw and hold a closed outline to tidy it into a shape. In **Pen Settings**, you can also enable scribble to erase and circle then tap to select. Both gestures are off by default. Keep favorite colors alongside your recent colors.
- Rotate and group ink, text and images together. Drag images onto a page, crop them without changing the originals, or lock them in place.
- Adjust paper color and guide spacing. Choose A4, A5, B5 or US Letter in either orientation for new or blank pages. Rotate an ordinary page with its contents in one undoable step. PDF and practice pages keep their orientation.

## Tablet workspace

- Dock the floating toolbar on any edge in Paper only or full screen. On supported devices, Penroam can switch to full screen when you fold away or detach the keyboard.
- Pinch to zoom, double-tap to fit the page width, or tap with two fingers to undo and three to redo. You can disable undo and redo taps in **Workspace settings**.

## Installation and compatibility

Download `Penroam-1.6.3-Setup-win-x64.exe` and its companion `.sha256` file. The unsigned installer includes the .NET runtime and installs for the current Windows 11 x64 account. Penroam 1.2.0 and later can also use the built-in updater. For 1.1.0 and earlier, install manually.

Penroam 1.6.3 reads backup formats 1–6 and writes format 6. Restoring a backup creates separate notebook copies. The default library remains in `%LOCALAPPDATA%\Moye`.

The [Windows workflow](https://github.com/yikeugene/Penroam/actions/workflows/windows.yml) checks automated tests, English and Traditional Chinese layouts, packaged SQLite storage and the installer lifecycle. Physical pen pressure, palm rejection, touch gestures and convertible posture still need testing on hardware.
