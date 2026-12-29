# Changelog

## 1.1.6.6 - 2026-12-29

- **Open a Markdown file from Windows.** Right-click a `.md` file in File Explorer and choose **Open with → CryptoBook**. Set CryptoBook as the default to open Markdown with a double-click.
- **Turn Markdown into an editable document.** Choose **Open in main editor** on the Markdown toolbar or right-click a `.md` file in CryptoBook’s file explorer. The copy includes unsaved edits. Press Ctrl+S to save it as `.XamlPackage` or a protected `.cbook`. Subsequent edits to the copy and the source stay independent.
- **Insert a file at the cursor.** In the main editor, right-click and choose **Insert from Markdown**. Tables remain editable and formulas appear as images. Ctrl+Z undoes the entire insertion.
- File Explorer now reads local folders without making other windows wait. The local operations journal appends new entries without rewriting the full history.

## 1.1.6.5 - 2026-12-27

- When you save a decrypted copy, File Explorer checks the path again after restoring the original extension. If it matches the encrypted file, you’re prompted for another name.
- Each File Explorer window keeps its own selection, filters and navigation history. If an MTP device disconnects, reconnect it and click **Retry** in each window to reopen the same folder.
- Fixed opening nested ZIP archives and browsing photos and videos on Android devices over MTP.
- File Explorer ignores repeated open requests while a file is opening and cancels pending previews when you close the window.
- Workspace search checks for folder changes before reusing cached results and rechecks if Windows reports a change during the lookup.

Full comparison [v1.1.6.4...v1.1.6.5](https://github.com/RomanovCopy/CryptoBook/compare/v1.1.6.4...v1.1.6.5)

## 1.1.6.4 - 2026-12-23

- When a device supports safe replacement, File Explorer verifies the new file by size and SHA-256 before switching copies. Unsupported replacements are blocked.
- Android folder scans reuse metadata. File Explorer respects case differences on case-sensitive storage and handles large selections faster.
- Workspace search uses less memory. Opening a folder in an archive and checking its size reuse an index.
- The AI assistant groups incoming text into short updates and displays the last fragment even if you stop generation.

Full comparison: [v1.1.6.3...v1.1.6.4](https://github.com/RomanovCopy/CryptoBook/compare/v1.1.6.3...v1.1.6.4)

## 1.1.6.3 - 2026-12-15

- The local AI assistant reads the vocabulary once to plan memory use. With context reuse enabled, the first question uses memory already allocated during model warm-up.
- File Explorer now scrolls to the selected archive even when its row loads after you open a large folder.
- When you revisit a folder, File Explorer reuses the parent folders it has already loaded. It refreshes a parent if the requested item is missing.
- Updated `Microsoft.Extensions.AI.Abstractions` to 11.1.0 and `System.Numerics.Tensors` to 11.0.1.

Full comparison: [v1.1.6.2...v1.1.6.3](https://github.com/RomanovCopy/CryptoBook/compare/v1.1.6.2...v1.1.6.3)

## 1.1.6.2 - 2026-12-12

- The local AI chat can edit and resend earlier questions, including attachments, or delete a question and all later messages after confirmation.
- File Explorer and the media viewer can delete files from removable drives after confirmation. If the Recycle Bin stops accepting items during an operation, the permanent-deletion prompt applies only to the remaining items.
- File Explorer preserves folder tree rows when mounting or closing archives and scrolls the selected archive's header into view.
- Expanded regression coverage for file deletion and folder navigation, and made WPF test setup more consistent.

Full comparison: [v1.1.6.1...v1.1.6.2](https://github.com/RomanovCopy/CryptoBook/compare/v1.1.6.1...v1.1.6.2)

## 1.1.6.1 - 2026-12-09

- Restored in-app installation of unsigned updates with SHA-256 verification against the manifest from the same GitHub release. Update manually once from 1.1.5.9 or 1.1.6.0.
- File Explorer scrolls the selected archive into view even when its tree item is initially off-screen.
- Archive operations use the 7-Zip exit result if 7-Zip closes its input before reading the password.

Full comparison: [v1.1.6.0...v1.1.6.1](https://github.com/RomanovCopy/CryptoBook/compare/v1.1.6.0...v1.1.6.1)

## 1.1.6.0 - 2026-12-08

- Double-click a photo or video in the media player to enter borderless full screen. Double-click again or press Esc to restore the previous window size and position.
- Autosave retries replacing the recovery snapshot when Windows temporarily blocks access to the file.
- Unexpected exits of the local AI worker are recorded in a diagnostics log with the exit code and execution settings. The log excludes prompts and document contents.
- The FFmpeg provenance documentation identifies the exact Flyleaf-patched source tree used for the bundled libraries.

Full comparison: [v1.1.5.9...v1.1.6.0](https://github.com/RomanovCopy/CryptoBook/compare/v1.1.5.9...v1.1.6.0)

## 1.1.5.9 - 2026-12-05

- File Explorer shows the Windows-registered **Open with** commands for local folders.
- The built-in updater verifies the installer checksum and requires trusted Authenticode signatures with the same publisher key on the installer and the running app.
- Folder content search keeps its index in memory and removes legacy disk indexes.
- In-place encryption protects any previous plaintext backup. Markdown preview restricts local images to the document folder and its subfolders.
- Updated the bundled FFmpeg libraries from Flyleaf 1.0.5.

Full comparison: [v1.1.5.8...v1.1.5.9](https://github.com/RomanovCopy/CryptoBook/compare/v1.1.5.8...v1.1.5.9)

## 1.1.5.8 - 2026-11-30

- Legacy documents containing textual XAML open with supported formatting. Standalone `.xaml` files can be read as text.
- CryptoBook validates the structure and markup of XamlPackage documents before loading them in WPF. It loads embedded images from the package and limits uncompressed data to 256 MiB, including up to 16 MiB of markup.
- The same validation applies to direct opening, decrypted `.cbook` documents, folder content search, and AI chat attachments.

Full comparison: [v1.1.5.7...v1.1.5.8](https://github.com/RomanovCopy/CryptoBook/compare/v1.1.5.7...v1.1.5.8)

## 1.1.5.7 - 2026-11-26

### Added
- Typeset mathematical formulas in Markdown documents and AI replies, including fractions, roots, powers, matrices, bold symbols and labelled arrows; preserve Markdown source and support inserting formulas into rich-text documents.
- Copy the original code from individual AI response code blocks using their copy button.
- Collapse the entire FileExplorer tree, including nested folders and archives, from its header.

### Changed
- Update application dependencies, including Autofac, Flyleaf, Markdig, Material Design, SQLite and WPF behaviors; add CSharpMath 0.5.1 and its component/font notices.
- Synchronize application, manifest, installer, version test and distribution documentation for 1.1.5.7. User confirmed the candidate and authorized GitHub publication on November 26, 2026; preserve the reviewed local installer.

Full comparison: [v1.1.5.6...v1.1.5.7](https://github.com/RomanovCopy/CryptoBook/compare/v1.1.5.6...v1.1.5.7)

## 1.1.5.6 - 2026-11-19

### Added
- Create ZIP/7z, extract ZIP/7z/RAR/RAR5 and test integrity with bundled 7-Zip, passwords, progress and cancellation.
- Browse archives as folders, preview text/images, extract selections and open supported documents.
- Modify local single-volume ZIP/7z and save documents, including protected `.cbook`, back into archives using a working copy, CRC/SHA-256 checks and safe replacement.
- Read nested and multi-volume archives; transfer files between archives and Android/MTP using bounded local staging. Nested, multi-volume and device archives remain read-only.

### Fixed
- Release browsing sessions before confirmed deletion of the source archive or containing folder, including after edits. Independent editor and other-window sessions must still be closed.
- Distinguish archive and device operations in confirmations, errors and progress; update offline help in all four languages.

### Release
- Synchronize application, installer, version tests and distribution documentation for 1.1.5.6. User confirmed the candidate and authorized GitHub publication on November 19, 2026; preserve the reviewed local installer.

Full comparison: [v1.1.5.5...v1.1.5.6](https://github.com/RomanovCopy/CryptoBook/compare/v1.1.5.5...v1.1.5.6)

## 1.1.5.5 - 2026-11-06

### Fixed
- Preserve bookmark names, notes, positions and internal links in XamlPackage and protected documents, snapshots and preview copies; retain compatibility with older packages.
- Center and temporarily highlight bookmark destinations in the editor; navigate and highlight the correct page in paginated preview without changing document formatting or undo history.
- Synchronize bookmark selection between the toolbar and manager; mark name and note edits as unsaved changes.
- Insert bookmarks and internal links with their own text and keep subsequent typing outside their anchors. Delete bookmark content and all its links as one undoable operation.
- Let WPF handle Windows/IME word suggestions with their original replacement range.
- Update related help in all four languages.

### Release
- Synchronize version 1.1.5.5 and distribution documentation. User confirmed the candidate and authorized publication on November 6, 2026; preserve the reviewed local installer.

Full comparison: [v1.1.5.4...v1.1.5.5](https://github.com/RomanovCopy/CryptoBook/compare/v1.1.5.4...v1.1.5.5)

## 1.1.5.4 - 2026-11-05

### Added
- Media-player image editor: resize, optional aspect-ratio preservation, brightness, contrast, saturation, preview and save a copy.
- Recursive protected copies of local folders, including hidden files and empty directories; skip links and junctions.

### Fixed
- Check Recycle Bin capacity per volume before deleting a local selection and request explicit confirmation for permanent deletion when required.
- Improve cancellation, progress and folder refresh after file operations.
- Correct media-player dialog ownership and prevent duplicate file-manager windows.
- Update related offline help in all four languages.

### Release
- Synchronize version 1.1.5.4 and distribution documentation. User authorized publication on November 5, 2026; preserve the reviewed local installer.

Full comparison: [v1.1.5.3...v1.1.5.4](https://github.com/RomanovCopy/CryptoBook/compare/v1.1.5.3...v1.1.5.4)

## 1.1.5.3 - 2026-11-02

### Added
- Offline help with 76 topics in four languages, illustrated guides, search, history and enlarged images; F1 and Help menu integration.
- Explicit File menu recovery of crash copies and snapshots retained after encryption-key reset.

### Changed
- Local deletion in the file manager and media player uses the Windows Recycle Bin; recovery-journal availability tracks the current folder.
- Remove automatic recovery notices at startup and after key reset.

### Fixed
- Help translations, illustration captions and keyboard handling in the enlarged-image viewer.

### Release
- Synchronize application, manifest, installer, version test and distribution documentation for 1.1.5.3. User verified the installer and approved GitHub publication on November 2, 2026.

Full comparison: [v1.1.5.2...v1.1.5.3](https://github.com/RomanovCopy/CryptoBook/compare/v1.1.5.2...v1.1.5.3)


## 1.1.5.2 - 2026-10-28

### Added
- Batch rename local files with name/extension masks, counters, date/time, search and replace, regular expressions and case conversion.
- Conflict preview, cancellation with name recovery, undo, name swaps and case-only renames; update active, pinned and recent document paths.

### Fixed
- Refresh connected drives and Android/MTP roots, handle disconnected locations and reject stale file listings.

### Release
- Synchronize application, manifest, installer, version test and distribution documentation for 1.1.5.2.

Full comparison: [v1.1.5.1...v1.1.5.2](https://github.com/RomanovCopy/CryptoBook/compare/v1.1.5.1...v1.1.5.2)

## 1.1.5.1 - 2026-10-27

### Added

- Six bundled AI conversation templates, a selector in the assistant panel and template creation, renaming, editing and deletion in AI settings. Existing per-model system instructions migrate automatically.
- Text attachments with any extension or no extension, plus explicitly limited 256-byte HEX previews for unknown binary files.

### Fixed

- Localize built-in conversation template names when the interface language changes, preserving renamed presets and custom names.
- Keep the selected template name visible after creating, editing or deleting templates in AI settings.
- Stop AI generation cooperatively, preserve received answer fragments and reuse a responsive loaded worker. Drain cancellation acknowledgements and identify requests so late cancellation and fragments cannot affect the next request; stop an unresponsive worker after a timeout.
- Reset native conversation context on chat clearing and account for changed system instructions without clearing the conversation or unloading model weights.

### Changed

- Synchronize application, manifest, installer, version test and distribution documentation for 1.1.5.1.

Full comparison: [v1.1.5.0...v1.1.5.1](https://github.com/RomanovCopy/CryptoBook/compare/v1.1.5.0...v1.1.5.1)

## 1.1.5.0 - 2026-10-26

### Added

- Optional per-model reuse of native text inference context and matching token prefixes in the isolated AI worker, with full evaluation when native rollback is unavailable. Cache stays in memory and resets on chat clearing, cancellation, errors, model changes and unloading; image requests reset the text cache.
- Optional asynchronous model loading when opening the assistant panel, with cancellation and a persistent loading/loaded/unloaded status, including detection of unexpected worker exit.

### Fixed

- Apply paragraph formatting consistently to selected, nested and empty paragraphs, including Select All and selection boundaries; preserve selection and group undo/redo.
- Preserve image position and formatted text when moving or removing nested images, with undo/redo support.
- Preserve temporary directories owned by live or inaccessible processes during orphan cleanup; avoid access-denied failures when inspecting another process.

### Changed

- Split assistant panel resizing, animation, scrolling and file drop handling into WPF behaviors; move attachment picking and clipboard operations behind injected services.
- Synchronize application, manifest, installer, version test and distribution documentation for 1.1.5.0.

Full comparison: [v1.1.4.9...v1.1.5.0](https://github.com/RomanovCopy/CryptoBook/compare/v1.1.4.9...v1.1.5.0)

## 1.1.4.9 - 2026-10-23

### Fixed

- Restore AI model inspection with performance permission enabled: do not send a zero CPU rate to Windows for an ordinary protected operation. Apply resource limits only to a measured acceleration profile and fall back to ordinary generation when acceleration controls are unavailable.
- Wait for AI process exit and memory-budget recovery between benchmark trials; include the loaded worker's existing commit when limiting additional allocations on subsequent requests.

### Added

- Optional per-model AI performance testing with explicit consent, separate prompt/generation measurements, saved profiles and an AC-only option. Increased load is applied only after a measured gain of at least 5%.
- Resource limits and memory-pressure monitoring for the isolated AI process; only AI is stopped when resources are insufficient. Other programs and the system power plan are left under the user's control. Changing resource permission preserves the conversation and draft.
- Per-model Balanced, Power saving and Optimal (measured) performance modes, with migration of existing performance permissions.
- Separate font and text color settings for AI code blocks.

### Changed

- Reorganize the AI assistant panel and move its toggle to the bottom of the window.
- Preserve the conversation and draft when changing performance modes; fall back to balanced settings on battery when AC-only acceleration is selected.
- Synchronize application, manifest, installer, documentation, notices and version tests for 1.1.4.9.

Full comparison: [v1.1.4.8...v1.1.4.9](https://github.com/RomanovCopy/CryptoBook/compare/v1.1.4.8...v1.1.4.9)

## 1.1.4.8 - 2026-10-22

### Added

- Editable formatted AI insertion into rich-text documents, including headings, lists, quotes, code and real WPF tables, with single-step undo; Markdown source insertion remains available in the Markdown editor.
- Table context-menu commands to insert/delete rows and columns in rectangular tables without merged cells, with undo/redo and preservation of neighboring content.
- Selection of individual chat questions and answers, select-all/clear controls and a selection count; copy, insert and replace use selected messages in conversation order, excluding reasoning and attachment contents.

### Changed

- Automatically select the latest nonempty AI answer until the user makes a manual selection; preserve manual selections across follow-ups and reset them when clearing the chat or locking the workspace.
- Synchronize application, manifest, installer, documentation, notices and version tests for 1.1.4.8.

Full comparison: [v1.1.4.7...v1.1.4.8](https://github.com/RomanovCopy/CryptoBook/compare/v1.1.4.7...v1.1.4.8)

## 1.1.4.7 - 2026-10-21

### Added

- Literal find in the current rich-text document and Markdown source with Ctrl+F, case matching, all-match highlighting and a current/total result counter.
- Wrapping result navigation with Enter/F3 and Shift+Enter/Shift+F3, and Esc to close search and return focus to the editor.
- Automatic search refresh after query/content changes and a switch from document preview to the corresponding editor when opening search.
- Regression coverage for formatted text, structural boundaries, navigation, focus, scrolling, bindings and event cleanup without modifying content or undo history.

### Changed

- Refresh eight production WPF screenshots, including the document search bar.
- Synchronize application, manifest, installer, documentation, notices and version tests for 1.1.4.7.

Full comparison: [v1.1.4.6...v1.1.4.7](https://github.com/RomanovCopy/CryptoBook/compare/v1.1.4.6...v1.1.4.7)

## 1.1.4.6 - 2026-10-20

### Added

- Saved chat appearance settings: fonts, sizes, separate question/answer colors, message borders and optional Markdown rendering.
- Context usage and available reply budget, actual native token counts during generation and a low-context prompt to start a new chat.
- Per-model repetition protection enabled by default: a mild DRY sampler and a bounded detector for sustained verbatim loops in answers and reasoning.

### Fixed

- Apply an answer to the current document and selection, including selections changed after generation; support undo and repeated insertion.
- Reset chat history, draft, attachments and context measurements together when clearing or starting a new chat.
- Preserve useful output when repetition is detected, excluding the repeated tail from editor actions and future history without retrying or invalidating runtime profiles.

### Changed

- Render streaming Markdown while keeping original text for copying, editor actions, token estimates and model history.
- Synchronize application, installer, documentation, notices and version tests for 1.1.4.6.

Full comparison: [v1.1.4.5...v1.1.4.6](https://github.com/RomanovCopy/CryptoBook/compare/v1.1.4.5...v1.1.4.6)

## 1.1.4.5 - 2026-10-19

### Added

- Isolated AI worker process for model inspection, trial generation and real requests, with cancellation and automatic cleanup when CryptoBook exits.
- Bounded automatic runtime selection with Flash Attention, batch-size, GPU-layer and CPU fallback, plus optional context reduction down to 512 tokens.
- Verified runtime profile cache, Retune action, actual parameter display and timestamped attempt history in the assistant and model settings.
- Reasoning controls for supported Qwen/Gemma models and a separate collapsible analysis block; copying, editor actions and follow-up history use the final answer.

### Fixed

- Recover from native AI worker failures before the first output without closing the main application; preserve partial replies without automatic replay.
- Restore Send-button availability when a protected workspace has a pending recovery snapshot, and commit pending settings input before model validation.

### Changed

- Synchronize application, installer, documentation, notices and version tests for 1.1.4.5.

Full comparison: [v1.1.4.4...v1.1.4.5](https://github.com/RomanovCopy/CryptoBook/compare/v1.1.4.4...v1.1.4.5)

## 1.1.4.4 - 2026-10-18

### Added

- Local AI inference inside CryptoBook from a selected GGUF file, without a separate application or server.
- AI settings, per-model parameters and a right-side assistant panel with streamed replies, cancellation, explicit document context and undoable insertion/replacement.
- Automatic RAM/GPU layer placement with CPU fallback on weight-loading failure, themed model settings, and Gemma 4 text-chat support.
- Resizable AI panel with model selection in the model settings window.
- Consistent AI Test/Save validation and reply limits capped to the remaining context, fixing profile validation when the requested reply limit exceeds the context size.
- File attachments for documents and images, whole-document snapshots, file cards and drag-and-drop; local vision inference with automatic matching projector discovery and vision-resource unloading.
- Prevent an empty image reply caused by selecting an end-of-generation token before any answer; show image processing separately and count image tokens in the context budget.
- Manual and idle model unloading, cancellation before unloading, and chat/model cleanup when the protected workspace is locked.

## 1.1.4.3 - 2026-10-18

### Added

- Detailed file properties with content-based type detection, extension mismatch indicators, Windows metadata, permissions, alternate streams and digital signatures.
- SHA-256/SHA-512 calculation with progress and cancellation, plus searchable and copyable property reports.

### Fixed

- Encrypt, decrypt and create protected copies of Android/MTP files using local staging and verified transfers between local and portable storage.
- Export decrypted `.cbook` content to Android/MTP destinations with the original extension and available format conversions.
- Preserve existing destination files through unique names and check that the source is unchanged before deleting it during explicit replacement.

### Changed

- Synchronize application, installer, documentation, notices and version tests for 1.1.4.3.

Full comparison: [v1.1.4.2...v1.1.4.3](https://github.com/RomanovCopy/CryptoBook/compare/v1.1.4.2...v1.1.4.3)

## 1.1.4.2 - 2026-10-13

### Added

- Built-in document templates: notes, project plan, meeting minutes, journal and report.
- Default template selection in Appearance settings and template selection in the new-document dialog.
- Template content adapted to the selected format, page size and orientation.

### Fixed

- Disable the automatic encryption-key reset timer when the idle timeout is set to Never, including after activity or key changes.

### Changed

- Refresh screenshots with seven current WPF views, including template creation and settings.
- Synchronize application, installer, documentation, notices and version tests for 1.1.4.2.

Full comparison: [v1.1.4.1...v1.1.4.2](https://github.com/RomanovCopy/CryptoBook/compare/v1.1.4.1...v1.1.4.2)

## 1.1.4.1 - 2026-10-04

### Fixed

- Correct drive-root normalization so disconnected external drives are removed from File Explorer.
- Refresh local and portable roots before restoring File Explorer navigation, reconciling device changes that occurred while it was closed.
- Keep local folders accessible when an optional portable-device transport is unavailable.
- Serialize device refreshes and handle cancellation when File Explorer closes.

### Changed

- Synchronize application, installer, documentation, notices and update tests for 1.1.4.1.

Full comparison: [v1.1.4.0...v1.1.4.1](https://github.com/RomanovCopy/CryptoBook/compare/v1.1.4.0...v1.1.4.1)
## 1.1.4.0 - 2026-09-24

### Added

- Add a six-slot ink palette to the rich-text editor for applying frequently
  used text colors with one click.
- Let users replace a palette slot through its context menu without applying
  the replacement color to the current text.

### Changed

- Persist customized ink-palette colors in the current Windows user's settings.
- Localize the ink-palette label and usage hint for English, Russian, German
  and Ukrainian interfaces.
- Synchronize application, installer, documentation, notices and update tests
  for 1.1.4.0.

Full comparison: [v1.1.3.8...v1.1.4.0](https://github.com/RomanovCopy/CryptoBook/compare/v1.1.3.8...v1.1.4.0)

## 1.1.3.8 - 2026-09-20

### Added

- Add a File Explorer command that creates protected `.cbook` copies of one or
  more selected files while preserving their original sources.
- Support progress, cancellation and localized summaries for protected-copy
  batches; already protected files are reported as skipped.

### Security

- Write protected copies to temporary files and verify their stored source type
  before publication. Failed verification removes the incomplete copy.
- Preserve every existing destination and resolve conflicts with unique numbered
  `.cbook` names, including concurrent name creation during publication.

### Changed

- When the editor offers protection for an ordinary document, accepting now
  creates a uniquely named `.cbook` copy instead of changing the source target.
- Synchronize application, installer, documentation, notices and issue-report
  metadata for 1.1.3.8.

Full comparison: [v1.1.3.7...v1.1.3.8](https://github.com/RomanovCopy/CryptoBook/compare/v1.1.3.7...v1.1.3.8)

## 1.1.3.7 - 2026-09-17

### Added

- Add a localized Settings option that selects whether CryptoBook opens on the
  start page or directly in the rich-text editor. The preference is stored for
  the current Windows user.

### Fixed

- Open the editor startup screen at the actual 100% page scale instead of
  stretching the page to the initial window width. Ctrl + mouse-wheel zoom
  continues to persist across resize and editor reload.
- Keep taskbar, Start menu, desktop and document-association icons stable across
  upgrades by resolving them from `CryptoBook.exe`; migrate existing pinned
  shortcuts before removing obsolete versioned icon files.

### Changed

- Synchronize application, installer, documentation, notices and issue-report
  metadata for 1.1.3.7.

Full comparison: [v1.1.3.6...v1.1.3.7](https://github.com/RomanovCopy/CryptoBook/compare/v1.1.3.6...v1.1.3.7)

## 1.1.3.6 - 2026-09-15

### Security

- Require 8–128 characters and at least six distinct case-folded characters for new encryption passwords; reject digits-only, common and repeated patterns while keeping existing files readable with their original passwords.
- Protect recovery copies of encrypted documents with password-derived Argon2id/AES-256-GCM. Ordinary-document copies continue to use CurrentUser DPAPI; existing copies are not retroactively re-encrypted.
- Protect the cached password with Windows process-scoped memory protection and clear owned sensitive buffers after use.
- Retain unsaved encrypted work behind the lock screen if snapshot creation or verification fails, with a separate password verifier for unlocking.
- Keep legacy V1 files readable and write V2 encryption; replacing a V1 file no longer creates another V1 backup. Existing backups are preserved.

### Added

- Add Reset key now, key status and a Ctrl+L reminder in Settings, with localized text.

### Changed

- Reset the key without restarting the application and preserve ordinary documents and their unsaved changes.
- Remove the startup recovery prompt and the main-window recovery banner. Existing snapshots are preserved; restoration through the removed banner is no longer offered.
- Update security documentation, synchronize release versions and add EncryptoBook@gmail.com to both main READMEs.

Full comparison: [v1.1.3.5...v1.1.3.6](https://github.com/RomanovCopy/CryptoBook/compare/v1.1.3.5...v1.1.3.6)

## 1.1.3.5 - 2026-09-13

### Added

- Reposition an editable document background with Ctrl + left mouse drag; Esc restores the crop from before the drag.
- Confirm background cropping when saving XamlPackage and protected rich-text documents.
  A successful save embeds only the selected pixels and locks the crop until a new background is chosen.

### Fixed

- Keep background images within the paper, without filling the surrounding workspace or painting translucent images twice.
- Preserve background placement across editor resizing, zooming and scrolling; clamp dragging to prevent empty paper edges.
- Keep the original background editable when saving is cancelled or fails; do not overwrite a newer background selected during a save.
- Hide the editor's adorner layer in reading preview and restore page borders when returning to editing.

### Changed

- Extend WPF coverage for rendered backgrounds, dragging, crop persistence, save failures and preview borders.
- Refresh README screenshots with the current WPF views, an illustrated journal and a page background.
- Synchronize application, installer, documentation and release metadata for 1.1.3.5.

Full comparison: [v1.1.3.4...v1.1.3.5](https://github.com/RomanovCopy/CryptoBook/compare/v1.1.3.4...v1.1.3.5)

## 1.1.3.4 - 2026-09-12

### Added

- Ctrl + mouse wheel zoom in the rich-text editor.
- A **100%** button beside the zoom indicator to reset the actual page scale
  and return horizontal scrolling to the left edge; hidden in reading preview.

### Changed

- Preserve the user's zoom factor relative to fit-to-width when resizing the
  window or reloading the editor view. The displayed percentage follows the
  available width, including after resetting to 100%.
- Keep document page size, font sizes and saved content unchanged while zooming;
  allow horizontal scrolling when the enlarged sheet exceeds the viewport.
- Extend WPF regression coverage for wheel zoom, limits, rendered page borders,
  resize/reload behavior and the reset button.
- Synchronize application, installer, documentation and release metadata for 1.1.3.4.

Full comparison: [v1.1.3.3...v1.1.3.4](https://github.com/RomanovCopy/CryptoBook/compare/v1.1.3.3...v1.1.3.4)

## 1.1.3.3 - 2026-09-09

### Added

- A2, A3 and A4 page-size selection with portrait/landscape orientation in the
  new rich-text document dialog.
- Built-in Markdown syntax help with examples, navigation back to the editor,
  and explanations of supported preview syntax and image/link restrictions.
- An Insert image command in the rich-text editor context menu.

### Changed

- Center the document sheet and automatically scale the editor to the available
  width when resizing the window; show the current zoom in the status bar.
- Preserve document width through XamlPackage/protected rich-text saves and
  document-session switches, and use it when preparing the reading preview.
- Refresh English and Russian READMEs with current application views and
  illustrated demonstration documents.
- Synchronize application, installer and release metadata for 1.1.3.3.

Page size controls the continuous editor's sheet width. It does not introduce
separate editable pages or a dedicated PDF exporter.

Full comparison: [v1.1.3.2...v1.1.3.3](https://github.com/RomanovCopy/CryptoBook/compare/v1.1.3.2...v1.1.3.3)

## 1.1.3.2 - 2026-09-07

### Added

- Added a dedicated Markdown editor with source editing and rendered preview,
  including headings, lists, quotes, tables, code blocks and local images.
- Rich-text and Markdown documents can remain open independently, with navigation
  through the side menu and Back/Forward buttons.

### Changed

- Markdown saves preserve the source text, original encoding, BOM and line endings;
  protected saves also use the Markdown source rather than the rendered preview.
- Recovery and lock snapshots include both open documents and their unsaved changes.
- File commands and unsaved-change prompts target the relevant document; application
  shutdown checks both editors.
- Added Markdig and its BSD-2-Clause license to dependency and licensing records.

### Security

- Markdown HTML remains inert text, remote images are not loaded, and active links
  are restricted to absolute HTTP, HTTPS and mailto URLs.

Full comparison: [v1.1.3.1...v1.1.3.2](https://github.com/RomanovCopy/CryptoBook/compare/v1.1.3.1...v1.1.3.2)

## 1.1.3.1 - 2026-09-06

### Added

- Added document background images with localized choose and remove actions in
  the editor's Paper controls.
- XamlPackage and protected documents now preserve their document background
  color or embedded background image and restore it when reopened.

### Changed

- Document preview refreshes immediately after its background changes, and a
  background change now marks the document as modified so it is not lost.

### Fixed

- The text caret now follows the active foreground color after selection,
  navigation, and continued typing.
- Invalid or unsupported optional background metadata no longer prevents the
  document text from opening.

Full comparison: [v1.1.3.0...v1.1.3.1](https://github.com/RomanovCopy/CryptoBook/compare/v1.1.3.0...v1.1.3.1)

## 1.1.3.0 - 2026-09-04

### Added

- Added complete German localization for the application and installer.
- Added Ukrainian language support to the installer, matching the existing
  application localization.

### Security

- Protected V2 media is now decrypted as an authenticated seekable stream
  instead of a plaintext temporary file. Legacy media uses a zeroing in-memory
  buffer with a 256 MB limit and has no automatic disk fallback.
- The built-in updater now verifies the published SHA-256 checksum and the
  declared Authenticode signing state before launching an installer.

### Fixed

- Restored Left/Right video seeking and Alt+Left/Alt+Right navigation when
  protected media is played from a decrypted stream.
- Prevented end-of-video seek buttons from resetting playback to the beginning,
  and restored the protected file name in the playback bar.
- Android/MTP moves now verify directory contents and each file's size and
  SHA-256 checksum before deleting the source.

Full comparison: [v1.1.2.51...v1.1.3.0](https://github.com/RomanovCopy/CryptoBook/compare/v1.1.2.51...v1.1.3.0)

## 1.1.2.51 - 2026-09-02

### Fixed

- Fixed an in-place upgrade failure where the new .NET 10 single-file
  executable could load `System.Private.CoreLib.dll` and other runtime files
  left by an earlier .NET 8 multi-file installation, then exit before opening
  the main window.
- The installer now removes only known legacy runtime files and directories
  before copying the current single-file application. It deliberately avoids a
  broad deletion of the installation directory.
- Added regression coverage for the legacy-runtime cleanup rules.
- Because affected 1.1.2.5 installations fail before application startup, they
  cannot use the built-in updater. Version 1.1.2.51 must be installed manually
  once over the existing installation; user documents and settings are kept.

Full comparison: [v1.1.2.5...v1.1.2.51](https://github.com/RomanovCopy/CryptoBook/compare/v1.1.2.5...v1.1.2.51)

## 1.1.2.5 - 2026-09-02

### Highlights

- Migrated the application, tests, build scripts, and release workflows from
  .NET 8 to .NET 10. Official self-contained builds now include the pinned
  .NET 10.0.11 runtime.
- Updated the media stack to Flyleaf 3.11.3 and FFmpeg 9. The exact native
  runtime is now kept in a repository-local NuGet package so locked restores
  and release builds use the verified binaries.
- Hardened media startup by checking the complete required FFmpeg DLL set and
  added a release smoke test that builds and validates the Flyleaf WPF control
  template in clean CI environments.
- Updated Autofac, Microsoft.Data.Sqlite, SQLitePCLRaw, Material Design, WPF
  Behaviors, test infrastructure, and their locked dependency graphs.
- Expanded FFmpeg/Flyleaf provenance checks and release evidence, refreshed
  third-party notices, and included the local runtime package and reconstruction
  tooling in the provenance archive.
- Modernized the legacy PBKDF2 implementation without changing its derivation
  parameters, and cleaned up obsolete or ambiguous framework references after
  the platform migration.

Full comparison: [v1.1.2.4...v1.1.2.5](https://github.com/RomanovCopy/CryptoBook/compare/v1.1.2.4...v1.1.2.5)

Older releases are available on the
[GitHub Releases page](https://github.com/RomanovCopy/CryptoBook/releases).
