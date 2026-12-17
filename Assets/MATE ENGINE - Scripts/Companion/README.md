# Companion extras (diary, memory, voice, stroll)

`MateCompanionExtras.cs` is a self-bootstrapping component: it starts itself after the
scene loads, so no prefab or scene changes are needed. It works in any scene that has an `LLMCharacter`
(for example `Mate Engine Main` for chat/voice and `Mate Engine Update` for locomotion).

## Shortcuts

| Key | Action |
|---|---|
| **F7** | Open or close the companion panel. F8 is Mate Engine's own value changer, so the panel uses F7. |
| **F9** | Voice test (speaks a short sample with the selected engine). |
| **F10** | "Şimdi konuş": ask the LLM for a short unprompted Turkish message right now and voice it. |

## What it does

- **Chat setup**: if the chat roles (`playerName`, `AIName`) are empty, they are set to `user` and `assistant` and the warm-up chat is cleared, so the LLM receives a valid prompt. An inactive `LLMCharacter` is activated on demand.
- **Diary**: every AI reply is saved with the player message that caused it, and spoken.
- **Memory**: notes you add are appended to the LLM system prompt, so the companion keeps them.
- **Persona**: a short personality text you type in the panel is appended to the system prompt (idea from Open-LLM-VTuber). When the field is empty a short Turkish default persona is used.
- **Proactive speech**: optional; after the chosen number of idle minutes without a new chat message the companion starts a short Turkish message on its own. Off by default. "Şimdi konuş" / F10 starts the same routine immediately. Each unprompted request is limited to 96 tokens, uses a slightly higher temperature when the scene's value is low, and times out after 120 seconds so it cannot hang forever. The reply is added to the chat history like a normal AI reply; `WatchChat` then saves it to the diary with the note "Kendiliginden" and voices it.
- **Stroll (gezinti)**: idea from DesktopCompanion (its characters walk to a random spot, pause, then walk again). Mate Engine's `AvatarLocomotionController` (present in `Mate Engine Update`) already moves the avatar window that way, so the panel exposes it: "Gezinti: açık/kapalı", pause seconds, and "Şimdi yürü". No DesktopCompanion code is used (that repository has no licence file). In the Unity Editor the controller moves the Editor window, so test walking in a build.
- **Voice**: replies are spoken through the Turkish **Emel** voice (`tr-TR-EmelNeural`) using the free
  [edge-tts](https://github.com/rany2/edge-tts) helper. This needs `python` and `pip install edge-tts`, plus internet.
  If Emel cannot be produced, it falls back to a local [pocket-tts](https://github.com/kyutai-labs/pocket-tts) server.
- Settings are stored locally in `%USERPROFILE%\AppData\LocalLow\Shinymoon\MateEngineX\companion_extras.json`.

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
The answer quality depends on the model and the sampling values of the scene (temperature, top_p, prompts). In the Editor
tests with the 3B model the replies were repetitive; a smaller 1B test model produced short, partly repetitive Turkish output.
