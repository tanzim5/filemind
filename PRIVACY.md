# File Mind privacy policy

Last updated: 31 December 2026

**Search runs on this PC.** File Mind has no account, advertising, usage analytics or automatic crash reporting. The Windows app talks to its search engine over the local loopback interface. File Mind does not send library files, filenames or search queries to its developer.

## What gets saved locally

**Library and cache.** Local search requires a catalogue. It can include paths, metadata, thumbnails, vectors, text extracted from documents and images, tags, transcripts and previews. Settings, pins and a startup snapshot are stored locally. Treat these as private files. A drive catalogue stores its data on the chosen drive. Earlier entries on this PC are not erased.

**Activity.** In Windows 0.99.3, remembering new searches, file openings and folder visits is off by default. Enable it in Settings > Search & voice. Reading Windows recent files is a separate choice. Existing settings and history can remain. Clear history in the search menu to remove the recent lists and folder counts. Pinned items, catalogue timestamps, backups and Windows history can remain.

**Recovery and logs.** Daily and manual catalogue snapshots retain the latest three copies and can include older records. Local error logs may contain paths or technical details. Diagnostics export contains app and Windows build numbers, display scale and memory totals. Review anything you share in a public issue.

**Your originals.** File operations such as rename, move and delete change files on disk. Writing tags to JPEG and PNG files is optional and makes the tags visible to recipients. Clipboard, cloud-synced folders, network drives and apps you open have their own privacy settings.

## When a network connection is used

**Setup and repair.** Initial setup downloads model files from huggingface.co and a runtime from download.pytorch.org. Switching engines may download more files. TinyASR is bundled. With your approval, repair downloads missing or damaged voice data from GitHub and checks the files. Providers can see your IP address, request time and requested packages.

**Updates.** Check now contacts GitHub. Automatic checks at startup and every six hours are optional in Settings > Updates. New Windows installs leave these checks off. Upgrades keep saved preferences. Microsoft Store builds use Store updates.

**Voice.** TinyASR processes speech locally. Optional Windows speech may send audio to Microsoft. A transcript used as a search can appear in local history if enabled.

**Contact** Open an issue at https://github.com/tanzim5/filemind/issues without attaching personal files or unredacted logs.
