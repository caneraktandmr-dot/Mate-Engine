using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using LLMUnity;
using UnityEngine;
using UnityEngine.Networking;

/// <summary>
/// Adds a local diary, persistent memory notes and spoken replies to Mate Engine.
/// Boots itself after the scene loads, so no prefab or scene changes are needed.
/// Toggle the panel with F8. Data stays under LocalLow/Shinymoon/MateEngineX.
/// </summary>
public class MateCompanionExtras : MonoBehaviour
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
    public class SaveData
    {
        public List<string> memories = new List<string>();
        public List<DiaryEntry> diary = new List<DiaryEntry>();
        public string persona = "";
        public bool proactiveEnabled = false;
        public int proactiveMinutes = 15;
        // Stroll / idle wandering (idea from DesktopCompanion): delegates to AvatarLocomotionController.
        public bool strollOverride = false;
        public bool strollEnabled = false;
        public float strollPauseSeconds = 10f;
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

    [Header("Memory")]
    public int maxDiaryLinesInPrompt = 10;
    public int maxMemoriesInPrompt = 40;

    const string MemoryHeader = "### Kalici hafiza (kullanici hakkinda)";
    const string DiaryHeader = "### Gunluk ozeti (en yeni kayitlar)";
    const string PersonaHeader = "### Karakter (kisilik)";
    const string ProactivePrompt = "Kullanici bir suredir sessiz. Sen Turkce konusan sicak, kisa ve dogal bir yol arkadasisin. Ona tek bir kisa Turkce cumleyle kendiliginden seslen; tekrar etme, Ingilizce yazma. Ornek: 'Biraz sessizsin, iyi misin?'";
    const string DefaultPersona = "Sen kullaniciyla Turkce konusan sicak, kisa ve dogal bir yol arkadasisin. Her yanitta tek, akici ve tekrarsiz bir karsilik ver; kullanicinin yazdigi dilde konus.";
    const string FileName = "companion_extras.json";

    SaveData data = new SaveData();
    LLMCharacter mate;
    string basePrompt;
    int seenChatCount = -1;
    bool showPanel;
    bool loaded;
    Rect windowRect = new Rect(40, 16, 470, 600);
    Vector2 scroll;
    string memoryDraft = "";
    string noteDraft = "";
    string personaDraft = "";
    string proactiveDraft = "";
    string strollDraft = "";
    bool proactiveEnabled;
    bool proactiveBusy;
    float lastActivityAt;
    float nextProactiveAt;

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
        audioSource.volume = Mathf.Clamp01(volume);
        Debug.Log("[Mate Companion] loaded, memories=" + data.memories.Count + ", diary=" + data.diary.Count + ", proactive=" + data.proactiveEnabled);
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

        if (mate != null && proactiveEnabled && !proactiveBusy && speechRoutine == null && Time.realtimeSinceStartup >= nextProactiveAt)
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

        if (Input.GetKeyDown(panelKey))
        {
            showPanel = !showPanel;
            Debug.Log("[Mate Companion] panel=" + showPanel);
        }

        if (Input.GetKeyDown(KeyCode.F9)) TestVoice();
        if (Input.GetKeyDown(KeyCode.F10)) SpeakNow();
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
        try { if (ttsProcess != null && !ttsProcess.HasExited) ttsProcess.Kill(); }
        catch { /* process may already be gone */ }
    }

    void OnDestroy()
    {
        StopSpeaking();
    }

    // ---------- chat watching ----------

    void WatchChat()
    {
        var chat = mate.chat;
        if (chat == null) return;

        if (seenChatCount < 0 || chat.Count < seenChatCount) seenChatCount = chat.Count;
        if (chat.Count == seenChatCount) return;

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
            if (userText == ProactivePrompt) { userText = ""; note = "Kendiliginden"; }

            data.diary.Insert(0, new DiaryEntry
            {
                time = DateTime.Now.ToString("yyyy-MM-dd HH:mm"),
                user = userText,
                mate = chat[i].content,
                note = note
            });
            if (data.diary.Count > 300) data.diary.RemoveRange(300, data.diary.Count - 300);
            Debug.Log("[Mate Companion] Sohbet yaniti yakalandi (" + (chat[i].content != null ? chat[i].content.Length : 0) + " karakter), gunluge yazildi ve seslendiriliyor.");

            Speak(chat[i].content);
        }

        seenChatCount = chat.Count;
        lastActivityAt = Time.realtimeSinceStartup;
        Save();
    }

    // ---------- prompt memory ----------

    void ApplyMemoryToPrompt()
    {
        if (mate == null || basePrompt == null) return;

        var sb = new StringBuilder(basePrompt.TrimEnd());
        string persona = (data.persona ?? "").Trim();
        if (persona.Length == 0) persona = DefaultPersona;
        sb.Append("\n\n").Append(PersonaHeader).Append('\n').Append(persona);
        int memCount = Mathf.Min(data.memories.Count, maxMemoriesInPrompt);
        if (memCount > 0)
        {
            sb.Append("\n\n").Append(MemoryHeader).Append('\n');
            for (int i = 0; i < memCount; i++) sb.Append("- ").Append(data.memories[i]).Append('\n');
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
                sb.Append("- ").Append(e.time).Append(": ").Append(Shorten(line, 220)).Append('\n');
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

    static string Shorten(string text, int max)
    {
        if (string.IsNullOrEmpty(text) || text.Length <= max) return text;
        return text.Substring(0, max) + "...";
    }

    // ---------- proactive speaking ----------

    void SpeakNow()
    {
        if (mate == null || proactiveBusy)
        {
            Debug.Log("[Mate Companion] Simdi konus: LLM hazir degil veya zaten konusuluyor.");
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
        // Keep unprompted messages short: the scene's numPredict is unlimited (-1), so cap it for this request.
        int originalPredict = mate.numPredict;
        float originalTemperature = mate.temperature;
        float originalTopP = mate.topP;
        const int maxProactiveTokens = 96;
        if (originalPredict < 0 || originalPredict > maxProactiveTokens) mate.numPredict = maxProactiveTokens;
        if (mate.temperature < 0.6f) mate.temperature = 0.7f;
        if (mate.topP < 0.92f) mate.topP = 0.95f;

        var task = mate.Chat(ProactivePrompt, null, null, true);
        float deadline = Time.realtimeSinceStartup + 120f;
        while (!task.IsCompleted && Time.realtimeSinceStartup < deadline) yield return null;

        if (!task.IsCompleted)
        {
            Debug.LogWarning("[Mate Companion] Kendiliginden konusma zaman asimina ugradi.");
            mate.numPredict = originalPredict;
            mate.temperature = originalTemperature;
            mate.topP = originalTopP;
            proactiveBusy = false;
            lastActivityAt = Time.realtimeSinceStartup;
            yield break;
        }
        mate.numPredict = originalPredict;
        mate.temperature = originalTemperature;
        mate.topP = originalTopP;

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

    static string CleanForSpeech(string text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var sb = new StringBuilder(text.Length);
        foreach (char c in text)
        {
            if (c == '*' || c == '#' || c == '`' || c == '_') continue;
            sb.Append(c);
        }
        return sb.ToString().Replace("->", ",").Trim();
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
                data.memories = parsed.memories ?? new List<string>();
                data.diary = parsed.diary ?? new List<DiaryEntry>();
                data.persona = parsed.persona ?? "";
                data.proactiveEnabled = parsed.proactiveEnabled;
                data.proactiveMinutes = parsed.proactiveMinutes > 0 ? parsed.proactiveMinutes : 15;
                data.strollOverride = parsed.strollOverride;
                data.strollEnabled = parsed.strollEnabled;
                data.strollPauseSeconds = parsed.strollPauseSeconds > 0f ? parsed.strollPauseSeconds : 10f;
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
        windowRect = GUI.Window(74821, windowRect, DrawWindow, "Yoldas Gunlugu ve Hafiza");
    }

    void DrawWindow(int id)
    {
        GUILayout.Space(4);
        scroll = GUILayout.BeginScrollView(scroll, GUILayout.Height(300));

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
            string value = (memoryDraft ?? "").Trim();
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

        for (int i = data.memories.Count - 1; i >= 0; i--)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label("- " + Shorten(data.memories[i], 90));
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
                noteDraft = "";
                Save();
            }
        }

        foreach (var entry in data.diary)
        {
            GUILayout.BeginVertical("box");
            GUILayout.Label(entry.time);
            if (!string.IsNullOrEmpty(entry.user)) GUILayout.Label("Sen: " + Shorten(entry.user, 160));
            if (!string.IsNullOrEmpty(entry.mate)) GUILayout.Label("Yoldas: " + Shorten(entry.mate, 160));
            if (!string.IsNullOrEmpty(entry.note)) GUILayout.Label(Shorten(entry.note, 160));
            GUILayout.EndVertical();
        }

        GUILayout.EndScrollView();
        GUILayout.Space(6);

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
        if (GUILayout.Button("Simdi konus", GUILayout.Width(120))) SpeakNow();
        bool strollOn = stroller != null ? stroller.EnableLocomotion : data.strollEnabled;
        if (GUILayout.Button(strollOn ? "Gezinti: acik" : "Gezinti: kapali", GUILayout.Width(125)))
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
        if (GUILayout.Button("Simdi yuru (gezintiyi hemen dene)")) TriggerStrollNow();

        bool emelOn = string.Equals(ttsEngine, "emel", StringComparison.OrdinalIgnoreCase);
        GUILayout.BeginHorizontal();
        if (GUILayout.Button(emelOn ? "Motor: Emel (Turkce)" : "Motor: pocket-tts (yerel)"))
        {
            ttsEngine = emelOn ? "pocket" : "emel";
            emelOn = !emelOn;
        }
        GUILayout.Label(emelOn ? "Ses:" : "pocket sesi:", GUILayout.Width(70));
        if (emelOn) emelVoice = GUILayout.TextField(emelVoice ?? "", GUILayout.ExpandWidth(true));
        else ttsVoice = GUILayout.TextField(ttsVoice ?? "", GUILayout.ExpandWidth(true));
        GUILayout.EndHorizontal();
        GUILayout.Label(emelOn ? "Emel, Microsoft'un Turkce sesidir (edge-tts, internet gerekir)." : "pocket-tts yereldir; sunucu adresi: " + ttsServerUrl);
        GUILayout.BeginHorizontal();
        if (GUILayout.Button("Ses testi")) TestVoice();
        if (GUILayout.Button("Sesi durdur")) StopSpeaking();
        if (GUILayout.Button("Paneli kapat")) showPanel = false;
        GUILayout.EndHorizontal();
        GUILayout.Label("F7: panel. F9: ses testi. F10: simdi konus. Veriler yalnizca bu bilgisayarda saklanir.");
        GUI.DragWindow(new Rect(0, 0, 10000, 24));
    }


}
