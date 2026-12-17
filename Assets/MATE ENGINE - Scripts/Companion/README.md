# Companion extras (diary, memory, voice)

`MateCompanionExtras.cs` is a self-bootstrapping component: it starts itself after the
scene loads, so no prefab or scene changes are needed. Press **F8** in the game to open the panel.

## What it does

- **Diary**: every AI reply is saved with the player message that caused it.
- **Memory**: notes you add are appended to the LLM system prompt, so the companion keeps them.
- **Voice**: replies are spoken through a local [pocket-tts](https://github.com/kyutai-labs/pocket-tts) server.
- Everything is stored locally in `%USERPROFILE%\AppData\LocalLow\Shinymoon\MateEngineX\companion_extras.json`.

## Voice setup

1. Download the Windows build of pocket-tts from its [releases](https://github.com/kyutai-labs/pocket-tts/releases) (`pocket-tts-*-x86_64-pc-windows-msvc.zip`).
2. Put `pocket-tts.exe` next to `MateEngineX.exe` (or set `ttsExecutable` to its full path, or the `POCKET_TTS_EXE` environment variable).
3. The component starts `pocket-tts serve` by itself on first speech. The first run downloads the model.

The panel lets you change the voice name (`alba`, `marius`, `vera`, ...) and the server URL.
The English model reads Turkish text with English phonetics, because pocket-tts has no Turkish model yet.
