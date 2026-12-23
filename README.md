# Video Renamer

Renames MP4 and MKV files with official TMDb titles, embeds poster art, and converts MKV to MP4 without
re-encoding the video. **MP4 files are never run through ffmpeg**: they are only renamed and get the poster and title
written into their metadata. ffmpeg and ffprobe are bundled, so there's nothing else to install.

**[Download the latest installer](https://github.com/scottbrock99/video-renamer/releases/latest)** (Windows 10 or 11, 64-bit).
You also need a free TMDb API key for titles and posters; the app asks for it the first time.

![Video Renamer](screenshots/start.png)

## Using it
1. **Add videos**: *Add folder* (subfolders included), *Add files*, drag them onto the window, or right-click a folder
   or video › *Send to* › *Video Renamer*. Each file is analysed straight away (four at a time).
2. Check the list. Each row shows the poster, the new name and a status:
   - **Matched** (green): ready to go.
   - **Check the match** (amber): several shows or movies share the title (for example *The Office* US and UK), or the
     best result isn't an exact match. Select the row and choose **Change match…** to pick the right one; for TV you can
     apply it to every episode of that show in the list.
   - **Problem** (red): the file can't be converted (for example, video that MP4 can't hold without re-encoding),
     or two files would get the same name, or a file with that name already exists.
   Untick a row to leave it out, press Delete to remove it, or edit its name in the details pane (Enter to apply).
   The details pane also lists every track and what will happen to it.
3. **Convert** (or **Rename**, when the list holds only MP4s). Progress shows per file and overall. **Cancel** (or Esc) stops ffmpeg and deletes the half-written file.
   Unchecked amber matches are confirmed with you first.
4. Changed your mind? **Undo last batch** restores the originals from the Recycle Bin to where they were, then sends the
   new files to the Recycle Bin and removes folders the batch created. If an original is no longer in the Recycle Bin
   (it was emptied), its converted file is left in place, because it's now the only copy.

## Settings
- **TMDb key**: a free v3 API key or v4 API Read Access Token (themoviedb.org › Settings › API). *Check key* tests it.
  It's stored encrypted for your Windows account; a 1.x key is encrypted automatically on first start.
- **Where files are saved**: next to each video, or in one output folder.
- **Folders**: everything together, or library folders for Plex, Jellyfin and Emby:
  `Show (Year)\Season 01\Show S01E03.mp4` and `Movie (Year)\Movie (Year).mp4`. Without an output folder, the
  library is built inside the folder you added.
- **Keep the original files**: when off, an original goes to the **Recycle Bin**, and only after its new file is safely in place.
  Originals on network drives and flash drives are always kept, because those drives have no Recycle Bin (Windows would
  delete them permanently). If a file is too big for the Recycle Bin, Windows asks before deleting it permanently;
  answer No to keep it.
- **Naming patterns**: `{n}` name, `{y}` year, `{s00e00}`, `{s}` season, `{e}` episode, `{t}` episode title.
  Defaults are the 1.x names: `{n} {s00e00}` and `{n} ({y})`.

## Updates
Each time it starts, the app asks GitHub for the newest release number. If yours is older, an *Update available* button appears
at the top; it leads to the download page in your browser. Nothing is downloaded or installed by itself, and nothing about you
or your files is sent. Check any time with ⋯ menu › *Check for updates*, or turn the start-up check off in *About*.

## MP4 files: rename and poster only
An MP4 keeps every track exactly as it is; ffmpeg isn't used. Video Renamer:
- **renames** it (an instant move when it stays on the same drive and *Keep the original files* is off; a copy when
  originals are kept or the destination is on another drive, with the original then handled as below), and
- **writes the TMDb poster and the title** into its metadata. Only the file's small index (the `moov` box) changes:
  a new index is added at the end of the file and the old one is marked as free space, so the audio and video data
  is never moved or rewritten and the file stays playable at every step. Any existing cover art is replaced; other
  tags, chapters and subtitles are kept.

If the poster can't be added (for example a fragmented MP4 from a screen recorder), the file is still renamed and the
status says why. *Undo last batch* gives a renamed MP4 its old name and folder back (the poster stays in it).

## What happens to each track (MKV files)
| Track | Result |
|---|---|
| Video (H.264, HEVC, AV1, VP9, MPEG-2/4) | Copied, never re-encoded. HEVC is tagged `hvc1` so Apple devices and TVs play it. |
| Other video (VC-1, WMV…) | Not converted: the file is flagged before you start. |
| Audio AAC, MP3, AC-3, E-AC-3, FLAC, Opus, ALAC | Copied. |
| Audio DTS, TrueHD, PCM, Vorbis… | That track alone is converted to AAC (192k stereo, 384k 5.1, 512k 7.1). |
| Text subtitles (SRT, ASS, WebVTT) | Kept. |
| Image subtitles (PGS, VobSub) | Dropped (MP4 can't hold them). Text subtitles in the same file are still kept. |
| Chapters, metadata | Kept; the title is set to the new name. |
| Fonts, old cover art | Dropped; the TMDb poster is embedded as cover art. |

If the planned remux fails, it retries with all audio as AAC, then without subtitles, then without the poster.

## Files
- Settings: `%LOCALAPPDATA%\VideoRenamer\settings.json`; undo record: `last-batch.json` in the same folder
- Logs: `%LOCALAPPDATA%\VideoRenamer\logs` (one file per day, kept 30 days). ⋯ menu › *Log folder*.
- ffmpeg / ffprobe: `{install folder}\ffmpeg\`

## Source layout
| File | Purpose |
|---|---|
| App.xaml(.cs) | Start-up, single instance (a second launch hands its files to the open window), error logging, theme |
| MainWindow.xaml(.cs) | File list, details pane, banner, progress, convert / cancel / undo |
| SettingsWindow / MatchWindow | Settings; choosing a different TMDb match |
| DialogWindow | Questions and messages in the app's own style (used instead of Windows message boxes) |
| AboutWindow, Core/UpdateChecker.cs | About box; compares this version with the newest GitHub release |
| Theme/DaisyTheme.cs | Light and dark colors, named after daisyUI's theme variables; follows Windows; title bar color |
| Theme/Daisy.xaml | daisyUI's components (btn, card, badge, alert, input, toggle, menu…) recreated as WPF styles |
| Core/Batch.cs | File model, analysis (parallel), naming and folders, duplicate checks, safe conversion order |
| Core/MediaProbe.cs | ffprobe reading and the per-track plan |
| Core/Ffmpeg.cs | Cancellable remux with progress and fallbacks (MKV only) |
| Core/Mp4Tagger.cs | Writes poster art and title into an MP4 without ffmpeg and without touching its audio/video |
| Core/TmdbClient.cs | Key check, cached search/season/poster, match confidence |
| Core/Naming.cs | File-name parsing, naming patterns, library folders |
| Core/UndoJournal.cs, RecycleBin.cs | Undo last batch; Recycle Bin instead of permanent delete |
| Core/AppSettings.cs, AppLog.cs, SingleInstance.cs | Settings (encrypted key), logs, single instance |

## Building
Run `build-installer.cmd`. Requires any .NET 10 SDK and Inno Setup 6.3 or newer. The first build downloads ffmpeg and
ffprobe into `ffmpeg\` (delete that folder to update them). The installer is written to
`installer\output\VideoRenamer-Setup-<version>.exe`. The version number lives only in `VideoRenamer.csproj`.

Update checks read the newest GitHub Release, so publish each version as a release tagged `v` + the version number
(for example `v1.4.0`) with the installer attached.

FFmpeg: the installer includes unmodified ffmpeg and ffprobe programs from the [gyan.dev](https://www.gyan.dev/ffmpeg/builds/)
"essentials" build, licensed under the GPL v3 (license text in the `ffmpeg` folder of the installed app). They run as separate
programs. Source code: [ffmpeg.org](https://ffmpeg.org/download.html) and the build page above.

TMDb attribution: This product uses the TMDB API but is not endorsed or certified by TMDB.

## License
The source code is under the [MIT License](LICENSE). FFmpeg, which the installer includes as separate programs, is under the
GPL v3 (see *Building*).

## History
- **1.4.0** (first version on GitHub)
  - New About box with the version, a *Check for updates* button and a link to the project page.
  - *Check for updates* in the ⋯ menu, plus a check at start-up that can be turned off in About.
- **1.3.0**
  - **New look** modeled on daisyUI, with light and dark themes in the colors of the new app icon (deep purple, magenta,
    amber). daisyUI itself is a web library, so its look is recreated in WPF; nothing new needs to be installed.
  - New app icon and installer images.
  - Questions, About and Keyboard shortcuts open in the app's own style instead of Windows message boxes.
  - Fixed: in *Change match*, *Use this match* stayed greyed out for the result that was already highlighted.
  - How files are matched, renamed and converted is unchanged from 1.2.4.
- **1.2.4**
  - **MP4 files are no longer run through ffmpeg.** They are renamed and get the TMDb poster and title written into
    their metadata; every track is left exactly as it was. Renaming on the same drive is instant (no copy).
  - The button reads *Rename N files* when the list holds only MP4s; the details pane shows MP4 tracks as "kept as is".
  - Undo last batch renames MP4s back to their old names and folders.
- **1.2.3**
  - Converted, restored and removed files now show up in Explorer (and on the Desktop) immediately, without
    pressing F5 or waiting.
- **1.2.2**
  - **Undo last batch restores the originals** from the Recycle Bin automatically, before removing the converted files.
  - Originals on drives without a Recycle Bin (network shares, flash drives) are now always kept, instead of being
    deleted permanently by Windows.
  - Fixed: a file too big for the Recycle Bin could be deleted permanently without asking. Windows now asks first.
- **1.2.1**
  - Files being converted are written to a hidden `.videorenamer-work` folder next to the output and moved into place
    when finished, so half-written `.~vr-….mp4` files (shown as 0 KB by Explorer) no longer appear in your folders.
  - A file whose original is missing (for example after *Undo last batch* sent it to the Recycle Bin) is flagged in red and
    isn't converted, instead of failing four times with "No such file or directory".
- **1.2.0**
  - New interface (WPF, Windows 11 Fluent theme, light/dark): poster rows with include checkboxes, details pane with the
    match, overview, name editor and track list, bottom bar with progress and Cancel, settings window, banners instead
    of pop-ups, recent folders, Send to, single window (a second launch adds its files).
  - **Cancel** stops ffmpeg and removes the temporary file; closing the window mid-batch does the same.
  - **Safer originals**: the new file is moved into place first, never overwriting; originals go to the Recycle Bin.
  - **Undo last batch.**
  - **Match confidence and Change match**: ambiguous titles (The Office US/UK, remakes) are flagged instead of silently
    taking the first result; pick the right one, optionally for the whole show.
  - **API key check**: a missing, wrong or expired key is reported up front. The key is stored encrypted; v4 tokens work.
  - **Much faster analysis**: one search, one season lookup and one poster per show and season (60 episodes: 3 requests,
    not 180), four files analysed at a time.
  - **Per-track handling with ffprobe**: only the audio tracks that need it are converted; text subtitles are kept even
    when a file also has image subtitles; incompatible video is flagged before converting; chapters kept; HEVC tagged hvc1.
  - Episode titles (`{t}`) and editable naming patterns; Plex/Jellyfin/Emby library folders; duplicate-name detection.
  - Installer: per-user install without an administrator prompt; offers to remove an all-users 1.x install.
- **1.1.0**: fixed the spinning cursor after converting; cover art preview; per-file and overall progress; New / Clear;
  ffmpeg runs with stdin closed.
- **1.0.0**: first release: analyze, MKV to MP4 remux, TMDb rename and poster art, bundled ffmpeg, settings, logs, drag-and-drop.
