First native Windows edition of Atlas, built with C# / .NET 10 and WPF.

- Integrated recording and playback workspace with dark and light themes.
- Desktop recording, monotonic input timestamps, physical-coordinate mouse overlays, browser events, and active-window tracking.
- Minimize-on-start switch and global stop shortcut.
- Pupil Core recording control with clock-offset measurement, plus Neon/Invisible REST recording control through a configured Companion address.
- Event timeline, comments, playback speed, mouse paths, separate mouse and imported screen-gaze heatmaps, and media-only fullscreen.
- Distinct left/right/middle/back/forward click markers.
- CSV analysis and click-overlay MP4 export, plus legacy session import.
- Self-contained Windows x64 installer and portable package.

The setup is unsigned. Pupil hardware behavior and workstation-specific display/DPI configurations require local validation. Frame stepping is time-based through the Windows media decoder. Screen-gaze heatmaps require calibrated coordinates. See README for supported data formats and connection settings.
