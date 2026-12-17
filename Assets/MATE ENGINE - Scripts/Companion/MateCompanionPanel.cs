using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using UnityEngine;

/// <summary>
/// Companion panel (F7), organised in four tabs: chat & voice, memory & diary, desktop tools and connections.
/// </summary>
public partial class MateCompanionExtras
{
    int panelTab = 0;
    readonly string[] panelTabNames = { "Sohbet & Ses", "Hafıza & Günlük", "Masaüstü", "Bağlantı" };
    string quietStartDraft = "";
    string quietEndDraft = "";
    string quietStatus = "";
    string wakePhraseDraft = "";

    static readonly string[] PersonaPresetIds = { "default", "sakin", "neseli", "esprili" };
    static readonly string[] PersonaPresetNames = { "Yoldaş", "Sakin", "Neşeli", "Esprili" };
    static readonly string[] PersonaPresetTexts =
    {
        DefaultPersona,
        "Sakin, dingin, sabırlı ve yumuşak sesli bir yol arkadaşı. Kısa, huzur veren cümlelerle konuşur.",
        "Neşeli, enerjik, pozitif ve güler yüzlü bir yol arkadaşı. Kısa ve canlı cümlelerle konuşur, sık sık küçük iltifatlar eder.",
        "Zeki, esprili, hafif takılgan ama kırmayan bir yol arkadaşı. Kısa cevaplarında ince bir mizah vardır."
    };
    static readonly string[] PersonaPresetVoices =
    {
        "tr-TR-EmelNeural", "tr-TR-AhmetNeural", "tr-TR-EmelNeural", "tr-TR-AhmetNeural"
    };

    void ApplyPersonaPreset(int index)
    {
        if (index < 0 || index >= PersonaPresetIds.Length) index = 0;
        data.personaPreset = PersonaPresetIds[index];
        data.persona = index == 0 ? "" : PersonaPresetTexts[index];
        personaDraft = data.persona;
        emelVoice = PersonaPresetVoices[index];
        ttsEngine = "emel";
        ApplyMemoryToPrompt();
        Save();
        Debug.Log("[Mate Companion] Karakter degisti: " + PersonaPresetNames[index] + " (ses " + emelVoice + ")");
    }

    string PersonaPresetName(string id)
    {
        for (int i = 0; i < PersonaPresetIds.Length; i++)
            if (PersonaPresetIds[i] == id) return PersonaPresetNames[i];
        return "Özel";
    }

    string VoiceLabel()
    {
        string v = emelVoice ?? "";
        if (v.IndexOf("Ahmet", StringComparison.OrdinalIgnoreCase) >= 0) return "Ahmet (erkek)";
        if (v.IndexOf("Emel", StringComparison.OrdinalIgnoreCase) >= 0) return "Emel (kadın)";
        return string.IsNullOrEmpty(v) ? "Emel" : v;
    }

    void OnGUI()
    {
        if (!showPanel) return;
        float scale = Mathf.Clamp(Screen.height / 1000f, 0.85f, 1.6f);
        GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(scale, scale, 1f));
        windowRect = GUI.Window(74821, windowRect, DrawWindow, "Yoldaş Paneli (F7)");
    }

    void DrawWindow(int id)
    {
        GUILayout.Space(4);
        GUILayout.BeginHorizontal();
        for (int t = 0; t < panelTabNames.Length; t++)
        {
            bool active = panelTab == t;
            if (GUILayout.Button(active ? "● " + panelTabNames[t] : panelTabNames[t], GUILayout.Width(140), GUILayout.Height(26)))
                panelTab = t;
        }
        GUILayout.EndHorizontal();
        GUILayout.Space(4);

        scroll = GUILayout.BeginScrollView(scroll, GUILayout.Height(620));
        switch (panelTab)
        {
            case 0: DrawChatAndVoiceTab(); break;
            case 1: DrawMemoryTab(); break;
            case 2: DrawDesktopTab(); break;
            default: DrawConnectionTab(); break;
        }
        GUILayout.EndScrollView();

        GUILayout.Space(2);
        GUILayout.Label("Sürüm " + CompanionVersion + " | " + (audioSource != null && audioSource.isPlaying ? "Konuşuyor: " + Shorten(lastSpokenLine, 46) : "Sessiz") + " | Veriler yalnızca bu bilgisayarda.");
        if (GUILayout.Button("Paneli kapat", GUILayout.Width(110))) showPanel = false;
        GUI.DragWindow(new Rect(0, 0, 10000, 24));
    }

    // ---------- tab 0: chat & voice ----------

    void DrawChatAndVoiceTab()
    {
        GUILayout.Label("== Karakter (kişilik) ==");
        GUILayout.BeginHorizontal();
        for (int i = 0; i < PersonaPresetIds.Length; i++)
        {
            bool active = data.personaPreset == PersonaPresetIds[i];
            if (GUILayout.Button(active ? "● " + PersonaPresetNames[i] : PersonaPresetNames[i], GUILayout.Width(92)))
                ApplyPersonaPreset(i);
        }
        GUILayout.EndHorizontal();
        GUILayout.Label("Seçili: " + PersonaPresetName(data.personaPreset) + "  |  Ses: " + VoiceLabel());
        personaDraft = GUILayout.TextField(personaDraft ?? "", GUILayout.MinHeight(26));
        GUILayout.BeginHorizontal();
        if (GUILayout.Button("Karakteri kaydet", GUILayout.Width(150)))
        {
            data.persona = (personaDraft ?? "").Trim();
            string presetText = "";
            for (int i = 0; i < PersonaPresetIds.Length; i++) if (PersonaPresetIds[i] == data.personaPreset) presetText = i == 0 ? "" : PersonaPresetTexts[i];
            if (data.persona != presetText) data.personaPreset = "custom";
            ApplyMemoryToPrompt();
            Save();
        }
        if (GUILayout.Button("Varsayılana dön", GUILayout.Width(135))) ApplyPersonaPreset(0);
        GUILayout.EndHorizontal();

        GUILayout.Space(8);
        GUILayout.Label("== Ses ==");
        bool emelOn = SpeechEngineIsEmel();
        GUILayout.BeginHorizontal();
        if (GUILayout.Button(emelOn ? "Motor: Emel (Türkçe, internet)" : "Motor: pocket-tts (yerel)", GUILayout.Width(210)))
        { ttsEngine = emelOn ? "pocket" : "emel"; Save(); }
        if (GUILayout.Button("Emel (kadın)", GUILayout.Width(98))) { ttsEngine = "emel"; emelVoice = "tr-TR-EmelNeural"; Save(); }
        if (GUILayout.Button("Ahmet (erkek)", GUILayout.Width(104))) { ttsEngine = "emel"; emelVoice = "tr-TR-AhmetNeural"; Save(); }
        GUILayout.EndHorizontal();
        GUILayout.BeginHorizontal();
        GUILayout.Label(emelOn ? "Ses kodu:" : "pocket sesi:", GUILayout.Width(74));
        if (emelOn) emelVoice = GUILayout.TextField(emelVoice ?? "", GUILayout.ExpandWidth(true));
        else ttsVoice = GUILayout.TextField(ttsVoice ?? "", GUILayout.ExpandWidth(true));
        GUILayout.EndHorizontal();
        GUILayout.Label(emelOn ? "Emel/Ahmet: Microsoft Türkçe sesleri (edge-tts, internet gerekir)." : "pocket-tts yereldir; sunucu adresi: " + ttsServerUrl);

        bool newSpeak = GUILayout.Toggle(speakReplies, " Yanıtları seslendir");
        if (newSpeak != speakReplies) { speakReplies = newSpeak; Save(); }
        bool st = GUILayout.Toggle(data.streamingTtsEnabled, " Cümle cümle erken seslendir (ilk cümle model bitmeden konuşur)");
        if (st != data.streamingTtsEnabled) { data.streamingTtsEnabled = st; Save(); }
        bool fe = GUILayout.Toggle(data.faceEnabled, " Yüz ifadesi ve dudak senkronu");
        if (fe != data.faceEnabled) { data.faceEnabled = fe; Save(); }

        GUILayout.BeginHorizontal();
        if (GUILayout.Button("Ses testi (F9)", GUILayout.Width(115))) TestVoice();
        if (GUILayout.Button("Sesi durdur", GUILayout.Width(95))) StopSpeaking();
        if (GUILayout.Button("Şimdi konuş (F10)", GUILayout.Width(140))) SpeakNow();
        GUILayout.EndHorizontal();
        GUILayout.Label("Akış: " + (data.streamingTtsEnabled ? "açık (cümle tamamlanınca hemen seslendirilir)" : "kapalı (yanıt bitince seslendirilir)") +
            (speechStreamActive ? " | şu an akışta" : "") + " | ifade: " + faceEmotionName);

        GUILayout.Space(8);
        GUILayout.Label("== Kendiliğinden konuşma ve sessiz saatler ==");
        GUILayout.BeginHorizontal();
        proactiveEnabled = GUILayout.Toggle(proactiveEnabled, " Kendiliğinden konuş:", GUILayout.Width(185));
        proactiveDraft = GUILayout.TextField(proactiveDraft ?? "", GUILayout.Width(42));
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
        bool qNew = GUILayout.Toggle(data.quietHoursEnabled, " Sessiz saatler (rahatsız etme):", GUILayout.Width(245));
        if (qNew != data.quietHoursEnabled) { data.quietHoursEnabled = qNew; Save(); }
        if (string.IsNullOrEmpty(quietStartDraft)) quietStartDraft = data.quietStart;
        if (string.IsNullOrEmpty(quietEndDraft)) quietEndDraft = data.quietEnd;
        quietStartDraft = GUILayout.TextField(quietStartDraft ?? "", GUILayout.Width(50));
        GUILayout.Label("-", GUILayout.Width(10));
        quietEndDraft = GUILayout.TextField(quietEndDraft ?? "", GUILayout.Width(50));
        if (GUILayout.Button("Kaydet", GUILayout.Width(62)))
        {
            TimeSpan ts;
            if (TryParseClock(quietStartDraft, out ts) && TryParseClock(quietEndDraft, out ts))
            {
                data.quietStart = quietStartDraft.Trim();
                data.quietEnd = quietEndDraft.Trim();
                quietStatus = "Kaydedildi.";
                Save();
            }
            else quietStatus = "Saat biçimi SS:DD olmalı (örn. 23:00).";
        }
        GUILayout.EndHorizontal();
        GUILayout.Label("Sessiz saatlerde kendiliğinden konuşmaz; yanıtlar ve hatırlatıcılar çalışır. Şu an: " + (IsQuietNow() ? "sessiz" : "açık") + (string.IsNullOrEmpty(quietStatus) ? "" : " | " + quietStatus));
    }

    // ---------- tab 1: memory & diary ----------

    void DrawMemoryTab()
    {
        GUILayout.Label("== Hafıza notları (" + data.memories.Count + " not) ==");
        GUILayout.Label("Ara (boş = tümü):");
        memorySearch = GUILayout.TextField(memorySearch ?? "", GUILayout.MinHeight(24));
        GUILayout.BeginHorizontal();
        memoryDraft = GUILayout.TextField(memoryDraft ?? "", GUILayout.MinHeight(26), GUILayout.ExpandWidth(true));
        if (GUILayout.Button("Hafızaya ekle", GUILayout.Width(110)))
        {
            string value = Regex.Replace((memoryDraft ?? "").Trim(), @"^[-–—•]\s*", "").Trim();
            if (value.Length > 0)
            {
                data.memories.Add(value);
                memoryDraft = "";
                ApplyMemoryToPrompt();
                Save();
                memoryStatus = "Not eklendi.";
            }
        }
        GUILayout.EndHorizontal();

        GUILayout.BeginHorizontal();
        if (GUILayout.Button("Sohbete uygula", GUILayout.Width(120))) ApplyMemoryToPrompt();
        if (GUILayout.Button("Benzerleri birleştir", GUILayout.Width(155)))
        {
            int merged = MergeSimilarMemories();
            memoryStatus = merged > 0 ? merged + " benzer not birleştirildi; " + data.memories.Count + " not kaldı." : "Birleştirilecek benzer not yok.";
            Debug.Log("[Mate Companion] Benzer hafiza notlari birlestirildi: " + merged);
        }
        if (GUILayout.Button("Anımsat (F7 panel)", GUILayout.Width(140))) StartLearningNow();
        GUILayout.EndHorizontal();
        bool al = GUILayout.Toggle(data.autoLearnEnabled, " Günlükten otomatik öğren");
        if (al != data.autoLearnEnabled) { data.autoLearnEnabled = al; Save(); }
        GUILayout.Label("Son öğrenme: " + (string.IsNullOrEmpty(memoryStatus) ? "henüz yok." : memoryStatus));

        if (editingMemoryIndex >= 0 && editingMemoryIndex < data.memories.Count)
        {
            GUILayout.BeginVertical("box");
            GUILayout.Label("Not düzenleniyor:");
            memoryEditDraft = GUILayout.TextField(memoryEditDraft ?? "", GUILayout.MinHeight(26));
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Kaydet", GUILayout.Width(80)))
            {
                string v = (memoryEditDraft ?? "").Trim();
                if (v.Length > 0) { data.memories[editingMemoryIndex] = v; memoryStatus = "Not güncellendi."; ApplyMemoryToPrompt(); Save(); }
                editingMemoryIndex = -1;
                memoryEditDraft = "";
            }
            if (GUILayout.Button("İptal", GUILayout.Width(70))) { editingMemoryIndex = -1; memoryEditDraft = ""; }
            GUILayout.EndHorizontal();
            GUILayout.EndVertical();
        }

        var searchTokens = TokenizeTr(memorySearch);
        int shown = 0;
        int editIndexClick = -1;
        int deleteIndexClick = -1;
        for (int i = 0; i < data.memories.Count; i++)
        {
            string m = data.memories[i] ?? "";
            if (searchTokens.Count > 0 && CountTokenMatches(searchTokens, TokenizeTr(m)) == 0) continue;
            shown++;
            if (shown > 60) continue;
            GUILayout.BeginHorizontal();
            GUILayout.Label("- " + Shorten(m, 88), GUILayout.ExpandWidth(true));
            if (GUILayout.Button("Düzenle", GUILayout.Width(64))) editIndexClick = i;
            if (GUILayout.Button("Sil", GUILayout.Width(42))) deleteIndexClick = i;
            GUILayout.EndHorizontal();
        }
        if (shown == 0) GUILayout.Label(searchTokens.Count > 0 ? "Aramaya uyan not yok." : "Henüz hafıza notu yok.");
        else if (shown > 60) GUILayout.Label("... ve " + (shown - 60) + " not daha (aramayı daralt).");
        if (editIndexClick >= 0) { editingMemoryIndex = editIndexClick; memoryEditDraft = data.memories[editIndexClick]; }
        if (deleteIndexClick >= 0)
        {
            data.memories.RemoveAt(deleteIndexClick);
            if (editingMemoryIndex == deleteIndexClick) { editingMemoryIndex = -1; memoryEditDraft = ""; }
            else if (editingMemoryIndex > deleteIndexClick) editingMemoryIndex--;
            ApplyMemoryToPrompt();
            Save();
            memoryStatus = "Not silindi.";
            return;
        }

        GUILayout.Space(8);
        GUILayout.Label("== Günlük (" + data.diary.Count + " kayıt) ==");
        noteDraft = GUILayout.TextField(noteDraft ?? "", GUILayout.MinHeight(26));
        GUILayout.BeginHorizontal();
        if (GUILayout.Button("Günlüğe kaydet", GUILayout.Width(135)))
        {
            string value = (noteDraft ?? "").Trim();
            if (value.Length > 0)
            {
                data.diary.Insert(0, new DiaryEntry { time = DateTime.Now.ToString("yyyy-MM-dd HH:mm"), user = "", mate = "", note = value });
                if (data.diary.Count > 300) data.diary.RemoveRange(300, data.diary.Count - 300);
                data.pendingLearn++;
                noteDraft = "";
                Save();
            }
        }
        if (GUILayout.Button("Günlüğü dışa aktar (.txt)", GUILayout.Width(190))) ExportDiaryToFile();
        if (GUILayout.Button("Yedek al (.json)", GUILayout.Width(130))) BackupDataToFile();
        GUILayout.EndHorizontal();
        if (!string.IsNullOrEmpty(dataStatus)) GUILayout.Label(Shorten(dataStatus, 150));
        GUILayout.Label("Komutlar: 'unut: kedimin adı' / 'hafızandan kedimi sil' / 'hepsini unut'.");

        int diaryShown = 0;
        foreach (var entry in data.diary)
        {
            if (entry == null) continue;
            if (!string.IsNullOrEmpty(memorySearch) && searchTokens.Count > 0)
            {
                string combined = (entry.user ?? "") + " " + (entry.mate ?? "") + " " + (entry.note ?? "");
                if (CountTokenMatches(searchTokens, TokenizeTr(combined)) == 0) continue;
            }
            if (++diaryShown > 40) break;
            GUILayout.BeginVertical("box");
            GUILayout.Label(entry.time ?? "");
            if (!string.IsNullOrEmpty(entry.user)) GUILayout.Label("Sen: " + Shorten(entry.user, 180));
            if (!string.IsNullOrEmpty(entry.mate)) GUILayout.Label("Yoldaş: " + Shorten(entry.mate, 180));
            if (!string.IsNullOrEmpty(entry.note)) GUILayout.Label(Shorten(entry.note, 160));
            GUILayout.EndVertical();
        }
        if (data.diary.Count > 40) GUILayout.Label("... en yeni 40 kayıt gösteriliyor; tamamı için günlüğü dışa aktar.");
    }

    // ---------- tab 2: desktop tools ----------

    void DrawDesktopTab()
    {
        GUILayout.Label("== Mikrofon, ekran ve yardımcı ==");
        GUILayout.BeginHorizontal();
        if (GUILayout.Button("Ekranı anlat (F11)", GUILayout.Width(155))) AskAboutScreen();
        bool barge = GUILayout.Toggle(data.bargeInEnabled, " Konuşunca sus");
        if (barge != data.bargeInEnabled) { data.bargeInEnabled = barge; Save(); }
        GUILayout.EndHorizontal();
        GUILayout.Label("Mikrofon: F6 basılı tut, konuş, bırak. " + voiceStatus);
        GUILayout.Label(screenStatus + (helperReady ? " | Yardımcı hazır (" + helperVersion + ")." : (helperStarting ? " | Yardımcı başlatılıyor..." : " | Yardımcı yok.")));

        GUILayout.Space(6);
        GUILayout.Label("== Eller serbest uyandırma ==");
        bool wakeOn = GUILayout.Toggle(data.wakeWordEnabled, " Uyandırma kelimesiyle dinle (eller serbest)");
        if (wakeOn != data.wakeWordEnabled) { data.wakeWordEnabled = wakeOn; Save(); }
        GUILayout.BeginHorizontal();
        GUILayout.Label("Uyandırma kelimesi:", GUILayout.Width(135));
        if (string.IsNullOrEmpty(wakePhraseDraft)) wakePhraseDraft = data.wakePhrase ?? "yuki";
        wakePhraseDraft = GUILayout.TextField(wakePhraseDraft ?? "", GUILayout.Width(150));
        if (GUILayout.Button("Kaydet", GUILayout.Width(70)))
        {
            string p = (wakePhraseDraft ?? "").Trim();
            data.wakePhrase = p.Length > 0 ? p : "yuki";
            wakePhraseDraft = data.wakePhrase;
            Save();
        }
        GUILayout.EndHorizontal();
        GUILayout.Label(wakeUiStatus + " Örn: 'Hey " + (data.wakePhrase ?? "yuki") + ", saat kaç?' diyebilirsin. Mikrofon açık kalır.");

        GUILayout.Space(6);
        GUILayout.Label("== Hatırlatıcı ==");
        GUILayout.BeginHorizontal();
        reminderTextDraft = GUILayout.TextField(reminderTextDraft ?? "", GUILayout.ExpandWidth(true));
        GUILayout.Label("dk:", GUILayout.Width(24));
        reminderMinutesDraft = GUILayout.TextField(reminderMinutesDraft ?? "", GUILayout.Width(36));
        if (GUILayout.Button("Hatırlat", GUILayout.Width(80))) AddReminderFromPanel();
        GUILayout.EndHorizontal();
        if (data.reminders != null && data.reminders.Count > 0) GUILayout.Label("Hatırlatıcılar: " + ReminderSummary());

        GUILayout.Space(6);
        GUILayout.Label("== Gezinti (DesktopCompanion fikri) ==");
        GUILayout.BeginHorizontal();
        bool strollOn = stroller != null ? stroller.EnableLocomotion : data.strollEnabled;
        if (GUILayout.Button(strollOn ? "Gezinti: açık" : "Gezinti: kapalı", GUILayout.Width(120)))
        {
            data.strollOverride = true;
            data.strollEnabled = !strollOn;
            ApplyStroll();
            Save();
        }
        if (GUILayout.Button("Şimdi yürü", GUILayout.Width(110))) TriggerStrollNow();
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

        GUILayout.Space(6);
        GUILayout.Label("== Masaüstü bilgileri ==");
        if (!string.IsNullOrEmpty(desktopLine)) GUILayout.Label(Shorten(desktopLine, 200));
        GUILayout.Label("Yerel komutlar (LLM'e gitmeden çalışır): 'sesi kıs / aç / %30 yap', 'sessize al', 'müziği durdur / duraklat / başlat / sonraki / önceki', 'tarayıcıyı aç', 'YouTube aç', 'not defterini aç', 'hesap makinesini aç', '5 dakika sonra ilacı içmeyi hatırlat', 'kedimin adını unut'.");
    }

    // ---------- tab 3: connections, update, autostart ----------

    void DrawConnectionTab()
    {
        GUILayout.Label("== Telefondan erişim (Telegram) ==");
        GUILayout.Label("Telegram'da @BotFather ile kendi botunu oluştur, aldığın tokeni buraya yapıştırıp 'Bağla' de. Token yalnızca bu bilgisayarda saklanır.");
        GUILayout.Label("Durum: " + telegramUiStatus);
        GUILayout.BeginHorizontal();
        telegramTokenDraft = GUILayout.PasswordField(telegramTokenDraft ?? "", '*', GUILayout.ExpandWidth(true));
        if (GUILayout.Button("Bağla / Kaydet", GUILayout.Width(125))) TelegramConfigure();
        if (GUILayout.Button("Bağlantıyı kes", GUILayout.Width(115))) TelegramDisconnect();
        GUILayout.EndHorizontal();
        bool fwd = GUILayout.Toggle(data.forwardProactiveToPhone, " Kendiliğinden mesajları ve hatırlatıcıları da telefona gönder");
        if (fwd != data.forwardProactiveToPhone) { data.forwardProactiveToPhone = fwd; Save(); }
        GUILayout.Label("Bağlandıktan sonra telefondan botuna ilk mesajı yaz; bilgisayardaki yoldaşınla eşleşir. Ses/müzik/hatırlatıcı komutları telefondan da çalışır.");

        GUILayout.Space(8);
        GUILayout.Label("== Güncelleme ==");
        GUILayout.Label("Bu sürüm: " + CompanionVersion + " | " + updateStatus);
        GUILayout.BeginHorizontal();
        if (GUILayout.Button("Güncellemeyi denetle", GUILayout.Width(165))) CheckForUpdates();
        if (updateAvailable && GUILayout.Button("Güncellemeyi indir", GUILayout.Width(150))) OpenUpdateDownload();
        GUILayout.EndHorizontal();
        GUILayout.Label("Güncellemeler GitHub'daki " + UpdateRepo + " deposunun sürümlerinden denetlenir; kurulum dosyası aynı klasöre güncelleme olarak kurulur.");

        GUILayout.Space(8);
        GUILayout.Label("== Windows ile başlatma ==");
        GUILayout.BeginHorizontal();
        autostartOn = GUILayout.Toggle(autostartOn, " Açılışta başlat");
        if (GUILayout.Button("Uygula", GUILayout.Width(70))) SetAutostart(!IsAutostartEnabled());
        GUILayout.EndHorizontal();
        GUILayout.Label("Açılış: " + autostartStatus + ".");
        GUILayout.Label("Veri dosyası: " + StoragePath);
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
