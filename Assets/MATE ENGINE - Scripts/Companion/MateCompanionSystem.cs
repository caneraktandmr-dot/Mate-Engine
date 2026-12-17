using System;
using System.Collections;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using LLMUnitySamples;
using UnityEngine;

/// <summary>
/// Local commands that never need the LLM: volume / media keys, opening whitelisted apps and sites, spoken
/// reminders and "unut ..." memory deletion. Typed messages are intercepted inside ChatBot's submit handler;
/// voice and phone messages come through ProcessUserTextFromSource. Also installs the ChatBot partial/submit
/// hooks used for streaming TTS and relevant memory retrieval.
/// </summary>
public partial class MateCompanionExtras
{
    bool chatHooksInstalled;
    bool dryRunSystemCommands;
    bool dryRunInit;
    string lastSystemAction = "";

    const byte VK_VOLUME_MUTE = 0xAD;
    const byte VK_VOLUME_DOWN = 0xAE;
    const byte VK_VOLUME_UP = 0xAF;
    const byte VK_MEDIA_NEXT_TRACK = 0xB0;
    const byte VK_MEDIA_PREV_TRACK = 0xB1;
    const byte VK_MEDIA_STOP = 0xB2;
    const byte VK_MEDIA_PLAY_PAUSE = 0xB3;
    const uint KEYEVENTF_KEYUP = 0x0002;

    [DllImport("user32.dll", SetLastError = false)]
    static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

    [DllImport("winmm.dll")]
    static extern int waveOutSetVolume(IntPtr hwo, uint dwVolume);

    void EnsureDryRunFlag()
    {
        if (dryRunInit) return;
        dryRunInit = true;
        try { dryRunSystemCommands = Environment.GetEnvironmentVariable("MATE_SYSTEM_DRY_RUN") == "1"; }
        catch { dryRunSystemCommands = false; }
    }

    void EnsureChatHooks()
    {
        CacheChatBotReflection();
        if (chatBot == null || chatHooksInstalled) return;
        chatHooksInstalled = true;
        chatBot.aiPartialHook = OnChatPartial;
        ChatBot.preSubmitHook = OnPreSubmitMessage;
        ChatBot.interceptSubmit = HandleChatIntercept;
        UnityEngine.Debug.Log("[Mate Companion] Sohbet kancalari kuruldu: cumle cumle seslendirme, ilgili hafiza ve yerel komutlar etkin.");
    }

    void OnPreSubmitMessage(string text)
    {
        lastUserTextForPrompt = text ?? "";
        ApplyMemoryToPrompt();
    }

    // Returning a string answers the typed message locally without calling the LLM; null continues normally.
    string HandleChatIntercept(string text)
    {
        string reply;
        if (!TryHandleDirectCommand(text, out reply)) return null;
        UnityEngine.Debug.Log("[Mate Companion] Dogrudan komut (yazili): " + Shorten(text, 60) + " -> " + Shorten(reply, 90));
        AddDiary(text, reply, "Komut");
        Save();
        if (speakReplies) Speak(reply);
        return reply;
    }

    /// <summary>Single entry point for voice / wake word / phone text. Direct commands are answered locally;
    /// everything else goes to the on-screen chat (with bubbles) and, if wanted, the phone reply is forwarded.</summary>
    void ProcessUserTextFromSource(string text, string source)
    {
        text = (text ?? "").Trim();
        if (text.Length == 0) return;
        string reply;
        if (TryHandleDirectCommand(text, out reply))
        {
            UnityEngine.Debug.Log("[Mate Companion] Dogrudan komut (" + source + "): " + Shorten(text, 60) + " -> " + Shorten(reply, 90));
            AddDiary(text, reply, "Komut (" + source + ")");
            Save();
            SpeakTextDirect(CleanForSpeech(reply));
            if (source == "telegram") StartCoroutine(SendTelegramRoutine(reply));
            return;
        }

        if (mate == null)
        {
            voiceStatus = "LLM hazir degil.";
            if (source == "telegram") StartCoroutine(SendTelegramRoutine("Bilgisayardaki model henüz hazır değil, biraz sonra tekrar yazabilirsin."));
            return;
        }
        if (IsChatBusy() || proactiveBusy || memoryBusy || screenBusy || screenAwaitingReply)
        {
            voiceStatus = "Sohbet mesgul; biraz sonra tekrar dene. Duydugum: " + text;
            UnityEngine.Debug.Log("[Mate Companion] Mesaj gonderilemedi, sohbet mesgul (" + source + "): " + text);
            if (source == "telegram") StartCoroutine(SendTelegramRoutine("Şu an biraz meşgulüm; biraz sonra tekrar yazabilirsin."));
            return;
        }
        if (source == "telegram") pendingTelegramReply = true;
        if (!SendMessageToChat(text))
        {
            if (source == "telegram") pendingTelegramReply = false;
            voiceStatus = "Gonderilemedi; sohbet mesgul.";
            return;
        }
        if (source == "voice" || source == "wake") voiceStatus = "Sen: " + text;
    }

    void AddDiary(string user, string mateText, string note)
    {
        data.diary.Insert(0, new DiaryEntry
        {
            time = DateTime.Now.ToString("yyyy-MM-dd HH:mm"),
            user = user ?? "",
            mate = mateText ?? "",
            note = note ?? ""
        });
        if (data.diary.Count > 300) data.diary.RemoveRange(300, data.diary.Count - 300);
    }

    bool IsQuietNow()
    {
        if (!data.quietHoursEnabled) return false;
        TimeSpan start, end, now = DateTime.Now.TimeOfDay;
        if (!TryParseClock(data.quietStart, out start) || !TryParseClock(data.quietEnd, out end)) return false;
        if (start == end) return false;
        if (start < end) return now >= start && now < end;
        return now >= start || now < end;
    }

    static bool TryParseClock(string value, out TimeSpan time)
    {
        time = default(TimeSpan);
        DateTime dt;
        if (!DateTime.TryParseExact((value ?? "").Trim(), new[] { "H:mm", "HH:mm" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out dt)) return false;
        time = dt.TimeOfDay;
        return true;
    }

    // ---------- direct command parser ----------

    bool TryHandleDirectCommand(string raw, out string ack)
    {
        ack = null;
        string trimmed = (raw ?? "").Trim();
        if (trimmed.Length == 0) return false;
        EnsureDryRunFlag();

        if (TryForgetMemoryCommand(trimmed, out ack)) return true;
        if (TryHandleReminderCommand(trimmed, out ack)) return true;
        if (TryHandlePersonaCommand(trimmed, out ack)) return true;
        if (TryHandleSystemCommand(trimmed, out ack)) return true;
        return false;
    }

    bool TryHandlePersonaCommand(string raw, out string ack)
    {
        ack = null;
        string folded = Regex.Replace(FoldTr(raw), @"\s+", " ").Trim().Trim('.', '!', '?');
        if (Regex.IsMatch(folded, @"^(?:hey )?(?:yuki |yoldas )?(?:esprili|esprikli|takilgan) ol$"))
        {
            ApplyPersonaPreset(3);
            ack = "Tamam, artık daha esprili konuşacağım.";
            return true;
        }
        if (Regex.IsMatch(folded, @"^(?:hey )?(?:yuki |yoldas )?(?:neseli|enerjik|pozitif) ol$"))
        {
            ApplyPersonaPreset(2);
            ack = "Tamam, biraz daha neşeli olacağım.";
            return true;
        }
        if (Regex.IsMatch(folded, @"^(?:hey )?(?:yuki |yoldas )?sakin ol$"))
        {
            ApplyPersonaPreset(1);
            ack = "Tamam, sakin ve dingin bir sesle konuşacağım.";
            return true;
        }
        if (Regex.IsMatch(folded, @"^(?:yoldas |varsayilan |normal |eski )?(?:karakter(?:ine|ini|e)? (?:don|gec|sifirla)|varsayilana don)$") || Regex.IsMatch(folded, @"^karakteri (?:sifirla|varsayilan yap)$"))
        {
            ApplyPersonaPreset(0);
            ack = "Tamam, varsayılan Yoldaş karakterine döndüm.";
            return true;
        }
        return false;
    }

    // "beş dakika", "on beş saniye", "yirmi dakika"... small offline ASR writes most numbers as words.
    static int ParseTrNumberPhrase(string phrase)
    {
        int total = 0;
        foreach (string rawWord in (phrase ?? "").ToLower(new CultureInfo("tr-TR")).Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries))
        {
            string w = FoldTr(rawWord);
            switch (w)
            {
                case "bir": total += 1; break;
                case "iki": total += 2; break;
                case "uc": total += 3; break;
                case "dort": total += 4; break;
                case "bes": total += 5; break;
                case "alti": total += 6; break;
                case "yedi": total += 7; break;
                case "sekiz": total += 8; break;
                case "dokuz": total += 9; break;
                case "on": total += 10; break;
                case "yirmi": total += 20; break;
                case "otuz": total += 30; break;
                case "kirk": total += 40; break;
                case "elli": total += 50; break;
                case "altmis": total += 60; break;
                case "yetmis": total += 70; break;
                case "seksen": total += 80; break;
                case "doksan": total += 90; break;
                case "yuz": total = (total == 0 ? 1 : total) * 100; break;
            }
        }
        return total;
    }

    static string ReplaceNumberWordsBeforeTime(string lower)
    {
        const string num = @"(?:bir|iki|[üu]ç|d[öo]rt|be[şs]|alt[ıi]|yedi|sekiz|dokuz|on|yirmi|otuz|k[ıi]rk|elli|altm[ıi][şs]|yetmi[şs]|seksen|doksan|y[üu]z)";
        string pattern = @"\b(" + num + @"(?:\s+" + num + @"){0,3})\s+(?=(?:dakika|dk|dak|saniye|sn|saat)\b)";
        return Regex.Replace(lower, pattern, m => ParseTrNumberPhrase(m.Groups[1].Value).ToString(CultureInfo.InvariantCulture) + " ");
    }

    bool TryHandleReminderCommand(string raw, out string ack)
    {
        ack = null;
        string lower = Regex.Replace((raw ?? "").ToLower(new CultureInfo("tr-TR")), @"\s+", " ").Trim();
        if (!Regex.IsMatch(lower, @"hat[iı]rlat|an[iı]msat")) return false;
        lower = Regex.Replace(lower, @"\byar[ıi]m\s+saat\b", "30 dakika");
        lower = Regex.Replace(lower, @"\bçeyrek\s+saat\b", "15 dakika");
        lower = ReplaceNumberWordsBeforeTime(lower);
        Match mA = Regex.Match(lower, @"(\d+)\s*(dakika|dk|dak|saniye|sn|saat)\s*(?:sonra|içinde|icinde)?\s*(?:bana\s+)?(.*?)\s*(?:hatırlat|hatirlat|anımsat|anim sat|animsat)(?:ır mısın|ir misin|abilir misin)?[.!?]*\s*$");
        Match mB = Regex.Match(lower, @"(?:bana\s+)?(.+?)\s+(\d+)\s*(dakika|dk|dak|saniye|sn|saat)\s*(?:sonra|içinde|icinde)?\s*(?:hatırlat|hatirlat|anımsat|animsat)");
        int amount = 0; string unit = ""; string content = "";
        string aContent = mA.Success ? (mA.Groups[3].Value ?? "").Trim() : "";
        if (mA.Success && aContent.Length > 0)
        {
            int.TryParse(mA.Groups[1].Value, out amount);
            unit = mA.Groups[2].Value;
            content = aContent;
        }
        else if (mB.Success)
        {
            content = (mB.Groups[1].Value ?? "").Trim();
            int.TryParse(mB.Groups[2].Value, out amount);
            unit = mB.Groups[3].Value;
        }
        else if (mA.Success)
        {
            int.TryParse(mA.Groups[1].Value, out amount);
            unit = mA.Groups[2].Value;
            content = "";
        }
        else
        {
            return false; // mentions a reminder without a delay: normal chat
        }
        content = Regex.Replace(content ?? "", @"^(?:bana|bunu|şunu|sunu)\s+", "", RegexOptions.IgnoreCase).Trim(' ', ',', ':', '-', '\'');
        content = Regex.Replace(content, @"\s+(?:diye|diyeceğim|diyecegim)$", "", RegexOptions.IgnoreCase).Trim();
        if (content.Length == 0 || content == "bunu" || content == "şunu" || content == "sunu")
        {
            ack = "Neyi hatırlatmamı istersin? Örneğin: '5 dakika sonra ilaç içmeyi hatırlat'.";
            return true;
        }
        if (amount <= 0) amount = 1;
        TimeSpan delay;
        string unitLong;
        if (unit == "saniye" || unit == "sn") { delay = TimeSpan.FromSeconds(Mathf.Min(amount, 86400)); unitLong = amount + " saniye"; }
        else if (unit == "saat") { delay = TimeSpan.FromHours(Mathf.Min(amount, 720)); unitLong = amount + " saat"; }
        else { delay = TimeSpan.FromMinutes(Mathf.Min(amount, 43200)); unitLong = amount + " dakika"; }
        ReminderItem item = AddReminderItem(content, delay);
        ack = "Tamam, " + unitLong + " sonra '" + Shorten(content, 60) + "' diye hatırlatacağım.";
        UnityEngine.Debug.Log("[Mate Companion] Sesli/yazili hatirlatici eklendi: " + unitLong + " sonra (" + item.due + ") - " + content);
        lastSystemAction = "reminder:" + content;
        return true;
    }

    ReminderItem AddReminderItem(string text, TimeSpan delay)
    {
        DateTime due = DateTime.Now.Add(delay);
        var item = new ReminderItem
        {
            id = Guid.NewGuid().ToString("N"),
            due = due.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
            text = Shorten(text ?? "", 160)
        };
        data.reminders.Add(item);
        Save();
        return item;
    }

    bool TryHandleSystemCommand(string raw, out string ack)
    {
        ack = null;
        string folded = Regex.Replace(FoldTr(raw), @"\s+", " ").Trim();
        if (folded.Length == 0) return false;

        // Volume percentage: "sesi %30 yap", "ses seviyesini 40 yap".
        Match mPercent = Regex.Match(folded, @"\bses(?:i|im)?(?:\s+seviyesini)?\s+(?:yuzde\s*)?(\d{1,3})\b");
        if (mPercent.Success && Regex.IsMatch(folded, @"(yap|ayarla|olsun|seviye|yuzde|%)"))
        {
            int percent = 0;
            if (int.TryParse(mPercent.Groups[1].Value, out percent) && percent >= 0 && percent <= 100)
            {
                bool ok = SetSystemVolume(percent);
                ack = ok ? "Sesi yüzde " + percent + " yaptım." : "Ses seviyesini ayarlayamadım; Windows ses aygıtına ulaşamadım.";
                lastSystemAction = "volume:" + percent;
                return true;
            }
        }

        bool mentionsSound = Regex.IsMatch(folded, @"\b(ses|sesi|sessiz|sessize)\b");
        bool mentionsMedia = Regex.IsMatch(folded, @"\b(muzig|muzigi|muzik|sarki|sarkiyi|medya|video|videoyu|parca|parcayi)\b");
        if (mentionsSound)
        {
            bool mute = Regex.IsMatch(folded, @"(sessize|sessiz yap|sesi kapat|sesi kes|sustur)");
            bool down = Regex.IsMatch(folded, @"(sesi|ses)\s*(biraz |hafif |cok |baya )?(kis|azalt|dusur)");
            bool up = Regex.IsMatch(folded, @"(sesi|ses)\s*(biraz |hafif |cok |baya )?(ac|yukselt|artir)");
            if (mute)
            {
                PressKey(VK_VOLUME_MUTE);
                ack = "Sesi kapattım.";
                lastSystemAction = "mute";
                UnityEngine.Debug.Log("[Mate Companion] Sistem komutu: sessize al");
                return true;
            }
            if (down || up)
            {
                int steps = folded.Contains("cok") || folded.Contains("baya") ? 8 : (folded.Contains("biraz") || folded.Contains("hafif") ? 2 : 4);
                byte vk = down ? VK_VOLUME_DOWN : VK_VOLUME_UP;
                for (int i = 0; i < steps; i++) { PressKey(vk); System.Threading.Thread.Sleep(25); }
                ack = down ? (steps >= 8 ? "Sesi bayağı kıstım." : (steps <= 2 ? "Sesi biraz kıstım." : "Sesi kıstım."))
                           : (steps >= 8 ? "Sesi bayağı açtım." : (steps <= 2 ? "Sesi biraz açtım." : "Sesi açtım."));
                lastSystemAction = (down ? "vol_down:" : "vol_up:") + steps;
                UnityEngine.Debug.Log("[Mate Companion] Sistem komutu: " + lastSystemAction);
                return true;
            }
        }

        if (mentionsMedia)
        {
            if (Regex.IsMatch(folded, @"(durdur|kapat|kes|sus)"))
            {
                PressKey(VK_MEDIA_STOP);
                ack = "Müziği durdurdum.";
                lastSystemAction = "media:stop";
                UnityEngine.Debug.Log("[Mate Companion] Sistem komutu: media:stop");
                return true;
            }
            if (Regex.IsMatch(folded, @"(duraklat|beklet)"))
            {
                PressKey(VK_MEDIA_PLAY_PAUSE);
                ack = "Müziği duraklattım.";
                lastSystemAction = "media:play_pause";
                UnityEngine.Debug.Log("[Mate Companion] Sistem komutu: media:play_pause");
                return true;
            }
            if (Regex.IsMatch(folded, @"(baslat|devam|oynat|cal|ac)"))
            {
                PressKey(VK_MEDIA_PLAY_PAUSE);
                ack = "Müziği başlattım.";
                lastSystemAction = "media:play_pause";
                UnityEngine.Debug.Log("[Mate Companion] Sistem komutu: media:play_pause");
                return true;
            }
            if (Regex.IsMatch(folded, @"(sonraki|atla|gec|ileri)"))
            {
                PressKey(VK_MEDIA_NEXT_TRACK);
                ack = "Sonraki parçaya geçtim.";
                lastSystemAction = "media:next";
                UnityEngine.Debug.Log("[Mate Companion] Sistem komutu: media:next");
                return true;
            }
            if (Regex.IsMatch(folded, @"(onceki|geri)"))
            {
                PressKey(VK_MEDIA_PREV_TRACK);
                ack = "Önceki parçaya döndüm.";
                lastSystemAction = "media:prev";
                UnityEngine.Debug.Log("[Mate Companion] Sistem komutu: media:prev");
                return true;
            }
        }

        if (Regex.IsMatch(folded, @"\b(ac|acar|baslat|gotur)\b|(ac|baslat)\s*$"))
        {
            bool wantsOpen = Regex.IsMatch(folded, @"(^|\s)(ac|acar|baslat)(\s|$)");
            if (wantsOpen)
            {
                if (Regex.IsMatch(folded, @"\b(youtube|youtube'?u|youtubeu)\b"))
                    return TryOpenUrl("https://www.youtube.com", "YouTube'u açtım.", out ack);
                if (Regex.IsMatch(folded, @"\b(google|google'?i|googlei)\b") && !folded.Contains("ara"))
                    return TryOpenUrl("https://www.google.com", "Google'ı açtım.", out ack);
                if (Regex.IsMatch(folded, @"\b(tarayici|tarayiciyi|browser|internet|interneti|web)\b"))
                    return TryOpenUrl("https://www.google.com", "Tarayıcıyı açtım.", out ack);
                if (Regex.IsMatch(folded, @"\b(spotify|spotify'?i|spotifyi)\b"))
                    return TryOpenApp("spotify:", "Spotify'ı açtım.", "Spotify'ı açamadım; kurulu olmayabilir.", out ack);
                if (Regex.IsMatch(folded, @"\b(not defteri|not defterini|notepad)\b"))
                    return TryOpenApp("notepad.exe", "Not defterini açtım.", "Not defterini açamadım.", out ack);
                if (Regex.IsMatch(folded, @"\b(hesap makinesi|hesap makinesini|hesap makinasini|calculator|calc)\b"))
                    return TryOpenApp("calc.exe", "Hesap makinesini açtım.", "Hesap makinesini açamadım.", out ack);
                if (Regex.IsMatch(folded, @"\b(paint|boya programini|boyama programini)\b"))
                    return TryOpenApp("mspaint.exe", "Paint'i açtım.", "Paint'i açamadım.", out ack);
                if (Regex.IsMatch(folded, @"\b(dosya gezgini|dosya gezginini|gezginler|explorer)\b"))
                    return TryOpenApp("explorer.exe", "Dosya gezginini açtım.", "Dosya gezginini açamadım.", out ack);
                if (Regex.IsMatch(folded, @"\bayarlar(i|i ac)?\b"))
                    return TryOpenApp("ms-settings:", "Ayarlar'ı açtım.", "Ayarlar'ı açamadım.", out ack);
            }
        }
        return false;
    }

    bool TryOpenUrl(string url, string okText, out string ack)
    {
        EnsureDryRunFlag();
        ack = null;
        if (!Regex.IsMatch(url, @"^https://(www\.)?(youtube\.com|google\.com)(/.*)?$"))
        {
            ack = "Bu adresi güvenlik nedeniyle açmıyorum.";
            return true;
        }
        if (dryRunSystemCommands)
        {
            UnityEngine.Debug.Log("[Mate Companion] Sistem komutu (dry-run): open_url " + url);
            ack = okText;
            lastSystemAction = "open_url:" + url;
            return true;
        }
        try
        {
            Application.OpenURL(url);
            ack = okText;
            lastSystemAction = "open_url:" + url;
            UnityEngine.Debug.Log("[Mate Companion] Sistem komutu: open_url " + url);
        }
        catch (Exception e)
        {
            ack = "Bağlantıyı açamadım: " + e.Message;
        }
        return true;
    }

    bool TryOpenApp(string target, string okText, string failText, out string ack)
    {
        EnsureDryRunFlag();
        if (dryRunSystemCommands)
        {
            UnityEngine.Debug.Log("[Mate Companion] Sistem komutu (dry-run): open_app " + target);
            ack = okText;
            lastSystemAction = "open_app:" + target;
            return true;
        }
        try
        {
            var psi = new ProcessStartInfo { FileName = target, UseShellExecute = true };
            Process.Start(psi);
            ack = okText;
            lastSystemAction = "open_app:" + target;
            UnityEngine.Debug.Log("[Mate Companion] Sistem komutu: open_app " + target);
        }
        catch (Exception e)
        {
            ack = failText + " (" + e.Message + ")";
            UnityEngine.Debug.LogWarning("[Mate Companion] Uygulama acilamadi (" + target + "): " + e.Message);
        }
        return true;
    }

    void PressKey(byte vk)
    {
        EnsureDryRunFlag();
        if (dryRunSystemCommands)
        {
            UnityEngine.Debug.Log("[Mate Companion] Tus (dry-run): 0x" + vk.ToString("X2"));
            return;
        }
        try
        {
            keybd_event(vk, 0, 0, UIntPtr.Zero);
            keybd_event(vk, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
        }
        catch (Exception e)
        {
            UnityEngine.Debug.LogWarning("[Mate Companion] Tus gonderilemedi: " + e.Message);
        }
    }

    bool SetSystemVolume(int percent)
    {
        EnsureDryRunFlag();
        UnityEngine.Debug.Log("[Mate Companion] Sistem komutu: ses seviyesi %" + percent);
        lastSystemAction = "volume_set:" + percent;
        if (dryRunSystemCommands) return true;
        try
        {
            percent = Mathf.Clamp(percent, 0, 100);
            uint value = (uint)(percent / 100.0 * 0xFFFF);
            waveOutSetVolume(IntPtr.Zero, value | (value << 16));
            return true;
        }
        catch (Exception e)
        {
            UnityEngine.Debug.LogWarning("[Mate Companion] Ses seviyesi ayarlanamadi: " + e.Message);
            return false;
        }
    }
}
