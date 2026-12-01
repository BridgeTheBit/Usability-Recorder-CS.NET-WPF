# Atlas AI preview 1.3.0-beta.2

Portable experimental build, based on Atlas 1.2.4. Extract to a new directory; its data folder is independent. The stable release is unchanged.

AI Workspace highlights repeated mouse clicks with timestamps and can request an OpenAI summary. Only the displayed aggregate metrics and timestamped rule observations are sent when the user chooses Send; no screenshots, browser text, URL or participant ID are included. The API key remains in the window's memory and is not saved. Calls require a separately billed OpenAI API account and an available model. The provider's data retention rules apply even when response storage is disabled.

The preview does not implement cross-session comparison, gaze analysis, transcription or evidence validation. Repeat-click flags are not confirmed usability problems; researchers must review the video. Keep backups and open copies of existing projects, because playback and annotations can modify project files. Remove the extracted preview folder to return to the stable application.

This beta adds OpenRouter alongside OpenAI; the preview displays the exact instruction and data sent. Use each provider’s own API key and model identifier. Provider-specific handling, billing, and retention policies apply.
