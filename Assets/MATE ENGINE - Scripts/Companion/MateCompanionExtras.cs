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
    }

    [Header("Panel")]
    public KeyCode panelKey = KeyCode.F8;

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
    const string ProactivePrompt = "Kullanici bir suredir sessiz. Ona kisa, sicak, dogal bir Turkce cumleyle kendiliginden seslen. Onceki konusmayi hatirlayabilir, halini sorabilir ya da kisa bir dusunceni paylasabilirsin. Soru sormak zorunda degilsin.";
    const string FileName = "companion_extras.json";

    SaveData data = new SaveData();
    LLMCharacter mate;
    string basePrompt;
    int seenChatCount = -1;
    bool showPanel;
    bool loaded;
    Rect windowRect = new Rect(60, 60, 470, 640);
    Vector2 scroll;
    string memoryDraft = "";
    string noteDraft = "";
    string personaDraft = "";
    string proactiveDraft = "";
    bool proactiveEnabled;
    bool proactiveBusy;
    float lastActivityAt;
    float nextProactiveAt;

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
        personaDraft = data.persona ?? "";
        proactiveDraft = Mathf.Clamp(data.proactiveMinutes, 1, 240).ToString();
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
            mate = FindFirstObjectByType<LLMCharacter>();
            if (mate != null && basePrompt == null)
            {
                basePrompt = mate.prompt ?? "";
                seenChatCount = mate.chat != null ? mate.chat.Count : 0;
                lastActivityAt = Time.realtimeSinceStartup;
                ApplyMemoryToPrompt();
            }
        }

        if (mate != null) WatchChat();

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

            data.diary.Insert(0, new DiaryEntry
            {
                time = DateTime.Now.ToString("yyyy-MM-dd HH:mm"),
                user = userText,
                mate = chat[i].content,
                note = ""
            });
            if (data.diary.Count > 300) data.diary.RemoveRange(300, data.diary.Count - 300);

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
        if (persona.Length > 0) sb.Append("\n\n").Append(PersonaHeader).Append('\n').Append(persona);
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

    IEnumerator ProactiveRoutine()
    {
        if (mate == null)
        {
            proactiveBusy = false;
            yield break;
        }

        var task = mate.Chat(ProactivePrompt, null, null, false);
        while (!task.IsCompleted) yield return null;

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

        if (!string.IsNullOrWhiteSpace(reply))
        {
            data.diary.Insert(0, new DiaryEntry
            {
                time = DateTime.Now.ToString("yyyy-MM-dd HH:mm"),
                user = "",
                mate = reply,
                note = "Kendiliginden"
            });
            if (data.diary.Count > 300) data.diary.RemoveRange(300, data.diary.Count - 300);
            Save();
            Speak(reply);
        }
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
        scroll = GUILayout.BeginScrollView(scroll, GUILayout.Height(450));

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
        proactiveEnabled = GUILayout.Toggle(proactiveEnabled, " Kendiliginden konus:", GUILayout.Width(190));
        proactiveDraft = GUILayout.TextField(proactiveDraft ?? "", GUILayout.Width(44));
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
        GUILayout.Label("F8: paneli ac/kapat. F9: ses testi. Veriler yalnizca bu bilgisayarda saklanir.");
        GUI.DragWindow(new Rect(0, 0, 10000, 24));
    }


}
