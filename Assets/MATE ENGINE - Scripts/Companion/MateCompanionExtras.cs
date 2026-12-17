using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using LLMUnity;
using UnityEngine;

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
    }

    [Header("Panel")]
    public KeyCode panelKey = KeyCode.F8;

    [Header("Voice (Windows SAPI)")]
    public bool speakReplies = true;
    [Range(0f, 1f)] public float volume = 1f;
    [Range(-10, 10)] public int rate = 0;

    [Header("Memory")]
    public int maxDiaryLinesInPrompt = 10;
    public int maxMemoriesInPrompt = 40;

    const string MemoryHeader = "### Kalici hafiza (kullanici hakkinda)";
    const string DiaryHeader = "### Gunluk ozeti (en yeni kayitlar)";
    const string FileName = "companion_extras.json";

    SaveData data = new SaveData();
    LLMCharacter mate;
    string basePrompt;
    int seenChatCount = -1;
    bool showPanel;
    bool loaded;
    Rect windowRect = new Rect(60, 60, 460, 560);
    Vector2 scroll;
    string memoryDraft = "";
    string noteDraft = "";

    static object sapiVoice;
    static Type sapiType;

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
        Debug.Log("[Mate Companion] loaded, memories=" + data.memories.Count + ", diary=" + data.diary.Count);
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
                ApplyMemoryToPrompt();
            }
        }

        if (mate != null) WatchChat();

        if (Input.GetKeyDown(panelKey))
        {
            showPanel = !showPanel;
            Debug.Log("[Mate Companion] panel=" + showPanel);
        }
    }

    void OnApplicationQuit()
    {
        StopSpeaking();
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
        Save();
    }

    // ---------- prompt memory ----------

    void ApplyMemoryToPrompt()
    {
        if (mate == null || basePrompt == null) return;

        var sb = new StringBuilder(basePrompt.TrimEnd());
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

    // ---------- text to speech ----------

    void Speak(string text)
    {
        if (!speakReplies || string.IsNullOrWhiteSpace(text)) return;

#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
        try
        {
            if (sapiType == null)
            {
                sapiType = Type.GetTypeFromProgID("SAPI.SpVoice");
                if (sapiType == null) return;
                sapiVoice = Activator.CreateInstance(sapiType);
            }
            if (sapiVoice == null) return;

            sapiType.InvokeMember("Volume", BindingFlags.SetProperty, null, sapiVoice, new object[] { Mathf.RoundToInt(Mathf.Clamp01(volume) * 100) });
            sapiType.InvokeMember("Rate", BindingFlags.SetProperty, null, sapiVoice, new object[] { rate });
            // 3 = SVSFlagsAsync | SVSFPurgeBeforeSpeak
            sapiType.InvokeMember("Speak", BindingFlags.InvokeMethod, null, sapiVoice, new object[] { CleanForSpeech(text), 3 });
        }
        catch (Exception e)
        {
            Debug.LogWarning("[Mate Companion] Speech failed: " + e.Message);
        }
#endif
    }

    void StopSpeaking()
    {
#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
        try
        {
            if (sapiVoice != null && sapiType != null)
                sapiType.InvokeMember("Speak", BindingFlags.InvokeMethod, null, sapiVoice, new object[] { "", 2 });
        }
        catch { /* speech may already be gone */ }
#endif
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
        scroll = GUILayout.BeginScrollView(scroll, GUILayout.Height(470));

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
        if (GUILayout.Button("Sesi durdur")) StopSpeaking();
        if (GUILayout.Button("Paneli kapat")) showPanel = false;
        GUILayout.EndHorizontal();
        GUILayout.Label("F8: paneli ac/kapat. Veriler yalnizca bu bilgisayarda saklanir.");
        GUI.DragWindow(new Rect(0, 0, 10000, 24));
    }


}
