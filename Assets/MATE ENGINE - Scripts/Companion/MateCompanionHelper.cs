using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using UnityEngine;
using UnityEngine.Networking;

/// <summary>
/// Bridge to CompanionTools/companion_helper.py: starts it on demand, reads desktop info for the prompt
/// (clock, battery, weather, now playing) and asks for screen OCR text when F11 / "Ekrani anlat" is used.
/// </summary>
public partial class MateCompanionExtras
{
    public int helperPort = 8787;
    // Optional: full path to python.exe for the helper (defaults to edgeTtsPython / found Pythons).
    public string helperPython = "";

    string HelperBaseUrl { get { return "http://127.0.0.1:" + helperPort + "/"; } }

    bool helperReady;
    bool helperStarting;
    System.Diagnostics.Process helperProcess;
    bool helperOwnedByUs;
    string helperVersion = "";
    float helperNextTryAt;

    string desktopContext = "";
    string desktopLine = "";
    bool desktopBusy;
    float nextDesktopAt;
    bool desktopLoggedOnce;

    string screenContext = "";

    [Serializable]
    class HealthReply
    {
        public bool ok;
        public string version;
        public bool vosk;
        public bool ocr;
        public string asr_model;
        public string error;
        public bool wake;
        public string wake_error;
    }

    [Serializable]
    class ScreenReply
    {
        public bool ok;
        public string text;
        public string error;
        public string active_window;
        public int width;
        public int height;
        public float ocr_seconds;
    }

    [Serializable]
    class BatteryReply
    {
        public int percent;
        public bool plugged;
    }

    [Serializable]
    class WeatherReply
    {
        public string city;
        public float temp;
        public string desc;
        public float wind;
    }

    [Serializable]
    class MediaReply
    {
        public string title;
        public string artist;
        public string status;
    }

    [Serializable]
    class DesktopReply
    {
        public bool ok;
        public string now;
        public string time;
        public string date;
        public string active_window;
        public BatteryReply battery;
        public WeatherReply weather;
        public MediaReply media;
        public string error;
    }

    string ResolveHelperScript()
    {
        var candidates = new List<string>();
        string fromEnv = Environment.GetEnvironmentVariable("MATE_COMPANION_HELPER");
        if (!string.IsNullOrEmpty(fromEnv)) candidates.Add(fromEnv);
        string data = Application.dataPath;
        // Editor: <project>/Assets/../CompanionTools ; built game: <game>/MateEngineX_Data/../CompanionTools
        candidates.Add(Path.Combine(data, "..", "CompanionTools", "companion_helper.py"));
        candidates.Add(Path.Combine(data, "..", "..", "CompanionTools", "companion_helper.py"));
        foreach (var c in candidates)
        {
            try { if (!string.IsNullOrEmpty(c) && File.Exists(c)) return Path.GetFullPath(c); }
            catch { /* ignore bad path */ }
        }
        return null;
    }

    string ResolveHelperPython()
    {
        if (!string.IsNullOrEmpty(helperPython))
        {
            try { if (File.Exists(helperPython)) return Path.GetFullPath(helperPython); } catch { }
        }
        string python = ResolvePython(); // same found Python that runs edge-tts
        if (python != null) return python;
        string fromEnv = Environment.GetEnvironmentVariable("MATE_HELPER_PYTHON");
        if (!string.IsNullOrEmpty(fromEnv))
        {
            try { if (File.Exists(fromEnv)) return Path.GetFullPath(fromEnv); } catch { }
        }
        return null;
    }

    IEnumerator EnsureHelperRoutine()
    {
        if (helperReady || helperStarting) yield break;
        helperStarting = true;
        helperNextTryAt = Time.realtimeSinceStartup + 60f;

        // 1) Reuse a helper that is already running (started by the unified launcher or a previous app).
        using (var req = UnityWebRequest.Get(HelperBaseUrl + "health"))
        {
            req.timeout = 2;
            yield return req.SendWebRequest();
            HealthReply existing;
            if (req.result == UnityWebRequest.Result.Success && TryParseHealth(req.downloadHandler.text, out existing))
            {
                helperVersion = existing.version ?? "";
                if (helperVersion == "1.4")
                {
                    helperReady = true;
                    helperOwnedByUs = false;
                    helperStarting = false;
                    Debug.Log("[Mate Companion] Yardimci zaten calisiyor (surum " + helperVersion + "); yeniden kullaniliyor.");
                    yield break;
                }
                // An older helper from a previous run is still on this port: leave it alone and start the new
                // helper on the next port so wake word and Telegram bridge are available.
                helperPort += 1;
                Debug.LogWarning("[Mate Companion] Porttaki yardimci eski surum (" + helperVersion + "); yeni yardimci " + helperPort + " portunda baslatilacak.");
            }
        }

        // 2) Start it from CompanionTools/companion_helper.py.
        string script = ResolveHelperScript();
        string python = ResolveHelperPython();
        if (script == null || python == null)
        {
            helperStarting = false;
            helperOwnedByUs = false;
            Debug.LogWarning("[Mate Companion] Yardimci baslatilamadi: script=" + (script != null ? script : "bulunamadi") + ", python=" + (python != null ? python : "bulunamadi") + ". Mikrofon, ekran okuma ve masaustu bilgileri devre disi kalir.");
            yield break;
        }

        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo
            {
                FileName = python,
                Arguments = "-u \"" + script + "\" --port " + helperPort,
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = Path.GetDirectoryName(script)
            };
            helperProcess = System.Diagnostics.Process.Start(psi);
            helperOwnedByUs = helperProcess != null;
            Debug.Log("[Mate Companion] Yardimci baslatiliyor: " + script + " (python: " + python + ", port " + helperPort + ")");
        }
        catch (Exception e)
        {
            helperStarting = false;
            helperOwnedByUs = false;
            Debug.LogWarning("[Mate Companion] Yardimci baslatilamadi: " + e.Message);
            yield break;
        }

        float deadline = Time.realtimeSinceStartup + 20f;
        bool ok = false;
        while (Time.realtimeSinceStartup < deadline)
        {
            yield return new WaitForSecondsRealtime(0.7f);
            using (var req = UnityWebRequest.Get(HelperBaseUrl + "health"))
            {
                req.timeout = 2;
                yield return req.SendWebRequest();
                HealthReply ready;
                if (req.result == UnityWebRequest.Result.Success && TryParseHealth(req.downloadHandler.text, out ready))
                {
                    helperReady = true;
                    helperVersion = ready.version ?? "";
                    ok = true;
                    Debug.Log("[Mate Companion] Yardimci hazir (surum " + helperVersion + "): ses tanima=" + ready.vosk + ", ekran OCR=" + ready.ocr + ".");
                    break;
                }
            }
            bool exited = false;
            try { exited = helperProcess == null || helperProcess.HasExited; } catch { exited = true; }
            if (exited) break;
        }
        if (!ok)
        {
            Debug.LogWarning("[Mate Companion] Yardimci 20 saniye icinde hazir olmadi. Ayrintilar: " + StorageDir + "companion_helper.log");
            if (helperProcess != null)
            {
                try { if (!helperProcess.HasExited) helperProcess.Kill(); } catch { }
                helperProcess = null;
            }
        }
        helperStarting = false;
    }

    static string StorageDir
    {
        get { return Path.GetDirectoryName(StoragePath) + Path.DirectorySeparatorChar; }
    }

    bool TryParseHealth(string json, out HealthReply health)
    {
        health = null;
        try
        {
            health = JsonUtility.FromJson<HealthReply>(json);
            return health != null && health.ok;
        }
        catch { return false; }
    }

    void StopOwnedHelper()
    {
        if (!helperOwnedByUs || helperProcess == null) return;
        try { if (!helperProcess.HasExited) helperProcess.Kill(); } catch { }
        helperProcess = null;
        helperOwnedByUs = false;
    }

    // ---------- desktop info ----------

    void UpdateDesktopInfo()
    {
        if (helperReady)
        {
            if (!desktopBusy && Time.realtimeSinceStartup >= nextDesktopAt)
            {
                nextDesktopAt = Time.realtimeSinceStartup + 45f;
                StartCoroutine(RefreshDesktopRoutine());
            }
        }
        else if (!helperStarting && Time.realtimeSinceStartup >= helperNextTryAt)
        {
            StartCoroutine(EnsureHelperRoutine());
        }
    }

    IEnumerator RefreshDesktopRoutine()
    {
        desktopBusy = true;
        using (var req = UnityWebRequest.Get(HelperBaseUrl + "desktop"))
        {
            req.timeout = 9;
            yield return req.SendWebRequest();
            if (req.result != UnityWebRequest.Result.Success)
            {
                if (desktopLoggedOnce == false) Debug.LogWarning("[Mate Companion] Masaustu bilgileri alinamadi: " + req.error);
                desktopBusy = false;
                yield break;
            }
            DesktopReply reply = null;
            try { reply = JsonUtility.FromJson<DesktopReply>(req.downloadHandler.text); }
            catch (Exception e) { Debug.LogWarning("[Mate Companion] Masaustu yaniti okunamadi: " + e.Message); }
            if (reply != null && reply.ok)
            {
                desktopLine = BuildDesktopLine(reply);
                string ctx = BuildDesktopContext(reply);
                if (ctx != desktopContext)
                {
                    desktopContext = ctx;
                    ApplyMemoryToPrompt();
                }
                if (!desktopLoggedOnce)
                {
                    desktopLoggedOnce = true;
                    Debug.Log("[Mate Companion] Masaustu bilgileri alindi: " + desktopLine);
                }
            }
        }
        desktopBusy = false;
    }

    static string CleanOneLine(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        return Regex.Replace(s.Replace("\r", " ").Replace("\n", " "), @"\s+", " ").Trim();
    }

    string BuildDesktopLine(DesktopReply r)
    {
        var parts = new List<string>();
        if (!string.IsNullOrEmpty(r.time)) parts.Add("Saat " + r.time);
        if (r.weather != null && !string.IsNullOrEmpty(r.weather.desc)) parts.Add("Hava " + Mathf.RoundToInt(r.weather.temp) + "°C " + r.weather.desc);
        if (r.battery != null && r.battery.percent > 0) parts.Add("Pil %" + r.battery.percent + (r.battery.plugged ? " prizde" : ""));
        if (r.media != null && !string.IsNullOrEmpty(r.media.title)) parts.Add("Calan: " + r.media.title);
        return string.Join(" | ", parts.ToArray());
    }

    string BuildDesktopContext(DesktopReply r)
    {
        var parts = new List<string>();
        string timePart = "Saat: " + (r.time ?? "") + (string.IsNullOrEmpty(r.date) ? "" : ", " + r.date) + ".";
        parts.Add(timePart);
        // JsonUtility turns a JSON null nested object into a default instance (percent 0), so ignore empty batteries.
        if (r.battery != null && r.battery.percent > 0) parts.Add("Pil: %" + r.battery.percent + (r.battery.plugged ? " (prizde, sarj oluyor)." : " (prizde degil, sarjda degil)."));
        if (r.weather != null && !string.IsNullOrEmpty(r.weather.desc))
            parts.Add("Hava" + (string.IsNullOrEmpty(r.weather.city) ? "" : " (" + CleanOneLine(r.weather.city) + ")") + ": " + r.weather.temp.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " derece, " + CleanOneLine(r.weather.desc) + ".");
        if (r.media != null && !string.IsNullOrEmpty(r.media.title))
            parts.Add("Su an calan: " + CleanOneLine(r.media.title) + (string.IsNullOrEmpty(r.media.artist) ? "" : " - " + CleanOneLine(r.media.artist)) + (r.media.status == "paused" ? " (duraklatilmis)." : " (caliyor)."));
        if (!string.IsNullOrEmpty(r.active_window)) parts.Add("Etkin pencere: " + CleanOneLine(r.active_window) + ".");
        return string.Join(" ", parts.ToArray()) + " (Bu bilgileri yalnizca kullanici sorarsa ya da sohbete dogal olarak uyuyorsa kullan.)";
    }

    // ---------- screen understanding (Windows OCR through the helper) ----------

    void AskAboutScreen()
    {
        if (screenBusy) return;
        if (screenAwaitingReply)
        {
            screenStatus = "Ekran sorusunun yaniti bekleniyor...";
            return;
        }
        if (!helperReady)
        {
            screenStatus = helperStarting ? "Yardimci henuz baslatiliyor; biraz sonra tekrar dene." : "Yardimci calismiyor; ekran okunamaz.";
            Debug.LogWarning("[Mate Companion] Ekran okuma: yardimci hazir degil.");
            return;
        }
        if (IsChatBusy() || proactiveBusy || memoryBusy)
        {
            screenStatus = "Sohbet mesgul; ekran sorusunu biraz sonra dene.";
            return;
        }
        StartCoroutine(ScreenRoutine());
    }

    IEnumerator ScreenRoutine()
    {
        screenBusy = true;
        screenStatus = "Ekran okunuyor...";
        string body = "{}";
        byte[] payload = System.Text.Encoding.UTF8.GetBytes(body);
        using (var req = new UnityWebRequest(HelperBaseUrl + "screen", "POST"))
        {
            req.uploadHandler = new UploadHandlerRaw(payload);
            req.downloadHandler = new DownloadHandlerBuffer();
            req.SetRequestHeader("Content-Type", "application/json");
            req.timeout = 30;
            yield return req.SendWebRequest();
            if (req.result != UnityWebRequest.Result.Success)
            {
                screenStatus = "Ekran okunamadi: " + req.error;
                Debug.LogWarning("[Mate Companion] Ekran okuma istegi basarisiz: " + req.error);
                screenBusy = false;
                yield break;
            }
            ScreenReply reply = null;
            try { reply = JsonUtility.FromJson<ScreenReply>(req.downloadHandler.text); }
            catch (Exception e) { Debug.LogWarning("[Mate Companion] Ekran yaniti okunamadi: " + e.Message); }
            if (reply == null || !reply.ok)
            {
                screenStatus = "Ekran okunamadi: " + (reply != null && !string.IsNullOrEmpty(reply.error) ? reply.error : "yanit gecersiz");
                Debug.LogWarning("[Mate Companion] " + screenStatus);
                screenBusy = false;
                yield break;
            }

            string ocr = CleanOneLine(reply.text ?? "");
            if (ocr.Length > 3500) ocr = ocr.Substring(0, 3500) + "...";
            string win = CleanOneLine(reply.active_window ?? "");
            screenContext = "Etkin pencere: " + (win.Length > 0 ? win : "(bilinmiyor)") + "\nEkran metni:\n" + (ocr.Length > 0 ? ocr : "(Ekranda okunabilir yazi bulunamadi.)");
            Debug.Log("[Mate Companion] Ekran okundu: " + ocr.Length + " karakter, cozum=" + reply.width + "x" + reply.height + ", sure=" + reply.ocr_seconds.ToString("0.0") + " sn, pencere='" + win + "'");

            ApplyMemoryToPrompt();
            screenAwaitingReply = true;
            screenBusy = false;
            screenStatus = "Ekran sorusu gonderiliyor (" + ocr.Length + " karakter okundu)...";
            lastActivityAt = Time.realtimeSinceStartup;
            if (!SendMessageToChat("Ekranımda ne var? Kısaca ve doğal Türkçe anlat."))
            {
                screenAwaitingReply = false;
                screenContext = "";
                ApplyMemoryToPrompt();
                screenStatus = "Gonderilemedi; sohbet mesgul. Biraz sonra tekrar dene.";
                Debug.LogWarning("[Mate Companion] Ekran sorusu gonderilemedi (sohbet mesgul).");
                yield break;
            }
            Debug.Log("[Mate Companion] Ekran sorusu sohbete gonderildi.");
        }
    }
}
