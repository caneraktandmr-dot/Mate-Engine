# Yoldaş companion (Mate Engine extras) 1.5.0

`MateCompanionExtras.cs` and its partial files (`Voice`, `Helper`, `Speech`, `Memory`, `Face`, `System`,
`Connect`, `Panel`) are a self-bootstrapping companion layer for Mate Engine. Everything starts by itself
after a scene loads, so no prefab or scene changes are required. It adds Turkish chat, voice and a set of
everyday desktop-companion abilities on top of the game's local LLM.

| | |
|---|---|
| Chat & voice | Turkish prompt, tuned sampling, saved+spoken replies |
| Hands-free | Say **"Hey Yuki"** (configurable), speak, pause: offline Vosk sends your words to the chat; no key press needed |
| Push-to-talk | Hold **F6**, speak, release; offline Turkish Vosk sends the text to the chat |
| Streaming speech | The first finished sentence is synthesized and played while the rest of the answer is still being generated |
| Barge-in | Holding **F6** or talking into the mic stops Emel immediately ("Konuşunca sus") |
| Face | Lip-sync (vowel shapes A/I/U/E/O) and short expressions (joy, sad, angry, relaxed) through the scene's `UniversalBlendshapes` VRM proxy |
| Screen | **F11**: Windows OCR reads the screen and asks the LLM what is on it |
| Desktop | The prompt carries clock, battery, weather, what is playing and the active window |
| Memory | Notes, automatic facts from the diary, relevance ranking, near-duplicate merging, editing/deleting, "unut ..." commands |
| Local commands | "sesi kıs/aç", "sesi %30 yap", "sessize al", "müziği durdur/başlat/sonraki/önceki", "tarayıcıyı aç", "YouTube aç", "not defterini aç", "hesap makinesini aç", "5 dakika sonra ilacı içmeyi hatırlat", "esprili ol" ... | 
| Phone | Optional personal Telegram bot bridge: incoming messages appear in the desktop chat, replies and reminders are sent back to the paired chat |
| Personas | Presets **Yoldaş / Sakin / Neşeli / Esprili** with matching voices (**Emel** female, **Ahmet** male) and custom persona text |
| Quiet hours | Optional do-not-disturb window when unprompted speech stays silent |
| Windows app | Built player (`MateEngineX.exe`) with the game's tray icon, start-with-Windows toggle, GitHub release check, diary export/JSON backup, and an Inno Setup installer |
| Shared with web | Helper `/tts` (Emel MP3) and `/companion-data` (shared `companion_extras.json`) keep the React clone in sync |

## Shortcuts

| Key | Action |
|---|---|
| **F6** | Hold to talk (push-to-talk). Also stops Emel immediately if she is speaking. |
| **F7** | Open or close the companion panel (F8 is Mate Engine's own value changer). |
| **F9** | Voice test (speaks a short sample with the selected engine/voice). |
| **F10** | "Şimdi konuş": ask the LLM for a short unprompted Turkish message now and voice it. |
| **F11** | "Ekranı anlat": capture the screen, OCR it, ask the companion what is on it and voice the reply. |

Hands-free: after enabling **Eller serbest uyandırma** in the panel (Masaüstü tab), say **"Hey Yuki"**
(or your custom wake phrase), pause briefly, then speak normally. A short pause after your sentence sends it.

## Panel (F7) tabs

- **Sohbet & Ses**: persona preset buttons and editable persona text; engine (Emel / pocket-tts), Emel or
  Ahmet voice buttons and voice code; reply voice toggle; streaming toggle; face/lip-sync toggle; voice test,
  stop, speak-now; proactive speaking minutes; quiet-hours start/end.
- **Hafıza & Günlük**: memory search, add, apply to prompt, **Benzerleri birleştir**, edit/save/cancel and
  delete per note, auto-learn toggle, manual learn, diary add, **Günlüğü dışa aktar (.txt)** and
  **Yedek al (.json)**, filtered diary list.
- **Masaüstü**: screen button, barge-in toggle, mic/helper status, wake-word toggle and phrase, reminder
  input and list, stroll (DesktopCompanion idea) controls, desktop info line, list of local voice/text commands.
- **Bağlantı**: Telegram token field (masked) with **Bağla / Kaydet** and **Bağlantıyı kes**, phone forwarding
  toggle, **Güncellemeyi denetle** / **Güncellemeyi indir**, start-with-Windows toggle, data file path.

## How the pieces work

### 1. Fluent Turkish chat
Mate Engine's scene ships with the multilingual **Gemma 3 4B IT** (`gemma-3-4b-it-Q4_K_M.gguf`, CPU `avx2`
backend). The component replaces the English anime-girl prompt with a Turkish system prompt (rules + example
turns), plain sampling (`temperature 0.7`, `topP 0.95`, `repeatPenalty 1.15`, no mirostat, reply cap 160
tokens) and cleans replies before storing/speaking them. `ChatBot` exposes two small hooks from the fork:
`preSubmitHook` (lets us tailor the memory block to the current message) and `interceptSubmit` (local
commands answered without an LLM round trip). `aiPartialHook` streams partial replies to `OnChatPartial`.

### 2. Voice input: push-to-talk + hands-free wake word
- **F6**: Unity records 16 kHz mono, posts the WAV to the helper `POST /asr`; Vosk `vosk-model-small-tr-0.3`
  transcribes offline. The text is sent through the normal chat bubbles (or answered locally if it is a
  command).
- **Wake word**: the helper runs a background listener (`sounddevice` 16 kHz + Vosk streaming recognizer). The
  phrase is configurable (default `yuki`); when a partial/final transcript matches, it emits a `wake` event,
  resets the recognizer and sends the next utterance as an `utterance` event. Unity polls `GET /wake/poll`
  about every 0.45 s and hands the text to the same pipeline as F6. "Yoldaş" also matches "yolda" (the small
  model drops the last consonant). Because the small Turkish model hears "Yuki" variously as "yılki",
  "ülke", "yük ki" or "yükü", the helper automatically expands `yuki` to those aliases; custom phrases use
  normal token matching. The helper endpoints are `POST /wake/config {enabled, phrases}`, `GET /wake/status`,
  `GET /wake/poll`.
- **Barge-in**: pressing F6 stops Emel instantly; with "Konuşunca sus" on, the mic RMS threshold (0.07) for
  ~0.35 s stops playback.

### 3. Streaming, sentence-by-sentence speech
`MateCompanionSpeech.cs` keeps a speech queue and a single worker coroutine. For every cumulative partial
reply (`ChatBot` typed messages and our `SendMessageToChat` both call `OnChatPartial`), cleaned text is split
into finished sentences and each complete sentence is queued immediately. The worker synthesizes that
sentence (edge-tts Emel/Ahmet MP3, or pocket-tts WAV fallback), loads it as an `AudioClip`, plays it and
waits for it to finish before the next sentence. When `WatchChat` sees the final reply, `FinalizeStreamingSpeech`
queues only the sentences not yet spoken (or the whole reply if no partial arrived, e.g. proactive lines).
`StopSpeaking` bumps a token, clears the queue, stops the worker and kills the running edge-tts process.

### 4. Face: lip-sync and expressions
`MateCompanionFace.cs` finds the scene's `UniversalBlendshapes` component (VRM 0 `VRMBlendShapeProxy` or VRM 1
`Vrm10RuntimeExpression` bridge). While the companion's `AudioSource` is playing, it drives vowel weights
A/I/U/E/O with a syllable-like wobble (~0.11 s slots, occasional closures, smoothed); otherwise vowels decay to
zero. The reply text picks a short expression (happy/joy, sad, angry, relaxed or soft warm default) that holds
for 2-3 s and then decays. Turning "Yüz ifadesi ve dudak senkronu" off zeroes the weights.

### 5. Smarter memory
- **Retrieval**: if the prompt would overflow `maxMemoriesInPrompt` (40), notes are ranked by Turkish-aware
  token overlap with the user's latest message (stem-prefix matching for suffixes) before filling the block.
- **Merging**: "Benzerleri birleştir" merges notes whose normalized text contains the other or whose token
  Jaccard is high, keeping the longer wording.
- **Forgetting**: commands like "kedimin adını unut", "hafızandan ... sil", "hepsini unut" are detected in
  `TryForgetMemoryCommand`; the best matching note is removed locally and the spoken/text reply confirms what
  was deleted.
- The panel search filters both memories and diary; notes can be edited inline and deleted.

### 6. Local system commands and spoken reminders
`TryHandleDirectCommand` runs before any LLM request for typed, voice, wake and phone messages. Examples:
volume down/up steps or "sesi %30 yap" (`keybd_event` volume keys / `waveOutSetVolume`), mute, media stop /
play-pause / next / previous, opening a whitelisted set of sites and apps via `Application.OpenURL` /
`Process.Start` (`youtube.com`, `google.com`, browser, Spotify, Notepad, Calculator, Paint, Explorer,
Settings), persona switching ("esprili ol", "sakin ol", "neşeli ol", "varsayılan karaktere dön") and reminders
("5 dakika sonra ilacı içmeyi hatırlat", "ilacı içmeyi 5 dakika sonra hatırlat", Turkish number words "beş",
"on beş", "yarım saat", "çeyrek saat"). Actions are logged with `[Mate Companion] Sistem komutu:`; the reply is
written to the diary and spoken. `MATE_SYSTEM_DRY_RUN=1` turns the OS side effects into log lines for tests.

Reminder due times are stored in `companion_extras.json`; when due, the reminder is written to the diary,
forwarded to Telegram if enabled, and spoken ("Küçük bir hatırlatmam var: ...").

### 7. Phone bridge (personal Telegram bot)
The helper implements a tiny Bot API client with the standard library only (`getMe`, long-poll `getUpdates`,
`sendMessage`). Flow:
1. User creates a bot with @BotFather and pastes its token into the panel's masked field, presses **Bağla**.
2. `POST /telegram/config` validates the token with `getMe`, stores `telegram_config.json` (in the LocalLow data
   folder, never committed, never logged, never returned by status/poll endpoints) and starts the polling thread.
3. The first message from any Telegram chat pairs that chat id; later messages from other chats are ignored.
4. Incoming text is queued (`GET /telegram/poll`); Unity processes it like a voice message: local commands are
   answered directly, normal text goes into the desktop chat bubbles, and the final reply is forwarded back
   via `POST /telegram/send`. Proactive lines and due reminders are forwarded when the toggle is on.
5. **Bağlantıyı kes** clears the token and chat id from disk (`POST /telegram/disconnect`).

Optional env overrides for testing: `MATE_TELEGRAM_TOKEN` (bot token, auto-enables), `MATE_TELEGRAM_API`
(default `https://api.telegram.org`; used with a local mock in tests). **WhatsApp is not included.**

### 8. Personas, quiet hours, export and updates
- Persona presets set the persona text and the matching Turkish edge voice: Yoldaş (Emel), Sakin (Ahmet),
  Neşeli (Emel), Esprili (Ahmet). Voice/engine choices are persisted in `companion_extras.json` (v4).
- Quiet hours (default 23:00-08:00, off by default) block only automatic unprompted speech; replies and
  reminders still work.
- **Günlüğü dışa aktar** writes `Documents\YoldasGunluk_yyyyMMdd_HHmm.txt`; **Yedek al** writes
  `Documents\YoldasYedek_yyyyMMdd_HHmm.json` (memories, diary, settings; no Telegram token).
- **Güncellemeyi denetle** calls the GitHub API for the latest release of `caneraktandmr-dot/Mate-Engine`,
  compares the tag with 1.5.0 and offers the release asset (e.g. `YoldasKurulum.exe`) or release page. The
  installer uses a fixed AppId and installs per-user, so running a newer installer upgrades in place.

### 9. Installer and Windows build
- Build the player: `Unity.exe -batchmode -quit -projectPath Mate-Engine -executeMethod CompanionBuild.BuildWindows -logFile unity_build.log`.
  Output `Build/Windows/MateEngineX.exe` (~3.0 GB) with `CompanionTools` copied next to it.
- Build the installer: `ISCC.exe /Qp Installers\YoldasKurulum.iss` (Inno Setup 6). Output
  `Build/Installer/YoldasKurulum.exe` (~2.75 GB, zip/1 compression). It installs to
  `%LOCALAPPDATA%\Programs\Yoldas Companion` without admin rights, creates Start Menu/optional desktop
  shortcuts, optional `HKCU\...\Run\YoldasCompanion` autostart, and includes the uninstaller.
- The helper reuses an already running helper only when its `/health` version is `1.4`; if an older helper
  occupies the port, the new one starts on the next port so the new features work during upgrades.

## Setup on this machine

- Python 3.12: `C:\Users\User\AppData\Local\Programs\Python\Python312\python.exe` with `edge-tts`, `vosk`,
  `pillow`, `psutil`, `winsdk`, `imageio-ffmpeg`, `sounddevice` (`python -m pip install -r CompanionTools/requirements.txt`).
- Offline Turkish ASR model in `CompanionTools/models/vosk-model-small-tr-0.3` (gitignored).
- Emel/Ahmet voices: Microsoft `tr-TR-EmelNeural` / `tr-TR-AhmetNeural` through `edge-tts` (needs internet);
  `pocket-tts` remains an offline fallback.
- Local model: `Assets/StreamingAssets/gemma-3-4b-it-Q4_K_M.gguf` (~2.4 GB, gitignored; Gemma Terms of Use).
- Data folder: `%USERPROFILE%\AppData\LocalLow\Shinymoon\MateEngineX\`: `companion_extras.json` (v4),
  `telegram_config.json` (only while Telegram is configured), `companion_helper.log`, `Player.log`.
- Inno Setup 6 is installed at `%LOCALAPPDATA%\Programs\Inno Setup 6\ISCC.exe` for building the installer.

## Diagnostics & test switches

| Variable | Effect |
|---|---|
| `MATE_MIC_DEVICE` | Part of the microphone name Unity should record from. |
| `MATE_VOICE_DEBUG=1` | Logs measured mic RMS while Emel speaks (barge-in tuning). |
| `MATE_VOICE_TEST_WAV` | 16 kHz mono 16-bit WAV used by F6 instead of live microphone audio. |
| `MATE_SYSTEM_DRY_RUN=1` | Logs system command actions without pressing keys or opening apps. |
| `MATE_COMPANION_HELPER` | Full path to an alternative `companion_helper.py`. |
| `MATE_VOSK_MODEL` | Folder of an alternative Vosk model. |
| `MATE_WAKE_TEST_WAV` | Helper test switch: feeds a 16 kHz WAV into the wake listener like a microphone. |
| `MATE_WAKE_TEST_LEAD_SECONDS`, `MATE_WAKE_TEST_LOOPS` | Initial silence and loop count for the wake test feed. |
| `MATE_TELEGRAM_TOKEN` | Bot token; overrides the config file and enables the bridge. |
| `MATE_TELEGRAM_API` | Alternate Bot API base (local mock in tests). |

## Live test notes (built player 1.5.0)

- **Wake word -> chat -> speech -> face**: with wake listening on and a test WAV feed ("Hey Yuki" + pause +
  "Saat kaç?"), the built player logged "Uyandirma kelimesi algilandi; dinleniyor", the Vosk transcript
  "saat kaç", "Mesaj sohbet baloncugu ile gonderildi: saat kaç", a Turkish reply "Saat şu anda 17:27 oldu...",
  Emel playback and "Dudak senkronu basladi" / expression logs. The helper also emitted `wake` and `utterance`
  events for the same WAV end-to-end.
- **Streaming TTS**: with the voice test WAV "Merhaba, nasılsın? Bugün biraz yorgunum" on F6, the first
  sentence "Merhaba!" was logged as `Ses oynatiliyor (Emel): 2,0 sn | Merhaba!` *before* `Sohbet yaniti
  yakalandi` (the final reply, 119 characters), followed by the second sentence. This confirms the first
  sentence plays while the model is still generating the rest.
- **Memory**: panel **Benzerleri birleştir** merged 4 seeded notes to 3 (`Benzer hafiza notlari birlestirildi: 1`);
  F6 command "kedinin adına unut" removed "Kedinin adı Fındık'tır." (3 -> 2 notes) and the confirmation was spoken.
- **Spoken reminder**: F6 test WAV "beş dakika sonra ilacı içmeyi hatırlat" was understood despite the number
  being a word; a reminder was added for 5 minutes later and acknowledged.
- **Reminder + Telegram forwarding (mock Bot API)**: a due reminder wrote its diary note, was spoken
  ("Küçük bir hatırlatmam var: Telefon testi") and arrived at the mock chat as "Hatırlatma: Telefon testi".
  A mock Telegram message "Saat kaç?" arrived in the desktop chat ("Mesaj sohbet baloncugu ile gonderildi"),
  was answered in two streamed sentences and the reply "Saat 17:40 oldu. Hava Başakşehir'de 6 derece ve açık."
  was sent back to the mock chat (2 messages total, no duplicates). Helper direct endpoint tests also covered
  invalid-token rejection, pairing, stranger-chat ignore, "/start", disconnect clearing the token, and that
  status/poll never expose the token.
- **Persona preset**: F6 test WAV "Esprili ol." switched to "Karakter degisti: Esprili (ses tr-TR-AhmetNeural)",
  spoke the confirmation and persisted `personaPreset=esprili`, `emelVoice=tr-TR-AhmetNeural` in the JSON.
- **Panel**: F7 opened the four-tab panel; tab click, **Benzerleri birleştir** click and rendered labels were
  checked in window screenshots; no IMGUI exceptions were logged.
- **Installer**: `ISCC` built `Build\Installer\YoldasKurulum.exe` (2,750,237,084 bytes). The installer was run
  silently, installed to `%LOCALAPPDATA%\Programs\Yoldas Companion` (exit 0, "Installation process succeeded"),
  and then uninstalled cleanly (exit 0, directory and Start Menu entry removed).
- **Not live-verified**: a real physical microphone (this machine's headset mic returns near-silence, so F6 and
  wake used generated WAV files through the same Vosk/helper pipeline); a real Telegram bot token (only the
  local Bot API mock was used; token entry in the panel is therefore untested with real Telegram); actual
  GitHub release download/update (no release asset is published on the fork yet, so the panel's 404 path is the
  expected result until the first release is created); automatic level-based barge-in (same silent-mic reason).
- **Model limit**: with very short answers the first sentence occasionally only finishes near the end of
  generation, in which case streaming still plays in sentence order but saves little latency.

## Known limits & notes

- Emel/Ahmet and weather need internet; offline ASR, OCR, wake listener, diary, memory merging, reminders,
  face and the browser fallback voice work offline. Telegram needs internet to reach api.telegram.org.
- The bundled small Turkish Vosk model hears "Yuki" differently depending on voice and microphone; the helper
  adds common aliases, and the wake phrase can be changed in the panel (e.g. "dostum" was recognized cleanly in
  tests). For English names a larger Vosk model or a dedicated wake-word engine would be more robust.
- With open speakers the assistant's own voice can reach the mic during barge-in; headphones are recommended or
  turn "Konuşunca sus" off (F6 still interrupts).
- Weather uses public-IP location and no account; if the free endpoints are unreachable the line omits weather.
  Battery appears only on devices with a battery.
- The companion is designed for `Mate Engine Main` (chat, voice, screen, desktop, face) and `Mate Engine Update`
  (strolling). In the Editor the stroller moves the Editor window; test walking in the built player.
- Upgrade over an older helper: old helper 1.3 remains on its port if started outside the app; the app then
  starts the new helper on the next port automatically. Close stale helper processes after upgrading if you
  want the React clone and the app to share one helper.
- Licences: Mate Engine is MatePro v2.1 + AGPL; Open-LLM-VTuber is MIT (ideas only); DesktopCompanion has no
  licence file so only its idea was applied through Mate Engine's locomotion controller; Gemma has its own
  terms; edge-tts, Vosk, Pillow, psutil, winsdk, sounddevice, Open-Meteo/ip-api are free packages/services;
  Inno Setup is used to build the installer (Inno Setup licence permits free distribution of installers).
