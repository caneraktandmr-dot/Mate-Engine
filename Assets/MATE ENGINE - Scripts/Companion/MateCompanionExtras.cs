using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using LLMUnity;
using LLMUnitySamples;
using UnityEngine;
using UnityEngine.Networking;

/// <summary>
/// Yoldas: adds a local diary, persistent memory, Turkish voice (Emel), proactive speech,
/// microphone chat, screen reading, desktop awareness and reminders to Mate Engine.
/// Boots itself after the scene loads, so no prefab or scene changes are needed.
/// Toggle the panel with F7. Data stays under LocalLow/Shinymoon/MateEngineX.
/// </summary>
public partial class MateCompanionExtras : MonoBehaviour
{
    [Serializable]
    public class DiaryEntry
    {
        public string time;
        public string user;
        public string mate;
        public string note;
    }

    [Serializable]
    public class ReminderItem
    {
        public string id;
        public string due;
        public string text;
    }

    [Serializable]
    public class SaveData
    {
        public int version = 3;
        public List<string> memories = new List<string>();
        public List<DiaryEntry> diary = new List<DiaryEntry>();
        public string persona = "";
        public bool proactiveEnabled = false;
        public int proactiveMinutes = 15;
        // Stroll / idle wandering (idea from DesktopCompanion): delegates to AvatarLocomotionController.
        public bool strollOverride = false;
        public bool strollEnabled = false;
        public float strollPauseSeconds = 10f;
        // New in v2/v3
        public bool autoLearnEnabled = true;
        public bool bargeInEnabled = true;
        public List<ReminderItem> reminders = new List<ReminderItem>();
        public int pendingLearn = 0;
    }

    [Header("Panel")]
    public KeyCode panelKey = KeyCode.F7;

    [Header("Voice (Emel / pocket-tts)")]
    public bool speakReplies = true;
    [Range(0f, 1f)] public float volume = 1f;
    // "emel": Turkish Emel voice through the edge-tts helper (needs internet).
    // "pocket": local pocket-tts server (offline, English phonetics).
    public string ttsEngine = "emel";
    public string emelVoice = "tr-TR-EmelNeural";
    // Optional: full path to python.exe that has edge-tts installed.
    public string edgeTtsPython = "";
    public string ttsServerUrl = "http://127.0.0.1:8791";
    public string ttsVoice = "alba";
    // Optional: full path to pocket-tts.exe. When empty it is searched next to the game and in AppData.
    public string ttsExecutable = "";
    // Optional: name of the microphone Unity should use; empty = system default.
    public string micDeviceName = "";
    [Range(0.01f, 0.5f)] public float bargeInThreshold = 0.07f;
    public KeyCode talkKey = KeyCode.F6;
    public KeyCode screenKey = KeyCode.F11;

    [Header("Chat quality")]
    public float chatTemperature = 0.7f;
    public float chatTopP = 0.95f;
    public float chatRepeatPenalty = 1.15f;
    public int chatMaxTokens = 160;

    [Header("Memory")]
    public int maxDiaryLinesInPrompt = 10;
    public int maxMemoriesInPrompt = 40;

    const string MemoryHeader = "### Kalici hafiza (kullanici hakkinda)";
    const string DiaryHeader = "### Gunluk ozeti (en yeni kayitlar)";
    const string PersonaHeader = "### Karakter (kisilik)";
    const string DesktopHeader = "### Masaustu bilgileri (gercek zamanli, yalnizca gerektiginde kullan)";
    const string ScreenHeader = "### Kullanicinin ekrani (az once ekran goruntusunden okundu)";
    const string ProactivePrompt = "Kullanıcı bir süredir sessiz. Ona tek bir kısa, sıcak Türkçe cümleyle kendiliğinden seslen; soru sorabilirsin. Örnek: 'Biraz sessizsin, iyi misin?'";
    const string DefaultPersona = "Sıcak, samimi, hafif esprili ve kısa konuşan bir yol arkadaşı.";
    const string FileName = "companion_extras.json";

    // The scene's original prompt is an English anime-girl persona. For fluent Turkish replies with a small
    // local model we replace it with this short Turkish system prompt, rules and two example turns.
    const string TurkishSystemPrompt = @"Sen kullanıcıyla Türkçe konuşan sıcak, kısa ve doğal bir yol arkadaşısın. Adın Yoldaş.

Kurallar:
- Her zaman akıcı, doğal ve dilbilgisi doğru Türkçe konuş. Kullanıcı başka bir dilde yazarsa o dilde cevap ver.
- Kısa cevap ver: çoğunlukla 1-2 cümle, en fazla 3 cümle. Gereksiz uzatma.
- Kendini yapay zeka, model ya da asistan olarak tanıtma; bir arkadaş gibi samimi, sıcak ve saygılı konuş.
- Kullanıcının söylediklerini aynen tekrar etme, aynı cümleyi veya kelimeyi döngüye gibi tekrarlama, İngilizce kelimeler karıştırma.
- Gerekmedikçe listeler, başlıklar, markdown ya da emoji kullanma; düz konuşma cümleleriyle yaz.
- Kullanıcı bir soru sorarsa doğrudan ve net cevap ver. Bilmediğin bir şeyi uydurma.
- Sana masaüstü bilgileri, hafıza notları ya da ekran metni verilmişse bunları yalnızca gerektiğinde doğal biçimde kullan; kullanıcı sormadıkça sayma.

Örnek konuşmalar:
Kullanıcı: Merhaba, nasılsın?
Yoldaş: Merhaba! İyiyim, teşekkür ederim. Sen nasılsın?
Kullanıcı: Bugün çok yoruldum.
Yoldaş: Seni anlıyorum, zor bir gün geçmiş. Biraz dinlenmeye vaktin var mı?
Kullanıcı: Bana kısa bir şiir yazar mısın?
Yoldaş: Elbette, kısa bir şiir: Sabah güneşi pencerede, için ısıtsın diye. Umut dolsun her yere, gülümse bugün diye.";

    const string LearnPrompt = @"Aşağıda son sohbetlerden günlük kayıtları var. Bu kayıtlardan SADECE KULLANICI hakkında kalıcı ve önemli bilgileri çıkar: adı, sevdikleri, sevmedikleri, yakınları, evcil hayvanı, işi ya da okulu, önemli planları, alışkanlıkları, tercihleri. Her bilgi tek bir kısa Türkçe cümle olsun ve '- ' ile başlasın. En fazla 4 madde yaz. SADECE maddeleri yaz; giriş cümlesi, başlık ya da açıklama ekleme. Bilgi yoksa sadece YOK yaz. Tahmin ve yorum ekleme.

Günlük:
";

    SaveData data = new SaveData();
    LLMCharacter mate;
    string basePrompt;
    int seenChatCount = -1;
    bool showPanel;
    bool loaded;
    Rect windowRect = new Rect(40, 8, 580, 860);
    Vector2 scroll;
    string memoryDraft = "";
    string noteDraft = "";
    string personaDraft = "";
    string proactiveDraft = "";
    string strollDraft = "";
    string reminderTextDraft = "";
    string reminderMinutesDraft = "5";
    bool proactiveEnabled;
    bool proactiveBusy;
    float lastActivityAt;
    float nextProactiveAt;
    float nextReminderCheckAt;

    string voiceStatus = "Mikrofon: F6 basili tut, konus, birak.";
    string screenStatus = "Ekran: F11 ya da asagidaki dugme.";
    string memoryStatus = "";
    string autostartStatus = "";
    bool autostartOn;

    // Chat quality / chat bridge
    bool samplingApplied;
    ChatBot chatBot;
    FieldInfo chatBotBusyField;
    FieldInfo chatBotInputBubbleField;
    MethodInfo chatBotAddBubbleMethod;
    FieldInfo chatBotLayoutDirtyField;
    bool memoryBusy;
    float memoryNextTryAt;
    bool screenBusy;
    bool screenAwaitingReply;

    AvatarLocomotionController stroller;
    bool strollApplied;
    float strollFindAt;

    AudioSource audioSource;
    Coroutine speechRoutine;
    System.Diagnostics.Process ttsProcess;
    float ttsRetryAt;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Bootstrap()
    {
        var go = new GameObject("Mate Companion Extras");
        DontDestroyOnLoad(go);
        go.AddComponent<MateCompanionExtras>();
    }

    void Awake()
    {
        Load();
        loaded = true;
        proactiveEnabled = data.proactiveEnabled;
        personaDraft = data.persona ?? "";
        proactiveDraft = Mathf.Clamp(data.proactiveMinutes, 1, 240).ToString();
        strollDraft = Mathf.Clamp(data.strollPauseSeconds, 1f, 60f).ToString("0");
        lastActivityAt = Time.realtimeSinceStartup;
        nextProactiveAt = 0f;
        audioSource = gameObject.AddComponent<AudioSource>();
        audioSource.playOnAwake = false;
        audioSource.loop = false;
        audioSource.volume = Mathf.Clamp01(volume);
        autostartStatus = IsAutostartEnabled() ? "Acik" : "Kapali";
        try { debugVoice = Environment.GetEnvironmentVariable("MATE_VOICE_DEBUG") == "1"; } catch { debugVoice = false; }
        try
        {
            // Optional overrides for machines with several microphones (or for testing with a loopback device).
            string envMic = Environment.GetEnvironmentVariable("MATE_MIC_DEVICE");
            if (!string.IsNullOrEmpty(envMic)) micDeviceName = envMic;
        }
        catch { /* ignore */ }
        Debug.Log("[Mate Companion] loaded, memories=" + data.memories.Count + ", diary=" + data.diary.Count + ", proactive=" + data.proactiveEnabled + ", reminders=" + data.reminders.Count + ", autoLearn=" + data.autoLearnEnabled);
    }

    void Start()
    {
        // Helper runs local speech recognition, screen OCR and desktop info. It is optional: if it is
        // missing the companion still chats, speaks and keeps its diary.
        StartCoroutine(EnsureHelperRoutine());
        InitAutostartState();
    }

    void Update()
    {
        if (mate == null)
        {
            mate = FindCompanionLLM();
            if (mate != null && basePrompt == null)
            {
                // The scene leaves the chat role names empty, which produces broken prompts ("<|start_header_id|><|end_header_id|>").
                // LLMCharacter defaults are "user" and "assistant"; restore them when empty and start with a clean history.
                bool namesFixed = false;
                if (string.IsNullOrEmpty(mate.playerName)) { mate.playerName = "user"; namesFixed = true; }
                if (string.IsNullOrEmpty(mate.AIName)) { mate.AIName = "assistant"; namesFixed = true; }
                if (namesFixed)
                {
                    Debug.Log("[Mate Companion] LLM sohbet rolleri bos oldugu icin varsayilanlarla dolduruldu (user/assistant).");
                    mate.SetPrompt(mate.prompt ?? "", true);
                }
                basePrompt = mate.prompt ?? "";
                seenChatCount = mate.chat != null ? mate.chat.Count : 0;
                lastActivityAt = Time.realtimeSinceStartup;
                ApplySamplingProfile();
                ApplyMemoryToPrompt();
            }
        }

        if (mate != null) WatchChat();

        if (stroller == null && Time.realtimeSinceStartup >= strollFindAt)
        {
            strollFindAt = Time.realtimeSinceStartup + 2f;
            stroller = FindFirstObjectByType<AvatarLocomotionController>();
            if (stroller != null && !strollApplied)
            {
                strollApplied = true;
                if (data.strollOverride) ApplyStroll();
            }
        }

        if (mate != null && proactiveEnabled && !proactiveBusy && speechRoutine == null && !screenBusy && !screenAwaitingReply && !memoryBusy && Time.realtimeSinceStartup >= nextProactiveAt && !IsChatBusy())
        {
            bool audioBusy = audioSource != null && audioSource.isPlaying;
            float idleSeconds = Mathf.Max(1, data.proactiveMinutes) * 60f;
            if (!audioBusy && Time.realtimeSinceStartup - lastActivityAt >= idleSeconds)
            {
                nextProactiveAt = Time.realtimeSinceStartup + 60f;
                proactiveBusy = true;
                StartCoroutine(ProactiveRoutine());
            }
        }

        // Automatic memory extraction from the diary, a few entries at a time.
        if (mate != null && loaded && data.autoLearnEnabled && data.pendingLearn >= 4 && !memoryBusy && !proactiveBusy && !screenBusy && !screenAwaitingReply && Time.realtimeSinceStartup >= memoryNextTryAt && !IsChatBusy())
        {
            StartCoroutine(MemoryLearnRoutine());
        }

        UpdateDesktopInfo();
        UpdateReminders();
        UpdateVoice(); // microphone push-to-talk + barge-in (MateCompanionVoice.cs)

        if (Input.GetKeyDown(panelKey))
        {
            showPanel = !showPanel;
            Debug.Log("[Mate Companion] panel=" + showPanel);
        }

        if (Input.GetKeyDown(KeyCode.F9)) TestVoice();
        if (Input.GetKeyDown(KeyCode.F10)) SpeakNow();
        if (Input.GetKeyDown(screenKey)) AskAboutScreen();
    }

    LLMCharacter FindCompanionLLM()
    {
        var found = FindFirstObjectByType<LLMCharacter>();
        if (found != null) return found;

        // The chat object can start disabled until its window is opened. Find it anyway.
        var all = Resources.FindObjectsOfTypeAll<LLMCharacter>();
        for (int i = 0; i < all.Length; i++)
        {
            var candidate = all[i];
            if (candidate == null) continue;
            var go = candidate.gameObject;
            if (!go.scene.IsValid()) continue;

            bool wasActive = go.activeInHierarchy;
            if (!wasActive)
            {
                var chain = new List<GameObject>();
                for (Transform t = go.transform; t != null; t = t.parent) chain.Add(t.gameObject);
                for (int k = chain.Count - 1; k >= 0; k--)
                    if (!chain[k].activeSelf) chain[k].SetActive(true);
            }
            Debug.Log("[Mate Companion] LLMCharacter bulundu: " + go.name + ", onceki aktif=" + wasActive + ", simdi aktif=" + go.activeInHierarchy);
            return candidate;
        }
        return null;
    }

    void OnApplicationQuit()
    {
        StopSpeaking();
        StopMicrophone();
        try { if (ttsProcess != null && !ttsProcess.HasExited) ttsProcess.Kill(); }
        catch { /* process may already be gone */ }
        StopOwnedHelper();
    }

    void OnDestroy()
    {
        StopSpeaking();
        StopMicrophone();
    }

    // ---------- chat quality (system prompt, sampling, reply cleanup) ----------

    void ApplySamplingProfile()
    {
        if (mate == null || samplingApplied) return;
        samplingApplied = true;
        // The scene shipped English-anime sampling: mirostat 2 with a very low temperature. With small models
        // that causes loops and mixed-language output, so use plain, moderately warm sampling instead.
        mate.mirostat = 0;
        mate.temperature = Mathf.Clamp(chatTemperature, 0.2f, 1.2f);
        mate.topP = Mathf.Clamp(chatTopP, 0.5f, 1f);
        mate.topK = 40;
        mate.minP = 0.05f;
        mate.repeatPenalty = Mathf.Clamp(chatRepeatPenalty, 1f, 1.5f);
        mate.presencePenalty = 0.2f;
        mate.frequencyPenalty = 0.2f;
        mate.typicalP = 0.95f;
        mate.repeatLastN = 128;
        if (mate.numPredict < 0 || mate.numPredict > chatMaxTokens) mate.numPredict = Mathf.Max(48, chatMaxTokens);
        Debug.Log("[Mate Companion] Orneklem ayarlari uygulandi: mirostat=" + mate.mirostat + ", sicaklik=" + mate.temperature.ToString("0.00") + ", topP=" + mate.topP.ToString("0.00") + ", repeat=" + mate.repeatPenalty.ToString("0.00") + ", numPredict=" + mate.numPredict);
    }

    // ---------- chat watching ----------

    void WatchChat()
    {
        var chat = mate.chat;
        if (chat == null) return;

        if (seenChatCount < 0 || chat.Count < seenChatCount) seenChatCount = chat.Count;
        if (chat.Count == seenChatCount) return;

        bool anyReply = false;
        for (int i = seenChatCount; i < chat.Count; i++)
        {
            if (chat[i].role != mate.AIName) continue;

            string userText = "";
            for (int j = i - 1; j >= 0; j--)
            {
                if (chat[j].role == mate.playerName) { userText = chat[j].content; break; }
                if (chat[j].role == mate.AIName) break;
            }

            string note = "";
            bool proactive = userText == ProactivePrompt;
            if (proactive) { userText = ""; note = "Kendiliginden"; }

            string raw = chat[i].content ?? "";
            string cleaned = CleanReply(raw);
            if (cleaned.Length == 0) cleaned = "Seni dinliyorum.";
            if (cleaned != raw)
            {
                // Rewrite the stored assistant turn too, so the chat history that feeds the next request
                // stays clean (no markdown stars, emoji or looped sentences).
                chat[i] = new ChatMessage { role = chat[i].role, content = cleaned };
            }

            data.diary.Insert(0, new DiaryEntry
            {
                time = DateTime.Now.ToString("yyyy-MM-dd HH:mm"),
                user = userText,
                mate = cleaned,
                note = note
            });
            if (data.diary.Count > 300) data.diary.RemoveRange(300, data.diary.Count - 300);
            if (!proactive && userText != null && userText.Trim().Length > 0) data.pendingLearn++;
            Debug.Log("[Mate Companion] Sohbet yaniti yakalandi (" + cleaned.Length + " karakter), gunluge yazildi ve seslendiriliyor." + (cleaned != raw ? " [yanit temizlendi]" : ""));

            Speak(cleaned);
            anyReply = true;
        }

        seenChatCount = chat.Count;
        lastActivityAt = Time.realtimeSinceStartup;
        if (anyReply)
        {
            if (screenAwaitingReply)
            {
                screenAwaitingReply = false;
                screenContext = "";
                screenStatus = "Ekran yaniti alindi.";
                ApplyMemoryToPrompt();
            }
            Save();
        }
    }

    // ---------- prompt memory ----------

    void ApplyMemoryToPrompt()
    {
        if (mate == null) return;

        var sb = new StringBuilder(TurkishSystemPrompt.Length + 1024);
        sb.Append(TurkishSystemPrompt);
        string persona = (data.persona ?? "").Trim();
        if (persona.Length == 0) persona = DefaultPersona;
        sb.Append("\n\n").Append(PersonaHeader).Append('\n').Append(persona);

        int memCount = Mathf.Min(data.memories.Count, maxMemoriesInPrompt);
        if (memCount > 0)
        {
            sb.Append("\n\n").Append(MemoryHeader).Append('\n');
            for (int i = 0; i < memCount; i++) sb.Append("- ").Append(Regex.Replace(data.memories[i] ?? "", @"^[-–—•]\s*", "")).Append('\n');
        }

        if (!string.IsNullOrEmpty(desktopContext))
        {
            sb.Append("\n").Append(DesktopHeader).Append('\n').Append(desktopContext).Append('\n');
        }

        if (!string.IsNullOrEmpty(screenContext))
        {
            sb.Append("\n").Append(ScreenHeader).Append('\n').Append(screenContext).Append('\n');
        }

        int diaryCount = Mathf.Min(data.diary.Count, maxDiaryLinesInPrompt);
        if (diaryCount > 0)
        {
            sb.Append('\n').Append(DiaryHeader).Append('\n');
            for (int i = 0; i < diaryCount; i++)
            {
                var e = data.diary[i];
                string line = string.IsNullOrEmpty(e.mate) ? e.note : (e.user + " -> " + e.mate);
                if (string.IsNullOrEmpty(line)) line = e.note;
                sb.Append("- ").Append(e.time).Append(": ").Append(Shorten(line, 200)).Append('\n');
            }
        }

        try
        {
            if (mate.chat != null && mate.chat.Count > 0) mate.SetPrompt(sb.ToString(), false);
            else mate.prompt = sb.ToString();
        }
        catch (Exception e)
        {
            Debug.LogWarning("[Mate Companion] Could not apply memory to prompt: " + e.Message);
        }
    }

    // ---------- helpers for chatting through the on-screen ChatBot (so bubbles appear) ----------

    void CacheChatBotReflection()
    {
        if (chatBot == null) chatBot = FindFirstObjectByType<ChatBot>();
        if (chatBot == null) return;
        if (chatBotBusyField == null) chatBotBusyField = typeof(ChatBot).GetField("blockInput", BindingFlags.NonPublic | BindingFlags.Instance);
        if (chatBotInputBubbleField == null) chatBotInputBubbleField = typeof(ChatBot).GetField("inputBubble", BindingFlags.NonPublic | BindingFlags.Instance);
        if (chatBotAddBubbleMethod == null) chatBotAddBubbleMethod = typeof(ChatBot).GetMethod("AddBubble", BindingFlags.NonPublic | BindingFlags.Instance);
        if (chatBotLayoutDirtyField == null) chatBotLayoutDirtyField = typeof(ChatBot).GetField("layoutDirty", BindingFlags.NonPublic | BindingFlags.Instance);
    }

    bool IsChatBusy()
    {
        CacheChatBotReflection();
        if (chatBot == null || chatBotBusyField == null) return false;
        try { return (bool)chatBotBusyField.GetValue(chatBot); }
        catch { return false; }
    }

    /// <summary>
    /// Sends a message through Mate Engine's own ChatBot: creates the user and AI speech bubbles and streams
    /// the answer into the AI bubble, so voice/screen questions look like normal chat. This mirrors
    /// ChatBot.onInputFieldSubmit without its input-field reactivation (in the built player that threw a
    /// NullReferenceException when the hidden caret object was missing). Falls back to a direct LLM call.
    /// </summary>
    bool SendMessageToChat(string text)
    {
        if (mate == null || string.IsNullOrWhiteSpace(text)) return false;
        CacheChatBotReflection();
        if (chatBot != null && chatBotAddBubbleMethod != null)
        {
            try
            {
                if (chatBotBusyField != null && (bool)chatBotBusyField.GetValue(chatBot))
                {
                    Debug.Log("[Mate Companion] Sohbet su an mesgul; mesaj gonderilemedi: " + Shorten(text, 40));
                    return false;
                }
                object playerBubble = chatBotAddBubbleMethod.Invoke(chatBot, new object[] { text, true });
                object aiBubble = chatBotAddBubbleMethod.Invoke(chatBot, new object[] { "...", false });
                if (playerBubble == null || aiBubble == null) throw new InvalidOperationException("ChatBot baloncugu olusturulamadi.");
                if (chatBotBusyField != null) chatBotBusyField.SetValue(chatBot, true);

                try
                {
                    object inputBubble = chatBotInputBubbleField != null ? chatBotInputBubbleField.GetValue(chatBot) : null;
                    if (inputBubble != null)
                    {
                        var clear = inputBubble.GetType().GetMethod("SetText", new[] { typeof(string) });
                        if (clear != null) clear.Invoke(inputBubble, new object[] { "" });
                    }
                }
                catch { /* clearing the old draft is optional */ }

                Type bubbleType = aiBubble.GetType();
                MethodInfo bubbleSetText = bubbleType.GetMethod("SetText", new[] { typeof(string) });
                MethodInfo bubbleGetText = bubbleType.GetMethod("GetText", Type.EmptyTypes);

                Callback<string> onPartial = (string partial) =>
                {
                    try
                    {
                        if (bubbleSetText != null) bubbleSetText.Invoke(aiBubble, new object[] { partial ?? "" });
                        if (chatBotLayoutDirtyField != null) chatBotLayoutDirtyField.SetValue(chatBot, true);
                    }
                    catch { /* a bubble refresh must never break the reply */ }
                };
                EmptyCallback onDone = () =>
                {
                    try
                    {
                        if (bubbleSetText != null && bubbleGetText != null)
                            bubbleSetText.Invoke(aiBubble, new object[] { ((string)bubbleGetText.Invoke(aiBubble, null)) ?? "" });
                        if (chatBotLayoutDirtyField != null) chatBotLayoutDirtyField.SetValue(chatBot, true);
                    }
                    catch { }
                    try
                    {
                        var allow = typeof(ChatBot).GetMethod("AllowInput", BindingFlags.Public | BindingFlags.Instance);
                        if (allow != null) allow.Invoke(chatBot, null);
                    }
                    catch { }
                };

                _ = mate.Chat(text, onPartial, onDone, true);
                Debug.Log("[Mate Companion] Mesaj sohbet baloncugu ile gonderildi: " + Shorten(text, 60));
                return true;
            }
            catch (Exception e)
            {
                Exception root = (e is TargetInvocationException && e.InnerException != null) ? e.InnerException : e;
                Debug.LogWarning("[Mate Companion] ChatBot baloncugu kullanilamadi, dogrudan LLM'e gonderilecek: " + root.Message + " @ " + Shorten((root.StackTrace ?? "").Replace("\n", " | "), 300));
                try { if (chatBotBusyField != null && chatBot != null) chatBotBusyField.SetValue(chatBot, false); } catch { }
            }
        }
        _ = mate.Chat(text, null, null, true);
        Debug.Log("[Mate Companion] Mesaj dogrudan LLM'e gonderildi: " + Shorten(text, 60));
        return true;
    }

    // ---------- proactive speaking ----------

    void SpeakNow()
    {
        if (mate == null || proactiveBusy)
        {
            Debug.Log("[Mate Companion] Simdi konus: LLM hazir degil veya zaten konusuluyor.");
            return;
        }
        // One LLM request at a time keeps the local model stable and replies in order.
        if (IsChatBusy() || memoryBusy || screenBusy || screenAwaitingReply)
        {
            Debug.Log("[Mate Companion] Simdi konus: sohbet su an mesgul, biraz sonra tekrar dene.");
            return;
        }
        proactiveBusy = true;
        StartCoroutine(ProactiveRoutine());
    }

    IEnumerator ProactiveRoutine()
    {
        if (mate == null)
        {
            proactiveBusy = false;
            yield break;
        }

        Debug.Log("[Mate Companion] Kendiliginden konusma baslatildi.");
        // Keep unprompted messages very short by capping tokens for this request only.
        int originalPredict = mate.numPredict;
        const int maxProactiveTokens = 96;
        if (originalPredict < 0 || originalPredict > maxProactiveTokens) mate.numPredict = maxProactiveTokens;

        var task = mate.Chat(ProactivePrompt, null, null, true);
        float deadline = Time.realtimeSinceStartup + 120f;
        while (!task.IsCompleted && Time.realtimeSinceStartup < deadline) yield return null;

        if (!task.IsCompleted)
        {
            Debug.LogWarning("[Mate Companion] Kendiliginden konusma zaman asimina ugradi.");
            mate.numPredict = originalPredict;
            proactiveBusy = false;
            lastActivityAt = Time.realtimeSinceStartup;
            yield break;
        }
        mate.numPredict = originalPredict;

        if (task.IsFaulted || task.IsCanceled)
        {
            Debug.LogWarning("[Mate Companion] Kendiliginden konusma istegi tamamlanamadi.");
            proactiveBusy = false;
            lastActivityAt = Time.realtimeSinceStartup;
            yield break;
        }

        string reply = task.Result;
        lastActivityAt = Time.realtimeSinceStartup;
        proactiveBusy = false;
        Debug.Log("[Mate Companion] Kendiliginden konusma yaniti alindi: " + (reply != null ? reply.Length : 0) + " karakter. Yanit sohbet listesine eklendi; WatchChat gunluge yazip seslendirecek.");
    }

    // ---------- automatic memory extraction from the diary ----------

    void StartLearningNow()
    {
        if (memoryBusy) return;
        if (mate == null) { memoryStatus = "LLM hazir degil."; return; }
        if (IsChatBusy() || proactiveBusy || screenBusy || screenAwaitingReply) { memoryStatus = "Sohbet mesgul; birazdan tekrar dene."; return; }
        StartCoroutine(MemoryLearnRoutine());
    }

    IEnumerator MemoryLearnRoutine()
    {
        if (memoryBusy || mate == null) yield break;
        memoryBusy = true;
        memoryStatus = "Gunlukten ogreniliyor...";
        Debug.Log("[Mate Companion] Gunlukten hafiza cikarimi baslatildi.");

        var sb = new StringBuilder();
        int count = Mathf.Min(data.diary.Count, 12);
        for (int i = 0; i < count; i++)
        {
            var e = data.diary[i];
            sb.Append("- ").Append(e.time).Append(": ");
            if (!string.IsNullOrEmpty(e.note)) sb.Append('[').Append(Shorten(e.note, 40)).Append("] ");
            if (!string.IsNullOrEmpty(e.user)) sb.Append("Kullanici: ").Append(Shorten(e.user, 160)).Append(' ');
            if (!string.IsNullOrEmpty(e.mate)) sb.Append("Yoldas: ").Append(Shorten(e.mate, 160));
            sb.Append('\n');
        }
        if (data.diary.Count == 0) sb.Append("(gunluk bos)\n");

        int originalPredict = mate.numPredict;
        float originalTemp = mate.temperature;
        mate.numPredict = 96;
        mate.temperature = 0.3f;

        var task = mate.Chat(LearnPrompt + sb.ToString(), null, null, false);
        float deadline = Time.realtimeSinceStartup + 110f;
        while (!task.IsCompleted && Time.realtimeSinceStartup < deadline) yield return null;

        mate.numPredict = originalPredict;
        mate.temperature = originalTemp;
        data.pendingLearn = 0;
        memoryBusy = false;
        memoryNextTryAt = Time.realtimeSinceStartup + 90f;

        if (!task.IsCompleted || task.IsFaulted || task.IsCanceled)
        {
            Debug.LogWarning("[Mate Companion] Hafiza cikarimi tamamlanamadi veya zaman asimina ugradi.");
            memoryStatus = "Ogrenme tamamlanamadi; biraz sonra yeniden denenecek.";
            Save();
            yield break;
        }

        string raw = task.Result ?? "";
        var added = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var existing in data.memories) seen.Add(NormalizeForCompare(existing));

        string[] lines = raw.Replace("\r", "\n").Split('\n');
        foreach (string rawLine in lines)
        {
            string line = rawLine.Trim();
            if (line.Length == 0) continue;
            if (line.StartsWith("```")) continue;
            line = Regex.Replace(line, @"^\s*(?:[-*•]|\d+[\.\)])\s*", "");
            line = StripMarkdownAndSymbols(line).Trim();
            // Bullets wrapped in bold ("**- bilgi**") leave their dash behind after markdown is stripped.
            line = Regex.Replace(line, @"^[-–—•:]\s*", "").Trim();
            line = line.Trim('"', '\'');
            if (line.Length < 6 || line.Length > 180) continue;
            // Ignore chatty preambles some models put before the list ("İşte günlük kayıtlarından çıkarılan bilgiler:").
            if (line.EndsWith(":")) continue;
            string lowLine = line.ToLower(new CultureInfo("tr-TR"));
            if (lowLine.StartsWith("işte") || lowLine.StartsWith("iste ") || lowLine.Contains("günlük kayıt") || lowLine.Contains("gunluk kayit") || lowLine.Contains("çıkarılan") || lowLine.Contains("cikarilan") || lowLine.Contains("kalıcı bilgi") || lowLine.Contains("kalici bilgi") || lowLine.Contains("aşağıdaki") || lowLine.Contains("asagidaki") || lowLine.StartsWith("günlük:") || lowLine.StartsWith("gunluk:")) continue;
            string upper = line.ToUpper(new CultureInfo("tr-TR"));
            if (upper == "YOK" || upper.Contains("BILGI YOK") || upper.Contains("BİLGİ YOK") || upper.StartsWith("GUNLUK") || upper.StartsWith("GÜNLÜK")) continue;
            if (line.StartsWith("Kullanici:", StringComparison.OrdinalIgnoreCase) || line.StartsWith("Yoldas:", StringComparison.OrdinalIgnoreCase)) continue;
            string norm = NormalizeForCompare(line);
            if (norm.Length < 6 || seen.Contains(norm)) continue;
            // Skip near-duplicates of an existing memory (one contains the other).
            bool duplicate = false;
            foreach (var existing in data.memories)
            {
                string en = NormalizeForCompare(existing);
                if (en.Contains(norm) || norm.Contains(en)) { duplicate = true; break; }
            }
            if (duplicate) continue;
            seen.Add(norm);
            added.Add(line);
            if (added.Count >= 4) break;
        }

        if (added.Count > 0)
        {
            foreach (var a in added) data.memories.Add(a);
            if (data.memories.Count > 200) data.memories.RemoveRange(200, data.memories.Count - 200);
            ApplyMemoryToPrompt();
            memoryStatus = "Gunlukten " + added.Count + " yeni not ogrenildi.";
            Debug.Log("[Mate Companion] Gunlukten hafizaya " + added.Count + " not eklendi: " + string.Join(" | ", added.ToArray()));
        }
        else
        {
            memoryStatus = "Yeni kalici bilgi bulunamadi.";
            Debug.Log("[Mate Companion] Gunlukten hafiza cikarimi: yeni not yok. Model yaniti: " + Shorten(raw.Replace("\n", " "), 160));
        }
        Save();
    }

    static string NormalizeForCompare(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        string lower = s.ToLower(new CultureInfo("tr-TR"));
        var sb = new StringBuilder(lower.Length);
        foreach (char c in lower) if (char.IsLetterOrDigit(c)) sb.Append(c);
        return sb.ToString();
    }

    // ---------- reminders ----------

    void AddReminderFromPanel()
    {
        string text = (reminderTextDraft ?? "").Trim();
        if (text.Length == 0) { memoryStatus = "Hatirlatma metni bos."; return; }
        int minutes;
        if (!int.TryParse((reminderMinutesDraft ?? "").Trim(), out minutes) || minutes < 1) minutes = 5;
        minutes = Mathf.Clamp(minutes, 1, 10080);
        DateTime due = DateTime.Now.AddMinutes(minutes);
        data.reminders.Add(new ReminderItem
        {
            id = Guid.NewGuid().ToString("N"),
            due = due.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
            text = Shorten(text, 160)
        });
        reminderTextDraft = "";
        Save();
        Debug.Log("[Mate Companion] Hatirlatici eklendi: " + minutes + " dk sonra (" + due.ToString("HH:mm") + ") - " + text);
        voiceStatus = "Hatırlatıcı eklendi: " + minutes + " dk sonra (" + due.ToString("HH:mm") + ").";
    }

    void UpdateReminders()
    {
        if (Time.realtimeSinceStartup < nextReminderCheckAt) return;
        nextReminderCheckAt = Time.realtimeSinceStartup + 1f;
        if (data.reminders == null || data.reminders.Count == 0) return;
        bool changed = false;
        for (int i = data.reminders.Count - 1; i >= 0; i--)
        {
            DateTime due;
            bool parsed = DateTime.TryParseExact(data.reminders[i].due ?? "", "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out due);
            if (!parsed || due <= DateTime.Now)
            {
                var r = data.reminders[i];
                data.reminders.RemoveAt(i);
                changed = true;
                FireReminder(r);
            }
        }
        if (changed) Save();
    }

    void FireReminder(ReminderItem r)
    {
        string text = r != null ? (r.text ?? "") : "";
        Debug.Log("[Mate Companion] Hatirlatici zamani geldi: " + text);
        data.diary.Insert(0, new DiaryEntry
        {
            time = DateTime.Now.ToString("yyyy-MM-dd HH:mm"),
            user = "",
            mate = "",
            note = "Hatirlatma: " + text
        });
        if (data.diary.Count > 300) data.diary.RemoveRange(300, data.diary.Count - 300);
        Save();
        if (speakReplies && !string.IsNullOrWhiteSpace(text))
        {
            StopSpeaking();
            StartSpeaking(CleanForSpeech("Küçük bir hatırlatmam var: " + text));
        }
    }

    // ---------- idle stroll (idea from DesktopCompanion) ----------
    // DesktopCompanion's characters walk to a random spot, pause, then walk again.
    // Mate Engine's AvatarLocomotionController already moves the avatar window the same way,
    // so we expose it in the companion panel instead of copying any DesktopCompanion code.

    void ApplyStroll()
    {
        if (stroller == null) return;
        stroller.EnableLocomotion = data.strollEnabled;
        stroller.Randomizer = Mathf.Clamp(data.strollPauseSeconds, 1f, 60f);
        Debug.Log("[Mate Companion] Gezinti ayarlari uygulandi: acik=" + data.strollEnabled + ", mola=" + data.strollPauseSeconds.ToString("0") + " sn");
    }

    void TriggerStrollNow()
    {
        if (stroller == null)
        {
            Debug.Log("[Mate Companion] Gezinti: AvatarLocomotionController bulunamadi.");
            return;
        }
        data.strollOverride = true;
        data.strollEnabled = true;
        ApplyStroll();
        stroller.DebugTriggerWalkNow = true;
        Debug.Log("[Mate Companion] Gezinti: simdi yuru tetiklendi.");
        Save();
    }

    // ---------- text to speech (Emel via edge-tts, pocket-tts fallback) ----------

    void Speak(string text)
    {
        if (!speakReplies || string.IsNullOrWhiteSpace(text)) return;
        StopSpeaking();
        StartSpeaking(CleanForSpeech(text));
    }

    void TestVoice()
    {
        StopSpeaking();
        StartSpeaking(CleanForSpeech("Merhaba! Ben senin yoldaşınım. Sesimi böyle duyacaksın."));
    }

    void StartSpeaking(string clean)
    {
        if (string.IsNullOrWhiteSpace(clean)) return;
        if (string.Equals(ttsEngine, "emel", StringComparison.OrdinalIgnoreCase))
            speechRoutine = StartCoroutine(SpeakEmelRoutine(clean));
        else
            speechRoutine = StartCoroutine(SpeakPocketRoutine(clean));
    }

    IEnumerator SpeakEmelRoutine(string text)
    {
        string python = ResolvePython();
        if (python == null)
        {
            Debug.LogWarning("[Mate Companion] edge-tts icin python bulunamadi, pocket-tts'e geciliyor.");
            speechRoutine = StartCoroutine(SpeakPocketRoutine(text));
            yield break;
        }

        string dir = Path.Combine(Application.temporaryCachePath, "mate_emel");
        string textPath = Path.Combine(dir, "text.txt");
        string mediaPath = Path.Combine(dir, "voice.mp3");
        try
        {
            Directory.CreateDirectory(dir);
            if (File.Exists(mediaPath)) File.Delete(mediaPath);
            File.WriteAllText(textPath, text, Encoding.UTF8);
        }
        catch (Exception e)
        {
            Debug.LogWarning("[Mate Companion] Emel gecici dosyalari yazilamadi: " + e.Message);
            speechRoutine = null;
            yield break;
        }

        System.Diagnostics.Process edgeProcess = null;
        try
        {
            string voice = string.IsNullOrEmpty(emelVoice) ? "tr-TR-EmelNeural" : emelVoice;
            var psi = new System.Diagnostics.ProcessStartInfo
            {
                FileName = python,
                Arguments = "-m edge_tts --voice " + voice + " --file \"" + textPath + "\" --write-media \"" + mediaPath + "\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = dir
            };
            edgeProcess = System.Diagnostics.Process.Start(psi);
        }
        catch (Exception e)
        {
            Debug.LogWarning("[Mate Companion] Emel sesi baslatilamadi: " + e.Message);
        }

        if (edgeProcess == null)
        {
            speechRoutine = StartCoroutine(SpeakPocketRoutine(text));
            yield break;
        }

        float deadline = Time.realtimeSinceStartup + 45f;
        while (Time.realtimeSinceStartup < deadline)
        {
            bool exited = false;
            try { exited = edgeProcess.HasExited; } catch { exited = true; }
            if (exited) break;
            yield return null;
        }

        bool ok = false;
        try
        {
            if (!edgeProcess.HasExited) edgeProcess.Kill();
            else ok = edgeProcess.ExitCode == 0;
        }
        catch { /* process may already be gone */ }
        try { edgeProcess.Dispose(); } catch { }

        if (!ok || !File.Exists(mediaPath) || new FileInfo(mediaPath).Length == 0)
        {
            Debug.LogWarning("[Mate Companion] Emel sesi uretilemedi, pocket-tts deneniyor.");
            speechRoutine = StartCoroutine(SpeakPocketRoutine(text));
            yield break;
        }

        yield return PlayClipFileRoutine(mediaPath, AudioType.MPEG, "Emel");
        speechRoutine = null;
    }

    IEnumerator SpeakPocketRoutine(string text)
    {
        EnsureTtsServer();

        string url = (ttsServerUrl ?? "http://127.0.0.1:8791").TrimEnd('/') + "/tts";
        string body = "text=" + Uri.EscapeDataString(text) + "&voice=" + Uri.EscapeDataString(ttsVoice ?? "");

        string path = Path.Combine(Application.temporaryCachePath, "mate_tts.wav");
        using (var request = new UnityWebRequest(url, "POST"))
        {
            request.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(body));
            request.downloadHandler = new DownloadHandlerBuffer();
            request.SetRequestHeader("Content-Type", "application/x-www-form-urlencoded");
            request.timeout = 90;

            yield return request.SendWebRequest();

            if (request.result != UnityWebRequest.Result.Success)
            {
                Debug.LogWarning("[Mate Companion] pocket-tts istegi basarisiz: " + request.error);
                speechRoutine = null;
                yield break;
            }

            try { File.WriteAllBytes(path, request.downloadHandler.data); }
            catch (Exception e)
            {
                Debug.LogWarning("[Mate Companion] Ses dosyasi yazilamadi: " + e.Message);
                speechRoutine = null;
                yield break;
            }
        }

        yield return PlayClipFileRoutine(path, AudioType.WAV, "pocket-tts");
        speechRoutine = null;
    }

    IEnumerator PlayClipFileRoutine(string path, AudioType type, string label)
    {
        using (var clipRequest = UnityWebRequestMultimedia.GetAudioClip(new Uri(path).AbsoluteUri, type))
        {
            yield return clipRequest.SendWebRequest();
            if (clipRequest.result != UnityWebRequest.Result.Success)
            {
                Debug.LogWarning("[Mate Companion] " + label + " sesi yuklenemedi: " + clipRequest.error);
                yield break;
            }

            var handler = clipRequest.downloadHandler as DownloadHandlerAudioClip;
            AudioClip clip = handler != null ? handler.audioClip : null;
            if (clip == null)
            {
                Debug.LogWarning("[Mate Companion] " + label + " sesi bos dondu.");
                yield break;
            }

            audioSource.volume = Mathf.Clamp01(volume);
            audioSource.PlayOneShot(clip);
            Debug.Log("[Mate Companion] Ses oynatiliyor (" + label + "): " + clip.length.ToString("0.0") + " sn");
        }
    }

    string ResolvePython()
    {
        var candidates = new List<string>();
        if (!string.IsNullOrEmpty(edgeTtsPython)) candidates.Add(edgeTtsPython);
        string fromEnv = Environment.GetEnvironmentVariable("EDGE_TTS_PYTHON");
        if (!string.IsNullOrEmpty(fromEnv)) candidates.Add(fromEnv);

        string data = Application.dataPath;
        candidates.Add(Path.Combine(data, "..", "python", "python.exe"));
        candidates.Add(Path.Combine(data, "..", "PocketTTS", "python.exe"));
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        candidates.Add(Path.Combine(localAppData, "Programs", "Python", "Python312", "python.exe"));
        candidates.Add(Path.Combine(localAppData, "Programs", "Python", "Python313", "python.exe"));
        candidates.Add(Path.Combine(localAppData, "Programs", "Python", "Python311", "python.exe"));
        candidates.Add(Path.Combine(localAppData, "Programs", "Python", "Python310", "python.exe"));

        foreach (var c in candidates)
        {
            try { if (!string.IsNullOrEmpty(c) && File.Exists(c)) return Path.GetFullPath(c); }
            catch { /* ignore bad path */ }
        }
        return null;
    }

    void EnsureTtsServer()
    {
        if (Time.unscaledTime < ttsRetryAt) return;
        ttsRetryAt = Time.unscaledTime + 5f;
        if (ttsProcess != null)
        {
            try { if (!ttsProcess.HasExited) return; } catch { /* process may be gone */ }
        }

        string exe = ResolveTtsExecutable();
        if (exe == null)
        {
            Debug.LogWarning("[Mate Companion] pocket-tts.exe bulunamadi. ttsExecutable alanina tam yolu ver.");
            return;
        }

        int port = 8791;
        try { port = new Uri(ttsServerUrl).Port; } catch { /* keep default */ }

        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo
            {
                FileName = exe,
                Arguments = "serve --host 127.0.0.1 --port " + port,
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = Path.GetDirectoryName(exe)
            };
            ttsProcess = System.Diagnostics.Process.Start(psi);
            Debug.Log("[Mate Companion] pocket-tts sunucusu baslatildi (port " + port + ").");
        }
        catch (Exception e)
        {
            Debug.LogWarning("[Mate Companion] pocket-tts baslatilamadi: " + e.Message);
        }
    }

    string ResolveTtsExecutable()
    {
        var candidates = new List<string>();
        if (!string.IsNullOrEmpty(ttsExecutable)) candidates.Add(ttsExecutable);
        string fromEnv = Environment.GetEnvironmentVariable("POCKET_TTS_EXE");
        if (!string.IsNullOrEmpty(fromEnv)) candidates.Add(fromEnv);

        string data = Application.dataPath;
        candidates.Add(Path.Combine(data, "..", "pocket-tts.exe"));
        candidates.Add(Path.Combine(data, "..", "PocketTTS", "pocket-tts.exe"));
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        candidates.Add(Path.Combine(localAppData, "PocketTTS", "pocket-tts.exe"));
        candidates.Add(Path.Combine(localAppData, "Programs", "pocket-tts", "pocket-tts.exe"));

        foreach (var c in candidates)
        {
            try { if (!string.IsNullOrEmpty(c) && File.Exists(c)) return Path.GetFullPath(c); }
            catch { /* ignore bad path */ }
        }
        return null;
    }

    void StopSpeaking()
    {
        if (speechRoutine != null)
        {
            StopCoroutine(speechRoutine);
            speechRoutine = null;
        }
        if (audioSource != null)
        {
            audioSource.Stop();
            audioSource.clip = null;
        }
    }

    static string Shorten(string text, int max)
    {
        if (string.IsNullOrEmpty(text) || text.Length <= max) return text;
        return text.Substring(0, max) + "...";
    }

    // ---------- text cleanup ----------

    static string StripMarkdownAndSymbols(string text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var sb = new StringBuilder(text.Length);
        foreach (char c in text)
        {
            if (c == '*' || c == '#' || c == '`' || c == '~' || c == '|' || c == '\\' || c == '{' || c == '}' || c == '<' || c == '>' || c == '=' || c == '^' || c == '@' || c == '$' || c == '€' || c == '£' || c == '₺' || c == '±' || c == '×' || c == '÷' || c == '_') { sb.Append(' '); continue; }
            if (char.IsSurrogate(c)) continue; // drops emoji and other surrogate-pair symbols
            if (char.IsLetterOrDigit(c) || char.IsWhiteSpace(c)) { sb.Append(c); continue; }
            if (c == '.' || c == ',' || c == '!' || c == '?' || c == ':' || c == ';' || c == ':' || c == ')' || c == '(' || c == '\'' || c == '"' || c == '%' || c == '-' || c == '/' || c == '°' || c == '&' || c == '+' || c == '…' || c == '–' || c == '—')
            {
                sb.Append(c);
                continue;
            }
            if (c == '’' || c == '‘') { sb.Append('\''); continue; }
            if (c == '“' || c == '”') { sb.Append('"'); continue; }
            sb.Append(' ');
        }
        string s = sb.ToString().Replace("->", ",");
        s = Regex.Replace(s, @"[ \t]+", " ");
        s = Regex.Replace(s, @"\s*\n\s*", " ");
        return s.Trim();
    }

    static string CleanForSpeech(string text)
    {
        string s = StripMarkdownAndSymbols(text);
        s = Regex.Replace(s, @"\s+", " ").Trim();
        return s;
    }

    /// <summary>Cleans a model reply for storage, history and speech: no role prefix, markdown, emoji,
    /// looped duplicate sentences or runaway length.</summary>
    public static string CleanReply(string text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        string s = text.Replace("\r", "\n");
        s = Regex.Replace(s, @"^\s*(Yolda[sş]|Yolda[sş][iı]m|Asistan|Assistant|Zome|AI|Bot|Kullan[ıi]c[ıi])\s*:\s*", "", RegexOptions.IgnoreCase);
        s = StripMarkdownAndSymbols(s);
        s = RemoveDuplicateSentences(s);
        s = Regex.Replace(s, @"\s+", " ").Trim();
        if (s.Length > 600)
        {
            int cut = s.LastIndexOfAny(new[] { '.', '!', '?' }, 599);
            s = cut > 120 ? s.Substring(0, cut + 1) : s.Substring(0, 597).TrimEnd() + "...";
        }
        return s.Trim();
    }

    static string RemoveDuplicateSentences(string text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var seen = new HashSet<string>();
        var sb = new StringBuilder();
        string[] parts = Regex.Split(text, @"(?<=[\.\!\?…])\s+");
        foreach (string rawPart in parts)
        {
            string part = rawPart.Trim();
            if (part.Length == 0) continue;
            string key = NormalizeForCompare(part);
            if (key.Length > 0 && !seen.Add(key)) continue;
            if (sb.Length > 0) sb.Append(' ');
            sb.Append(part);
        }
        return sb.ToString();
    }

    // ---------- autostart (registry Run key) ----------

    const string AutoStartValueName = "YoldasCompanion";

    void InitAutostartState()
    {
        autostartOn = IsAutostartEnabled();
    }

    static string RegQueryOutput()
    {
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo
            {
                FileName = "reg.exe",
                Arguments = "query \"HKCU\\Software\\Microsoft\\Windows\\CurrentVersion\\Run\" /v " + AutoStartValueName,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using (var p = System.Diagnostics.Process.Start(psi))
            {
                string output = p.StandardOutput.ReadToEnd();
                p.WaitForExit(4000);
                return p.HasExited && p.ExitCode == 0 ? output : "";
            }
        }
        catch { return ""; }
    }

    bool IsAutostartEnabled()
    {
        try { return RegQueryOutput().IndexOf(AutoStartValueName, StringComparison.OrdinalIgnoreCase) >= 0; }
        catch { return false; }
    }

    void SetAutostart(bool on)
    {
#if UNITY_EDITOR
        autostartOn = false;
        autostartStatus = "Sadece derlenen Windows oyununda ayarlanir.";
        return;
#else
        try
        {
            string exe = System.Diagnostics.Process.GetCurrentProcess().MainModule.FileName;
            string args;
            if (on) args = "add \"HKCU\\Software\\Microsoft\\Windows\\CurrentVersion\\Run\" /v " + AutoStartValueName + " /t REG_SZ /d \"\\\"" + exe + "\\\"\" /f";
            else args = "delete \"HKCU\\Software\\Microsoft\\Windows\\CurrentVersion\\Run\" /v " + AutoStartValueName + " /f";
            var psi = new System.Diagnostics.ProcessStartInfo
            {
                FileName = "reg.exe",
                Arguments = args,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using (var p = System.Diagnostics.Process.Start(psi))
            {
                p.StandardOutput.ReadToEnd();
                p.WaitForExit(4000);
            }
            autostartOn = IsAutostartEnabled();
            autostartStatus = autostartOn ? "Acik: Windows acilinca Yoldas da baslar." : "Kapali.";
            Debug.Log("[Mate Companion] Autostart " + (on ? "acildi" : "kapatildi") + ": etkin=" + autostartOn + " exe=" + exe);
        }
        catch (Exception e)
        {
            autostartOn = false;
            autostartStatus = "Ayarlanamadi: " + e.Message;
            Debug.LogWarning("[Mate Companion] Autostart ayarlanamadi: " + e.Message);
        }
#endif
    }

    // ---------- storage ----------

    static string StoragePath
    {
        get
        {
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var localLow = Path.GetFullPath(Path.Combine(localAppData, @"..\LocalLow"));
            return Path.Combine(localLow, "Shinymoon", "MateEngineX", FileName);
        }
    }

    void Load()
    {
        try
        {
            string path = StoragePath;
            if (!File.Exists(path)) return;
            string json = File.ReadAllText(path, Encoding.UTF8);
            var parsed = JsonUtility.FromJson<SaveData>(json);
            if (parsed != null)
            {
                int version = parsed.version;
                data.memories = parsed.memories ?? new List<string>();
                data.diary = parsed.diary ?? new List<DiaryEntry>();
                data.persona = parsed.persona ?? "";
                data.proactiveEnabled = parsed.proactiveEnabled;
                data.proactiveMinutes = parsed.proactiveMinutes > 0 ? parsed.proactiveMinutes : 15;
                data.strollOverride = parsed.strollOverride;
                data.strollEnabled = parsed.strollEnabled;
                data.strollPauseSeconds = parsed.strollPauseSeconds > 0f ? parsed.strollPauseSeconds : 10f;
                // Older files (version 0) did not contain the v2 fields: enable the friendly defaults.
                data.autoLearnEnabled = version >= 2 ? parsed.autoLearnEnabled : true;
                data.bargeInEnabled = version >= 2 ? parsed.bargeInEnabled : true;
                data.reminders = parsed.reminders ?? new List<ReminderItem>();
                data.pendingLearn = version >= 3 ? parsed.pendingLearn : 0;
                data.version = 3;
            }
        }
        catch (Exception e)
        {
            Debug.LogWarning("[Mate Companion] Could not read data: " + e.Message);
        }
    }

    void Save()
    {
        if (!loaded) return;
        try
        {
            string path = StoragePath;
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            data.version = 3;
            string json = JsonUtility.ToJson(data, true);
            string temp = path + ".tmp";
            File.WriteAllText(temp, json, Encoding.UTF8);
            if (File.Exists(path)) File.Delete(path);
            File.Move(temp, path);
        }
        catch (Exception e)
        {
            Debug.LogWarning("[Mate Companion] Could not save data: " + e.Message);
        }
    }

    // ---------- panel ----------

    void OnGUI()
    {
        if (!showPanel) return;
        float scale = Mathf.Clamp(Screen.height / 1000f, 0.85f, 1.6f);
        GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(scale, scale, 1f));
        windowRect = GUI.Window(74821, windowRect, DrawWindow, "Yoldas Paneli (F7)");
    }

    void DrawWindow(int id)
    {
        GUILayout.Space(4);
        scroll = GUILayout.BeginScrollView(scroll, GUILayout.Height(440));

        GUILayout.Label("== Karakter (kisilik) ==");
        personaDraft = GUILayout.TextField(personaDraft ?? "", GUILayout.MinHeight(28));
        if (GUILayout.Button("Karakteri kaydet"))
        {
            data.persona = (personaDraft ?? "").Trim();
            ApplyMemoryToPrompt();
            Save();
        }

        GUILayout.Space(6);
        GUILayout.Label("== Hafiza notlari ==");
        memoryDraft = GUILayout.TextField(memoryDraft ?? "", GUILayout.MinHeight(28));
        GUILayout.BeginHorizontal();
        if (GUILayout.Button("Hafizaya ekle"))
        {
            string value = Regex.Replace((memoryDraft ?? "").Trim(), @"^[-–—•]\s*", "").Trim();
            if (value.Length > 0)
            {
                data.memories.Add(value);
                memoryDraft = "";
                ApplyMemoryToPrompt();
                Save();
            }
        }
        if (GUILayout.Button("Sohbete yeniden uygula")) ApplyMemoryToPrompt();
        GUILayout.EndHorizontal();

        data.autoLearnEnabled = GUILayout.Toggle(data.autoLearnEnabled, " Gunlukten otomatik ogren (bosluk birakirsak kendiliginden calisir)");
        GUILayout.BeginHorizontal();
        if (GUILayout.Button("Animsat (gunlukten ogren)", GUILayout.Width(210))) StartLearningNow();
        GUILayout.Label(string.IsNullOrEmpty(memoryStatus) ? "Son ogrenme: henuz yok." : memoryStatus);
        GUILayout.EndHorizontal();

        for (int i = data.memories.Count - 1; i >= 0; i--)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label("- " + Shorten(data.memories[i], 95));
            if (GUILayout.Button("Sil", GUILayout.Width(46)))
            {
                data.memories.RemoveAt(i);
                ApplyMemoryToPrompt();
                Save();
            }
            GUILayout.EndHorizontal();
        }

        GUILayout.Space(8);
        GUILayout.Label("== Gunluk ==");
        noteDraft = GUILayout.TextField(noteDraft ?? "", GUILayout.MinHeight(28));
        if (GUILayout.Button("Gunluge kaydet"))
        {
            string value = (noteDraft ?? "").Trim();
            if (value.Length > 0)
            {
                data.diary.Insert(0, new DiaryEntry
                {
                    time = DateTime.Now.ToString("yyyy-MM-dd HH:mm"),
                    user = "",
                    mate = "",
                    note = value
                });
                data.pendingLearn++;
                noteDraft = "";
                Save();
            }
        }

        foreach (var entry in data.diary)
        {
            GUILayout.BeginVertical("box");
            GUILayout.Label(entry.time);
            if (!string.IsNullOrEmpty(entry.user)) GUILayout.Label("Sen: " + Shorten(entry.user, 180));
            if (!string.IsNullOrEmpty(entry.mate)) GUILayout.Label("Yoldas: " + Shorten(entry.mate, 180));
            if (!string.IsNullOrEmpty(entry.note)) GUILayout.Label(Shorten(entry.note, 160));
            GUILayout.EndVertical();
        }

        GUILayout.EndScrollView();
        GUILayout.Space(4);

        speakReplies = GUILayout.Toggle(speakReplies, " Yanitlari seslendir");
        GUILayout.BeginHorizontal();
        proactiveEnabled = GUILayout.Toggle(proactiveEnabled, " Kendiliginden konus:", GUILayout.Width(180));
        proactiveDraft = GUILayout.TextField(proactiveDraft ?? "", GUILayout.Width(40));
        GUILayout.Label("dk sessizlikte");
        GUILayout.EndHorizontal();
        int parsedMinutes;
        int newMinutes = int.TryParse((proactiveDraft ?? "").Trim(), out parsedMinutes) ? Mathf.Clamp(parsedMinutes, 1, 240) : data.proactiveMinutes;
        if (newMinutes != data.proactiveMinutes || proactiveEnabled != data.proactiveEnabled)
        {
            data.proactiveMinutes = newMinutes;
            data.proactiveEnabled = proactiveEnabled;
            lastActivityAt = Time.realtimeSinceStartup;
            Save();
        }

        GUILayout.BeginHorizontal();
        if (GUILayout.Button("Simdi konus (F10)", GUILayout.Width(135))) SpeakNow();
        bool strollOn = stroller != null ? stroller.EnableLocomotion : data.strollEnabled;
        if (GUILayout.Button(strollOn ? "Gezinti: acik" : "Gezinti: kapali", GUILayout.Width(115)))
        {
            data.strollOverride = true;
            data.strollEnabled = !strollOn;
            ApplyStroll();
            Save();
        }
        GUILayout.Label("Mola sn:", GUILayout.Width(54));
        strollDraft = GUILayout.TextField(strollDraft ?? "", GUILayout.Width(38));
        GUILayout.EndHorizontal();
        float parsedPause;
        if (float.TryParse((strollDraft ?? "").Trim(), out parsedPause))
        {
            float newPause = Mathf.Clamp(parsedPause, 1f, 60f);
            if (Mathf.Abs(newPause - data.strollPauseSeconds) > 0.01f)
            {
                data.strollPauseSeconds = newPause;
                if (data.strollOverride) ApplyStroll();
                Save();
            }
        }

        GUILayout.BeginHorizontal();
        if (GUILayout.Button("Simdi yuru", GUILayout.Width(120))) TriggerStrollNow();
        if (GUILayout.Button("Ekrani anlat (F11)", GUILayout.Width(150))) AskAboutScreen();
        data.bargeInEnabled = GUILayout.Toggle(data.bargeInEnabled, " Konusunca sus");
        GUILayout.EndHorizontal();
        GUILayout.Label("Mikrofon: F6 basili tut, konus, birak. " + voiceStatus);
        GUILayout.Label(screenStatus + (helperReady ? " | Yardimci hazir." : (helperStarting ? " | Yardimci baslatiliyor..." : " | Yardimci yok.")));

        GUILayout.BeginHorizontal();
        reminderTextDraft = GUILayout.TextField(reminderTextDraft ?? "", GUILayout.ExpandWidth(true));
        GUILayout.Label("dk:", GUILayout.Width(24));
        reminderMinutesDraft = GUILayout.TextField(reminderMinutesDraft ?? "", GUILayout.Width(36));
        if (GUILayout.Button("Hatirlat", GUILayout.Width(80))) AddReminderFromPanel();
        GUILayout.EndHorizontal();
        if (data.reminders != null && data.reminders.Count > 0)
        {
            GUILayout.Label("Hatirlaticilar: " + ReminderSummary());
        }
        if (!string.IsNullOrEmpty(desktopLine)) GUILayout.Label(Shorten(desktopLine, 180));

        GUILayout.Space(2);
        bool emelOn = string.Equals(ttsEngine, "emel", StringComparison.OrdinalIgnoreCase);
        GUILayout.BeginHorizontal();
        if (GUILayout.Button(emelOn ? "Motor: Emel (Turkce)" : "Motor: pocket-tts (yerel)", GUILayout.Width(160)))
        {
            ttsEngine = emelOn ? "pocket" : "emel";
            emelOn = !emelOn;
        }
        GUILayout.Label(emelOn ? "Ses:" : "pocket sesi:", GUILayout.Width(66));
        if (emelOn) emelVoice = GUILayout.TextField(emelVoice ?? "", GUILayout.ExpandWidth(true));
        else ttsVoice = GUILayout.TextField(ttsVoice ?? "", GUILayout.ExpandWidth(true));
        GUILayout.EndHorizontal();
        GUILayout.Label(emelOn ? "Emel: Microsoft Turkce sesi (edge-tts, internet gerekir)." : "pocket-tts yereldir; sunucu adresi: " + ttsServerUrl);

        GUILayout.BeginHorizontal();
        if (GUILayout.Button("Ses testi (F9)", GUILayout.Width(105))) TestVoice();
        if (GUILayout.Button("Sesi durdur", GUILayout.Width(90))) StopSpeaking();
        if (GUILayout.Button("Paneli kapat", GUILayout.Width(90))) showPanel = false;
        autostartOn = GUILayout.Toggle(autostartOn, " Acilista baslat");
        if (GUILayout.Button("Uygula", GUILayout.Width(58))) SetAutostart(!IsAutostartEnabled());
        GUILayout.EndHorizontal();
        GUILayout.Label("Acilis: " + autostartStatus + ". Veriler yalnizca bu bilgisayarda saklanir.");
        GUI.DragWindow(new Rect(0, 0, 10000, 24));
    }

    string ReminderSummary()
    {
        var parts = new List<string>();
        for (int i = 0; i < data.reminders.Count && i < 3; i++)
        {
            DateTime due;
            string when = DateTime.TryParseExact(data.reminders[i].due ?? "", "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out due)
                ? due.ToString("dd.MM HH:mm") : "?";
            parts.Add(when + " " + Shorten(data.reminders[i].text, 40));
        }
        return string.Join(" | ", parts.ToArray());
    }
}
