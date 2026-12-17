# Companion extras (diary, memory, voice, stroll)

`MateCompanionExtras.cs` is a self-bootstrapping component: it starts itself after the
scene loads, so no prefab or scene changes are needed.

## Shortcuts

| Key | Action |
|---|---|
| **F7** | Open or close the companion panel. F8 is Mate Engine's own value changer, so the panel moved to F7. |
| **F9** | Voice test (speaks a short sample with the selected engine). |
| **F10** | "Şimdi konuş": ask the LLM for a short unprompted Turkish message right now and voice it. |

## What it does

- **Diary**: every AI reply is saved with the player message that caused it.
- **Memory**: notes you add are appended to the LLM system prompt, so the companion keeps them.
- **Persona**: a short personality text you type in the panel is appended to the system prompt (idea from Open-LLM-VTuber).
- **Proactive speech**: optional; after the chosen number of idle minutes the companion starts a short Turkish message on its own and speaks it. Off by default (idea from Open-LLM-VTuber). "Şimdi konuş" / F10 triggers the same path immediately.
- **Stroll (gezinti)**: idea from DesktopCompanion (its characters walk to a random spot, pause, then walk again). Mate Engine's `AvatarLocomotionController` already moves the avatar window that way, so the panel exposes it: "Gezinti: açık/kapalı", pause seconds, and "Şimdi yürü". No DesktopCompanion code is used (that repository has no licence file). In the Unity Editor the controller moves the Editor window, so test walking in a build.
- **Voice**: replies are spoken through the Turkish **Emel** voice (`tr-TR-EmelNeural`) using the free
  [edge-tts](https://github.com/rany2/edge-tts) helper. This needs `python` and `pip install edge-tts`, plus internet.
  If Emel cannot be produced, it falls back to a local [pocket-tts](https://github.com/kyutai-labs/pocket-tts) server.
- Everything is stored locally in `%USERPROFILE%\AppData\LocalLow\Shinymoon\MateEngineX\companion_extras.json`.

## Voice setup

### Emel (default, Turkish)

1. Install Python 3.10+ and run `python -m pip install edge-tts`.
2. The component looks for `python.exe` in `edgeTtsPython`, `EDGE_TTS_PYTHON`, next to the game in `python\python.exe`,
   and in `%LOCALAPPDATA%\Programs\Python\Python312\python.exe` (also 313, 311, 310).
3. The panel button switches between the Emel and pocket-tts engines.

edge-tts uses Microsoft's online read-aloud service, so Emel needs an internet connection and sends the reply text to it.

### pocket-tts (offline fallback)

1. Download the Windows build of pocket-tts from its [releases](https://github.com/kyutai-labs/pocket-tts/releases) (`pocket-tts-*-x86_64-pc-windows-msvc.zip`).
2. Put `pocket-tts.exe` next to `MateEngineX.exe` (or set `ttsExecutable` to its full path, or the `POCKET_TTS_EXE` environment variable).
3. The component starts `pocket-tts serve` by itself on first speech. The first run downloads the model.

The panel lets you change the voice name (`alba`, `marius`, `vera`, ...) and the server URL.
The English model reads Turkish text with English phonetics, because pocket-tts has no Turkish model yet.

## Local LLM model

Replies and proactive speech need the LLM model of the scene (`llama-3.2-3b-instruct-q4_k_m.gguf`, about 1.9 GB) in
`Assets/StreamingAssets/` (or in the model manager of the LLMUnity component). In the Editor LLMUnity does not download it
automatically on play; outside the Editor it is fetched on first start when download-on-start is enabled.
