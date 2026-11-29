# Atlas for Windows

Native C# / .NET 10 / WPF usability recorder. Version 1.2.4.

Download `AtlasSetup-1.2.4-windows-x64.exe` from this repository's Releases page. The per-user installer includes .NET and FFmpeg. Windows 10/11 x64 is required. Recordings and settings are stored in the application's `data` directory. The installer uses a separate Atlas-WPF directory and application identity.

## Recording

Enter participant and task details in New Record. Choose the frame rate, keyboard privacy, optional browser capture, Pupil connection, and minimize-on-start behavior. Start recording, then stop with Ctrl+Alt+F9 or the Stop button. Atlas captures the complete virtual desktop, stores physical display coordinates, and timestamps events using a monotonic clock. The first FFmpeg frame's integer timestamp anchors video alignment. Task duration excludes initialization and finalization.

The optional browser extension is included in `browser_extension`. Open its folder from New Record and load it unpacked in Chrome or Edge. The recording service binds to loopback port 9877 without an administrator URL reservation.

For Pupil Core, enable Pupil Remote in Pupil Capture, enter `127.0.0.1:50020`, and test the connection. Atlas estimates the clock offset and sends recording start/stop commands. For Neon or Invisible, enable the REST option and enter the Companion address shown in Streaming, such as `neon.local:8080`. REST recording commands are supported with an explicitly configured address. Actual hardware integration requires validation on the study workstation.

## Review

Playback includes recent sessions, search, video seeking, frame-duration steps, speed control, event tracks, comments, mouse paths, and independent mouse/gaze heatmaps. Left/right/middle clicks use L/R/M circles. Back and Forward use pink/green arrow markers. Fullscreen contains the media and its review controls. Escape restores the window. Dark and light appearance share theme resources.

Mouse heatmaps aggregate sampled pointer locations. Gaze heatmaps accept calibrated screen coordinates through a CSV with `time_s,x_normalized,y_normalized`. Time is relative to video start. Coordinates use a top-left origin and range from 0 to 1. Raw scene-camera gaze coordinates require surface mapping before import. Atlas does not infer fixation counts from pointer or gaze samples.

Export event CSV, aggregate session analysis, or MP4 with colored click overlays. Video exports use a separate output and preserve the original capture. Keyboard values are omitted from review exports. Privacy mode stores counts while detailed capture stores virtual-key codes in the raw session data.

Import sessions folder reads recordings from the Python Atlas application, including metadata and CSV input events. Old sessions missing capture geometry show a warning because their screen coordinates cannot be reconstructed reliably.

## Build

Install the .NET 10 SDK and run on Windows:

```powershell
dotnet publish src/Atlas/Atlas.csproj -c Release -r win-x64 --self-contained true -p:PublishReadyToRun=true -o dist/app
```

Place an FFmpeg build providing gdigrab, libx264 and libass at `dist/app/ffmpeg/ffmpeg.exe`. Copy `browser_extension` into `dist/app`. Build `packaging/Atlas.iss` with Inno Setup 6.

GitHub Actions builds the self-contained Windows application, bundles FFmpeg, runs capture/playback/export and layout smoke checks, compiles the installer, and publishes v1.2.4 with SHA-256 checksums. Validation screenshots and logs are saved as workflow artifacts. The build uses ordinary files with ReadyToRun compilation to avoid single-file extraction at startup. Optional devices are contacted only when requested.

The installer is unsigned. Frame stepping uses time-based MediaElement seeking, whose exact displayed frame depends on the Windows decoder. Recording is screen-only. Synchronization is software-based and should be validated for the timing tolerance of the intended study.

## Changes in 1.2.0
Session diagnostics in session.log.jsonl include UTC timestamps, capture codec, monitor bounds, module startup/shutdown and Pupil/browser connection events. New Record offers a monitor map and per-monitor or combined capture. Open project indexes nested sessions. Playback uses one aligned timeline with a playhead and ranged comments. A compact always-on-top recording indicator offers Stop. Chrome extension setup opens the extension folder and installation instructions for Chrome approval.

## 1.2.0 update and analysis
The navigation area checks GitHub Releases for a newer version. Download progress is displayed before a checksum-verified portable archive is applied after Atlas exits. The local data folder remains in place. Full Analysis includes cursor travel in pixels based on motion samples, click and scroll counts, browser/window events, and comments. The extension listens on loopback while Atlas runs; set matching ports in the application and Chrome extension popup. Display previews refresh when opening New Record.

## Changes in 1.2.1
Full Analysis is now a separate page and populates a session table, including when a damaged session is present. The compact update action sits below the appearance setting. A persistent sidebar indicator shows the extension connection; the extension popup layout accommodates its address and port fields. Playback video export shows encoding progress, and its status clears on navigation. Mouse travel is labeled Mouse distance (px).

## Changes in 1.2.3
Playback gives more space to the video; Session Export writes review data and click and heatmap videos into the session Export folder. Mouse heatmaps use all movement samples. Cursor distance sums consecutive samples no more than 0.5 seconds apart, in screen pixels.

## Changes in 1.2.4
New Record keeps recording controls visible and groups advanced settings. Full Analysis opens session details and a browser activity timeline on double-click. Session Export includes the event CSV.
