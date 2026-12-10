# Penroam offscreen WPF layout preview

Run from the repository root on Windows:

```powershell
./scripts/preview-ui.ps1
```

This tool uses the existing .NET SDK and package cache in `.tools` to build a separate STA console renderer. It creates the real `MainWindow`, detaches its `Content`, and renders it with the application's `App.xaml` resources, an in-memory notebook fixture, and `PageEditor` through `Measure`, `Arrange`, and `RenderTargetBitmap`.

The default command renders offscreen. It checks that the content has no `PresentationSource` and the main window's native handle remains zero. All notebook pages, sections and note contents are synthetic test data.

Startup is initialized through the real view model and must leave the library visible without opening a notebook. The renderer captures a four-notebook library with several categories and a long title, a first-run empty library, and a search with no results, then explicitly opens the fixture through `OpenAsync` to capture the editor at Fit Page and Fit Width. A library that exceeds the available height is also captured after scrolling to its last notebook. Separate detached previews show the reusable paper picker with Ruled selected and the real New Notebook dialog content. The dialog is constructed without an owner and never shown.

Output files in `artifacts/`:

- `ui-preview-1400.png`: 1400 × 960 DIP.
- `ui-preview-1024.png`: 1024 × 700 DIP.
- `ui-preview-fit-width-{1400,1024}.png`: the editor with paper fitted to the workspace width.
- `ui-preview-two-pages-{1400,1024}.png` and `ui-preview-two-pages-fit-width-{1400,1024}.png`: two editable page hosts with shared production spread-fit geometry, fixed gutters and independent page coordinates.
- `ui-preview-folder-import-{partial,no-files,failed,complete}-{760,620}.png`: folder-import summaries, including explicit partial acceptance and long file names.
- `ui-preview-typing-{1400,1024}.png`: Type mode with the contextual font, size, style, alignment and list toolbar.
- `ui-preview-typing-empty.png` and `ui-preview-typing-overflow.png`: the first text box on an empty page and the warning for text exceeding a page.
- `ui-preview-text-formatting-no-selection-{1400,1024}.png`: explicit text formatting with a selection hint and disabled format/continuation actions, without creating text.
- `ui-preview-library-{1400,1024}.png`: notebook selection home.
- `ui-preview-library-bottom-{1400,1024}.png`: the last notebook when the library needs vertical scrolling (generated only for overflowing layouts).
- `ui-preview-library-empty-{1400,1024}.png`: empty library with a create action.
- `ui-preview-library-search-{1400,1024}.png`: search with no matching notebook.
- `ui-preview-library-empty-search-{1400,1024}.png`: a search in a library with no notebooks, retaining the Clear Search recovery action.
- `ui-preview-paper-templates.png`: the seven visual paper choices, 454 × 374 DIP.
- `ui-preview-focus-{1400,1024}.png`: focus chrome with All tools and the paper viewport reclaiming the header, tools and footer space.
- `ui-preview-focus-guard-{left,right}[-reference]-{1400,1024}.png`: both tool-docking sides with writing guards, with and without a synthetic read-only reference.
- `ui-preview-paper-only-{en,zh-TW}-{left,right}-{collapsed,expanded}-{1400,1024}.png`: windowed paper-only mode with the floating circle and its expanded tools, in both interface languages and on both docking sides.
- `ui-preview-presets.png`: the actual preset manager content, 744 × 620 DIP. A round-trip check preserves a minimum-width pen and 65% opacity.
- `ui-preview-new-notebook.png`: actual dialog content at 544 DIP wide, measured to its desired height within the desktop work area.
- `ui-preview-eraser-settings.png`: the actual Eraser Settings popup content at 330 DIP wide, with Pixel Eraser and Stroke Eraser explanations.
- `ui-preview-pen-settings.png` and `ui-preview-pen-settings-bottom.png`: actual, vertically scrollable Pen Settings content at 350 DIP wide, including advanced Manage pens and Draw and Hold. Thin, broad and highlighter variants check the live stroke sample.
- `ui-preview-document-import-{1400,1024}.png`: document conversion progress with an enabled Cancel Import button above the busy overlay.
- `ui-preview-layout.md` and `ui-preview-layout.json`: control bounds, 44 DIP checks, overlaps, and controls outside the content area.
- `ui-preview-workspace-settings[-bottom]-{600,420}.png`: workspace and automatic-backup settings, including named focus destinations.
- `ui-preview-workspace-commands[-bottom,-category,-filtered,-empty,-reset,-disabled,-help]-{690,420}.png`: the complete production All tools catalog at 690 × 640 and 420 × 400 DIP, category/search/empty/reset states, text-selection requirements and instruction-only help.
- `ui-preview-workspace-commands-home[-bottom,-disabled]-{690,420}.png`: the same catalog on home, including disabled editor actions rather than a reduced list.
- `workspace-preview-report.json`: dialog geometry, safe catalog metadata snapshots and every vertically reachable command ID for both contexts and sizes.

## Bilingual detached coverage

The normal detached run first checks English (`en`) and Traditional Chinese (`zh-TW`) in the same real `MainWindow` fixture. To build and run only this pass without invoking a PowerShell script, use these commands from the repository root (no execution-policy change is needed):

```powershell
.\.tools\dotnet\dotnet.exe build .\tools\Moye.UiPreview\Moye.UiPreview.csproj --configuration Release
.\.tools\dotnet\dotnet.exe .\tools\Moye.UiPreview\bin\Release\net10.0-windows10.0.26100.0\Moye.UiPreview.dll . --bilingual-only
```

Omit `--bilingual-only` for the complete detached runner. Use an installed .NET 10 `dotnet` instead if the local SDK is unavailable. Initial restore still requires the appropriate packages; `--no-restore` is only appropriate after a successful restore.

The bilingual pass produces `ui-preview-bilingual-{en,zh-TW}-{scene}-{1024,1400}.png` at 1024 × 700 and 1400 × 960 DIP, plus `ui-preview-bilingual-report.json`. Its scenes cover:

- Populated home, empty home, no-result search, and search in an empty library (`library-recovery`, `library-empty-recovery`, `library-search-recovery`, `library-empty-search-recovery`). All include a visible synthetic recovery alert, so the language selector is checked alongside the extra header action in every home state.
- The actual editor with a realized synthetic page (`editor`).
- Actual `NotebookDialog` content at both the top and bottom of its scroll area (`notebook-dialog`, `notebook-dialog-bottom`), including all seven paper choices and the create/cancel actions.
- Actual `UpdateNotification` available, downloading, ready, and error states (`update-available`, `update-downloading`, `update-ready`, `update-error`), switching each existing card in both directions and retaining scrollable release notes.

Selection is made through the real `HomeLanguageSelector` items and `HomeLanguageChanged` handler, not by replacing labels in the preview. A real `WorkspacePreferencesStore` is read before being passed to the preloaded window constructor; the preview sets only the workspace-readiness gate normally established during `Loaded`. It verifies each persisted selection by reopening that isolated store under `artifacts/bilingual-preview-settings/`. The normal application `Loaded` lifecycle, recovery scanning, scheduled backups, and update checks are not run. No real user preferences or notebooks are accessed.

Structural checks use control names/automation IDs, while localized label assertions use resource keys. Existing button 44-DIP, bounds, scrolling, and overlap checks are retained; additional measurements require the language selector and notebook fields to be visible, keyboard tab stops, labeled, at least 44 DIP, and nonoverlapping. Notebook text, titles, category, search queries, and release-note data remain unchanged. The root layout language intentionally stays `en-US`; the interface locale is restored to English in `finally` before the existing English-only scenes run.

This pass verifies detached layout, binding updates, and the language selection/save handler only. It does not validate live keyboard focus, native combo-box popups, clipboard, IME composition, pen pressure, touch, palm rejection, or desktop DPI behavior.

## Bilingual desktop check

After building the preview project, run this command from the repository root in an unlocked Windows desktop session.

```powershell
.\.tools\dotnet\dotnet.exe .\tools\Moye.UiPreview\bin\Release\net10.0-windows10.0.26100.0\Moye.UiPreview.dll . --bilingual-desktop-check
```

The check opens Penroam with a fresh library under `artifacts/bilingual-desktop/`. It switches the home screen to Traditional Chinese, checks keyboard focus on the language selector, enters a mixed English and Chinese title in the New Notebook dialog, and cancels. It then restarts Penroam with the same library to verify the saved language and switches back to English. Each run writes its screenshots and `checks.json` to its own directory. A failed check returns a nonzero exit code.

## Reading the layout results

These images support internal layout review; they do not validate live UI interaction. Touch, pen input, Windows scaling, the system title bar, popup menus, and keyboard focus require separate verification. Images are rendered at 96 DPI, and their dimensions describe the content area without operating-system window borders. Button checks use declared `Visibility` and ancestor visibility because `IsVisible` does not describe layout in an offscreen tree without a presentation source.

Each scene must contain its expected controls. Home requires New Notebook, Import Folder, Workspace, Backup & recovery, Restore backup, Check for updates and All tools, plus Notebook actions on populated cards. The editor requires every writing tool, labelled Pen settings, Undo/Redo, fit/zoom/focus controls, Section actions, Page actions, Manage pages, Two pages, Reference, Export and All tools. The header is a single row: the Menu button must remain visible, labelled, at least 44 DIP and pointer-reachable at both 1400 × 960 and 1024 × 700 DIP, and it must hold the nine category menus in order, each with its labelled "actions" name. Icon-only header, sidebar and status-bar buttons are found by their accessible names and must also carry a tooltip. Focus requires its writing tools, All tools, Add Page, Undo/Redo and Exit Focus; guard scenes check both docking sides, settings-popup placement and an actual read-only ReferencePane. The full-height writing viewport and reference content must stay clear of the floating tools. Section navigation must retain at least 100 DIP for thumbnails.

Focus and paper-only scenes also require direct Two pages, Fit page/spread, Fit width, Reference, Manage pages and full-screen controls. Paper-only scenes call the real mode and circle handlers, verify the window style/state remain unchanged, and check that navigation/reference panes restore on exit. Both languages, docking sides and supported sizes must keep the circle and every expanded action labelled, keyboard reachable, at least 44 DIP and pointer-reachable without overlap. Collapsed scenes reclaim the full content height; expanded tools stay outside the writing viewport. These checks do not create a native popup or validate live keyboard routing.

The paper picker requires seven radio choices with exactly one selected; the eraser popup requires both eraser mode buttons; the scrollable pen popup requires its color controls at the top and Draw and Hold/advanced Manage pens at the bottom. Required actions must be visible without horizontal scrolling. Touch-target checks include template radio cards, checkboxes, buttons, comboboxes and the Menu button, excluding native scrollbar parts. The process exits unsuccessfully when required controls are missing or measured targets are too small, overlapping, or outside the rendered area.

Library checks distinguish the first-run Create a Notebook action from the no-results Clear Search action, verify the current count and explanation are displayed, and require the visible create/search/recovery controls to be keyboard tab stops with readable labels and 44 DIP targets. Both clear-search buttons are invoked through their real routed click handlers; all four notebook summaries must return. Title and category matching are checked without case sensitivity. These detached checks verify command behavior and declared keyboard accessibility, not actual native focus or key routing.

Each Notebook actions menu is assigned its real placement target without opening it; the menu and all four Open/Pin/Cover/Delete entries must receive the matching notebook summary. Neither action is invoked. The four cover backgrounds must resolve to four distinct colors through the actual item templates. Searching an empty library must still offer Clear Search; clearing it must restore the first-run create action without adding a notebook.

The import scene also hit-tests the rendered center of Cancel Import and checks that the enabled button is above any blocking overlay. This is a detached visual-tree check; it does not start or cancel an actual document conversion.

Settings previews detach the real `Popup.Child` while `IsOpen` remains false, inherit the main-window typography, and use the content's natural height within its scroll limits. Pen settings have top/bottom scenes so Draw and Hold and advanced Manage pens remain reachable. They render content without creating a native popup or invoking click/keyboard handlers. The Pixel Eraser highlight represents the application's initial remembered mode because the main window's Loaded handler is intentionally not dispatched.

Typing previews call the real window commands against a registered synthetic page editor. They verify that Type resumes text without duplicates, formatting updates the model, new boxes copy style without note content, and overflow raises a warning. Opening Text formatting with no selection must explain the missing context without creating a text item; Pens closes it without editing content. Text color retains an explicit label, and Continue text stays visible but disabled until the selected text overflows. The font, size and alignment pickers must also be at least 44 DIP. These command checks do not exercise native focus, input-method composition or keyboard routing.

Fit Width validation measures every realized page host and editor in the selected spread in viewport coordinates: their horizontal edges must align, the combined paper bounds must leave outer gutters between 0 and 60 DIP, and the spread must cover at least 85% of the viewport width. Two-page rows additionally require a fixed 24-DIP inner gutter and top-aligned pages. Fit calculations use the same geometry helper as the application; rendered bounds remain the assertions. The dialog preview checks its real template choices and Create Notebook action using the same button layout rules. Home scenes require Import Folder in populated, empty and search states; folder-summary scenes require explicit acceptance when some files failed. These checks do not open a folder picker, perform Explorer drag/drop or run Office conversion.

All tools previews obtain `MainWindow.CreateFeatureCommands()` from the same synthetic shell, with `_ready` temporarily set to represent an initialized library and an actual synthetic editor registered for the editor context. They snapshot names, IDs, parent relationships, locations, shortcuts, keywords, checked state and availability, then replace every executable callback and dynamic getter. They never invoke production import, export, deletion, backup or update actions. No handcrafted five-command substitute is used. Every parent, child and help topic must remain in the list; each row's title and a 44-DIP target must be reachable through vertical scrolling at both dialog sizes. Longer explanations wrap in their own scroll area. Category browsing, multiword search, no matches, Reset, instruction-only help and disabled-context explanations use the real dialog controls without depending on its private row class. This does not verify native keyboard routing, IME, popup opening, focus restoration or command dispatch after a modal window closes.

For separate live desktop checks, run the built preview executable with the repository root followed by `--interactive`; append `--compact` to start at the application's 1024 × 700 minimum window size. This opens the real application shell with a disposable in-memory notebook repository; it does not access SQLite or the user's notebook library, and its update service is disabled. Writing and workspace preferences stay under `artifacts/interactive-preview/`. Use only synthetic input/output files and do not restore or overwrite real notebooks during verification. Check the Menu button and its nine category menus, All tools category/search/reset/disabled states, Tab/Shift+Tab and visible focus, text formatting/color, direct layout/reference/page-management actions, advanced pen settings, and focus mode with guards/reference on both docking sides. These are live checks to perform, not claims established by detached screenshots. Close the synthetic window before rebuilding the preview.

Additional detached scenes cover free typing/Meeting paper, study questions/resume/regions, PDF layout, and appearance/practice/history. Reports are `free-typing-preview.json`, `study-preview-report.json`, `pdf-pagination-preview.json` and `insight-preview-report.json`. Appearance scenes invoke the real asynchronous search on a detached dispatcher tree, including 121 matches loaded in batches of 60, 60 and 1 in English and Traditional Chinese. They check the displayed counts, final selection, and the Load more button at normal and compact sizes. They do not validate native keyboard focus or desktop interaction.

For a live, memory-only appearance-search check, run the built preview executable with the repository root and `--visual-search-interactive`; add `--compact` for 480 × 540 DIP and `--zh-TW` for Traditional Chinese. Its 121 synthetic pages include 81 red and 40 blue matches. Check Load more through the final result, Tab/Shift+Tab, Enter to open, color filtering, and closing during loading. Confirming a result closes this isolated dialog; it cannot read or write a notebook database or launch an updater.

PDF export selection scenes use the real dialog with 120 synthetic pages in English and Traditional Chinese. `ui-preview-pdf-export-{en,zh-TW}-{section,all,filtered,empty,invalid,reset}-{856,616}.png` and `pdf-export-selection-preview.json` cover section/current-page filtering, combined title/range/bookmark filters, selection limited to visible results, empty/invalid states, reset, and unchanged source pages. Every filter and action is checked for an accessible label, keyboard tab stop, 44-DIP target, bounds and overlaps at 856 × 680 and 616 × 520 DIP. Run the built preview executable with the repository root and `--pdf-export-only` for this detached pass alone.

For a live, memory-only export-dialog check, use `--pdf-export-interactive`; add `--compact` for its minimum window size and `--zh-TW` for Traditional Chinese. The dialog uses the same synthetic notebook and cannot write a PDF or access any notebook database. Confirming the page choice simply closes the fixture. This separate live mode supports checking search typing, native section popups, Tab/Shift+Tab, visible focus, scrolling and filtered selection; detached results do not establish those behaviors.
The in-app updater adds seven notification states at both supported sizes: available, downloading, ready, preparing, error, current and checking. Files are `ui-preview-update-{state}-{1024,1400}.png` and `update-preview-report.json`. These verify button bounds, scrolling release notes, action routing and accessibility declarations. `update-integration-report.json` records five additional checks against the real MainWindow with fake update services: startup offers, offline/manual errors, dismissal, payload invalidation and shared in-flight checks. They do not open native windows, contact GitHub or execute an installer. Actual Setup replacement/relaunch still requires a disposable Windows installation acceptance run.
