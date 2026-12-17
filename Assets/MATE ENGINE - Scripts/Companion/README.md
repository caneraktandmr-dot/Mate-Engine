# Yoldas companion (Mate Engine extras)

`MateCompanionExtras.cs` (+ `MateCompanionVoice.cs`, `MateCompanionHelper.cs`) is a self-bootstrapping
component for Mate Engine. It starts itself after a scene loads, so no prefab or scene changes are needed.
It adds a Turkish companion layer on top of the game's existing LLM:

| | |
|---|---|
| Chat & voice | Turkish prompt, tuned sampling, saved+spoken replies through Emel |
| Listening | Hold **F6**, speak, release: offline Turkish speech recognition (Vosk) sends the text to the chat |
| Barge-in | While Emel speaks, holding **F6** or simply talking into the mic stops her |
| Screen | **F11**: reads the screen with Windows OCR and asks the LLM what is on it |
| Desktop | The prompt carries clock, battery (laptops), weather and what is playing |
| Memory | Notes you add plus automatic facts learned from the diary |
| Company | Optional unprompted speech after N idle minutes, and DesktopCompanion-style random strolling |
| Windows | Built player (`MateEngineX.exe`) with the game's own tray icon, plus "start with Windows" toggle |

## Shortcuts

| Key | Action |
|---|---|
| **F6** | Hold to talk (push-to-talk). Also stops Emel immediately if she is speaking. |
| **F7** | Open or close the companion panel (F8 is Mate Engine's own value changer). |
| **F9** | Voice test (speaks a short sample with the selected engine). |
| **F10** | "Şimdi konuş": ask the LLM for a short unprompted Turkish message now and voice it. |
| **F11** | "Ekranı anlat": capture the screen, OCR it, ask the companion what is on it and voice the reply. |

## What is on the panel

- **Karakter**: free persona text appended to the Turkish system prompt.
- **Hafıza notları**: add/delete notes, "Sohbete yeniden uygula", toggle "Günlükten otomatik öğren",
  button "Anımsat (günlükten öğren)" and a status line.
- **Günlük**: manual note field and the diary entries (chat replies, proactive lines, reminders, manual notes).
- **Hatırlatıcı**: reminder text + minutes; active reminders with their due time; due reminders are written to
  the diary and spoken by Emel.
- **Sohbet**: "Yanıtları seslendir", "Kendiliğinden konuş: N dk", "Şimdi konuş (F10)".
- **Gezinti**: on/off, pause seconds, "Şimdi yürü" (drives `AvatarLocomotionController` in `Mate Engine Update`).
- **Mikrofon / ekran**: "Konuşunca sus" (barge-in) toggle, microphone status line and helper status.
- **Ses**: Emel / pocket-tts engine switch, voice name, "Ses testi (F9)", "Sesi durdur".
- **Açılışta başlat**: toggle + "Uygula" (writes the current `MateEngineX.exe` into `HKCU\...\Run`).

## How the pieces work

### 1. Fluent Turkish chat
Mate Engine's scene used an English anime-girl prompt with mirostat 2 and temperature 0.25, which made small
models loop or mix languages. The component replaces the chat system prompt with a Turkish one (rules + example
turns), sets plain sampling (`temperature 0.7`, `top_p 0.95`, `repeatPenalty 1.15`, no mirostat, reply cap
`160` tokens) and cleans every reply before saving/speaking it (no role prefix, markdown stars, emoji, duplicate
sentences or runaway length). The scene `Mate Engine Main` ships with the multilingual **Gemma 3 4B IT**
(`gemma-3-4b-it-Q4_K_M.gguf`) and its template; the helper was tested live with this model.

### 2. Microphone -> text (offline)
Hold **F6**, speak, release. Unity records 16 kHz mono audio from the microphone and posts it to the local
helper (`POST /asr`), which transcribes Turkish with the small offline **Vosk** model. The text is typed into
Mate Engine's own chat box and submitted, so user/AI bubbles, diary and spoken reply all use the normal flow.
If the chat is busy the message is not sent and the panel explains why.

### 3. Barge-in ("Konuşunca sus")
While `AudioSource.isPlaying`, the component watches the mic level. If it stays above the threshold
(0.07 by default) for ~0.35 s, it calls `StopSpeaking` and logs "Kesintisiz ses: kullanici konusmaya basladi".
Pressing **F6** always stops her immediately. With open speakers the assistant's own voice can reach the mic;
headphones are recommended. The toggle disables automatic barge-in while keeping the F6 behaviour.

### 4. Screen understanding
**F11** (or the panel button) posts `{}` to `POST /screen`. The helper photographs the primary display with
Pillow, reads it using the built-in Windows OCR engine (Turkish recognizer when installed, otherwise the user
profile languages), and reports the active window title and text. The component puts that text and title into a
temporary screen context in the prompt, sends "Ekranımda ne var? Kısaca ve doğal Türkçe anlat." through the chat,
and removes the screen context after the reply. Screenshot/OCR run locally; nothing is uploaded.

### 5. Windows application, tray, autostart
`CompanionBuild.BuildWindows` builds `Build/Windows/MateEngineX.exe` from `Mate Engine Main` and copies
`CompanionTools/` (helper script + Vosk model) next to it. The scene already contains Mate Engine's own tray
icon component (system tray icon, hide/show in taskbar, quit). The panel's **Açılışta başlat / Uygula** toggle
writes or removes `YoldasCompanion` under `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` pointing at the
running executable.

Build from a terminal with:

```
"C:\Program Files\Unity\Hub\Editor\6000.2.6f2\Editor\Unity.exe" -batchmode -quit ^
  -projectPath "C:\path\to\Mate-Engine" -executeMethod CompanionBuild.BuildWindows ^
  -logFile "unity_build.log"
```

The project's Build Settings list gets `Mate Engine Main` added by the build script (needed because the
upstream project ships an empty list, which breaks lilToon's build hook). The bundled LLM runs on **CPU**
(`numGPULayers: 0` in the scene): the Vulkan path on the Intel iGPU crashed the player during live testing, while
the CPU path was stable.

### 6. Automatic memory from the diary
Every saved chat reply (or manual note) increases a pending counter. After 4 new entries, when the chat is idle,
the component asks the model (without adding anything to the visible conversation) for up to four short facts
about the user from the last 12 diary entries. It strips bullets/markdown, drops duplicates and lines like
"YOK", adds them to the persistent memories and applies them to the prompt. The panel also has a manual
"Anımsat" button. In the live test the model turned sample diary lines into "Kullanıcının adı Emre'dir",
"Kedisinin adı Fındık'tır", "Sabahları sütlü kahve içmeyi sever" and "Pazartesi günü İstanbul'a iş gezisine gidecektir".

### 7. Desktop awareness & reminders
The helper answers `GET /desktop` with the local clock/date (Turkish), battery via `psutil` (laptops only),
weather via the free no-key ip-api + Open-Meteo pair (cached 15 min, refreshed in the background), the current
media title/artist/status through Windows' media transport controls, and the foreground window title. The
component refreshes this every 45 s and injects it into the prompt as "Masaüstü bilgileri". Networks that block
those weather endpoints simply show no weather. Reminders are stored in `companion_extras.json`; each second
due ones are checked, written to the diary and spoken as "Küçük bir hatırlatmam var: ...".

### 8. Shared with the React clone ("Kendi Yoldaşım")
The helper also serves `POST /tts` (Emel MP3 for the web app) and `GET/POST /companion-data` (shared
`companion_extras.json`: memories and diary). The React clone uses Emel when the helper is reachable and falls
back to the browser voice, merges shared memories into its notes on load, offers "Notları Mate Engine ile
paylaş", mirrors new web diary entries into the shared file and shows Mate Engine entries (chats, proactive
lines, reminders) in its diary panel. The root `Calistir.bat` starts the helper, launches the built
`MateEngineX.exe` if present, opens `http://localhost:5173` and runs the Vite development server.

## Setup on this machine

- Python 3.12: `C:\Users\User\AppData\Local\Programs\Python\Python312\python.exe` with `edge-tts`, `vosk`,
  `pillow`, `psutil`, `winsdk`, `imageio-ffmpeg` (`python -m pip install -r CompanionTools/requirements.txt`).
- Offline Turkish ASR model in `CompanionTools/models/vosk-model-small-tr-0.3` (downloaded from
  `https://alphacephei.com/vosk/models/vosk-model-small-tr-0.3.zip`; large models are gitignored).
- Emel voice: Microsoft `tr-TR-EmelNeural` through the free `edge-tts` package (needs internet and sends the
  reply text to Microsoft's read-aloud service). `pocket-tts` remains as an offline fallback.
- Local model: `Assets/StreamingAssets/gemma-3-4b-it-Q4_K_M.gguf` (about 2.4 GB, gitignored; from
  `https://huggingface.co/ggml-org/gemma-3-4b-it-GGUF`, Gemma Terms of Use).
- Settings/diary/memories/reminders: `%USERPROFILE%\AppData\LocalLow\Shinymoon\MateEngineX\companion_extras.json`.
  Helper log: `companion_helper.log` in the same folder; player log: `Player.log`.

## Diagnostics & test switches

These environment variables are optional and only for diagnostics:

| Variable | Effect |
|---|---|
| `MATE_MIC_DEVICE` | Part of the microphone name Unity should record from (for machines with several mics). |
| `MATE_VOICE_DEBUG=1` | Logs the measured mic level once per ~0.8 s while Emel is speaking; used to tune the barge-in threshold. |
| `MATE_VOICE_TEST_WAV` | Path to a 16 kHz mono 16-bit WAV. While set, releasing **F6** transcribes that file instead of live mic audio, so the whole voice-chat flow can be tested on a machine without a working microphone. |
| `MATE_COMPANION_HELPER` | Full path to an alternative `companion_helper.py`. |
| `MATE_VOSK_MODEL` | Folder of an alternative Vosk model. |

Live test notes from this machine: the built player ran on the CPU `avx2` backend and stayed responsive across
proactive replies, screen questions, voice-test questions and reminder playback. The headset microphone present
here only returned near-silence (RMS 0.000–0.002, also when playing loud TTS through the headset itself), so live
push-to-talk was exercised with `MATE_VOICE_TEST_WAV` and the helper's `/asr` endpoint was also tested directly
with several generated Turkish questions; automatic level-based barge-in could not reach its threshold in that
silent environment, while pressing **F6** during Emel playback was verified to stop her immediately. A real
microphone should be checked on the target machine.

## Known limits & notes

- Weather needs internet; Emel needs internet; offline ASR, OCR, diary, memory extraction, reminders and the
  browser fallback voice work offline.
- `sounddevice` is only used by local test scripts, not by the helper at runtime.
- Assistant-style speech with open speakers can trigger barge-in on its own voice; lower the threshold risk by
  using headphones or turning "Konuşunca sus" off (F6 still interrupts).
- Weather location comes from the public IP (no account, no key). If those free endpoints are unreachable the
  desktop line simply omits weather. Battery info appears only on devices that report a battery.
- Windows OCR uses the recognizer for the current user's languages; Turkish OCR is present on this machine.
- The mesh/UI of Mate Engine is upstream; the companion is designed to work with `Mate Engine Main` (chat,
  voice, screen, desktop) and `Mate Engine Update` (strolling). In the Editor the stroller moves the Editor
  window; always test walking in the built player.
- Licences: Mate Engine is MatePro v2.1 + AGPL; Open-LLM-VTuber is MIT (ideas for Emel, persona, proactive
  speech and barge-in; the Vosk/Emel pipeline is written here); DesktopCompanion has no licence file, so only
  its idea (random walk + pause) was applied through Mate Engine's existing locomotion controller; Gemma has
  its own terms; edge-tts, Vosk, Pillow, psutil, winsdk, Open-Meteo/ip-api are free services/packages.
