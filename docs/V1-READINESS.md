# Windows 1.0 release decision

**Hold public distribution.** The candidate is suitable for a supervised test on copies of real projects. File Mind is strongest as a local search and review companion for individual creators. Teams that need an authoritative asset catalogue also need proven recovery, predictable relinking, interoperable metadata and a documented support process.

## Current Windows checks

The source build and earlier installer are different builds. Regenerate all packages before distribution.

- Release x64 compiled without warnings. All 388 Python and 149 .NET tests passed. Synthetic media indexing and search passed. The automated naming scan covered seven views. The layout tests cover panel width from 100% to 250%. Test Narrator, monitor changes, text scaling and keyboard-only use on actual hardware.
- A v0.98.0 database fixture opened under the new code, relinked and restored to a separate folder with the old code and an integrity check. A mismatched drive marker was rejected. Full MSI rollback and hot unplug still require device testing.
- TinyASR returned the same synthetic English sentence 151 times. Cold decode was 345 ms, warm median 23 ms and p95 25 ms. Six immediate-stop streaming runs returned the complete phrase after fixing a race. The Bengali pack loaded. Verify native speakers and background noise before assessing language quality.
- Use FILEMIND_DEV_PAGE=clicks and FILEMIND_DEV_STEPS=panels with a disposable data folder to repeat 12 Filters and Settings cycles. Final median dispatch was 6 and 15 ms respectively. The worst frame took 85 ms. Private UI memory ended at 226 MiB. Repeat over longer sessions and measure the engine separately.
- Run packaging/tinyasr.ps1 before publishing. It builds the pinned x64 Rust library and verifies compressed packs. Release CI requires a trusted publisher certificate and timestamps. Verify the MSI and ZIP upgrade paths with actual signed builds, including rejected mismatches. An unsigned development build requires manual installation of the signed version.

## Earlier package checks

| Check | Result |
| --- | --- |
| Automated tests | 385 Python and 140 .NET passed. Includes missing package files, case collisions and accidental private data. |
| Build | x64 Release publish and packaged Python engine completed. MSI database reports 1.0.0, 8,276 file entries including the installer marker. The staging tree contains 8,275 files. |
| Downloads | Clean ZIP passed required-file, duplicate, privacy and CRC checks. Unsigned local MSIX passed package validation with test identity and version 1.0.0.0. |
| First-run smoke | NVIDIA and CPU runtime downloads, synthetic photo, video and audio indexing, two top-result queries and transcription passed using the existing model directory. A new model download remains untested. |
| UI | 11-format fixture showed 8 chips and 3 expandable extras. Mixed-library run with approximately 1,800 files completed. The quiet run measured 20 and 22 ms longest scroll frames, 143 ms first Filters, 100 ms Settings, 243 MB reported memory. During concurrent packaging the worst frame was 501 ms in Filters. These are individual runs, not percentiles or a total system memory budget. |
| Dependencies | Local pip check and the 83-entry notices check passed. FFmpeg and ffprobe reported GPL version 3 or later. The pinned archive was replaced after a 404. The replacement was verified against its published SHA-256. These checks do not establish distribution rights. |

## Before public release

1. **Prove catalogue safety.** On disposable Windows 10 and 11 x64 machines, test clean install, upgrade from 0.98, rollback, uninstall, and reinstall. Compare hashes of originals, root paths, saved queries, spaces, tags and hidden types. Pull an external drive during indexing and reconnect under a different letter. Interrupt a batch copy and rename. Verify locked files, duplicate names and a full destination never silently lose data. Rehearse [recovery](RELEASE-0.99.md#recovery).
2. **Establish publisher trust.** Configure FILEMIND_PFX and FILEMIND_PFX_PASSWORD in protected release CI. Confirm signatures and timestamps on both executables and MSI, test updater rejection of altered downloads, and rehearse a signed update. The candidate artifacts are unsigned. Keep signing keys out of build output.
3. **Verify redistribution.** Archive the matching FFmpeg source, dependency sources, build instructions and licence texts. Review model and runtime distribution terms and notices against the actual packaged files. Replace the expiring upstream FFmpeg link with an approved durable mirror and retain the checksum.
4. **Measure representative work.** Repeat cold and warm runs on CPU-only and NVIDIA machines, SSD and external storage, including 20k and 100k files. Record p95 and p99 frame times, time to moving video, search latency, memory across both processes and disk growth. First-open Filters and Settings deserve priority. Target under 100 ms to visible response and investigate any UI stall above 100 ms. Test interrupted downloads, offline restart, unsupported codecs, low disk and damaged media.
5. **Test real workflows.** Ask editors to find 20 known shots using vague descriptions. Record top-five hits and time to open. Check long sequences with gaps, portrait MOV, Bengali text and PDFs. Verify keyboard-only access, Narrator, high contrast, reduced motion and 125–200% scaling. A simple test collection cannot establish professional search quality.
6. **Publish from a reviewed commit.** Run the manual workflow without a tag first. Confirm all required files, signatures, notices and checksums on the actual artifacts. Update public download links and screenshots only after matching assets exist. Maintain a previous-version download and a support contact. Test the public GitHub update feed after publication. For Store submission use the assigned identity and complete certification separately. See [Store notes](STORE.md).

## Product priorities

- Make hidden formats easy to discover when folded. Show a hidden count and a one-click reset when the section is compact. Test whether users expect clicking PNG to include it.
- Add a guided, verifiable catalogue backup and restore workflow, a missing-drive relink preview and a persistent batch operation report with per-file outcomes.
- Prioritize round-trip metadata tests with creative tools, especially ratings, keywords and sidecars, before claiming compatibility. Keep diagnostics limited to explicit fields.
- Keep the current Mac build labelled preview until native testing, signing, notarization and separate upgrade checks are complete.
