# Version history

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
