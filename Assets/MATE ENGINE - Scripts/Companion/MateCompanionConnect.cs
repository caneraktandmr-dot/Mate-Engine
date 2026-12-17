using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;
using UnityEngine.Networking;

/// <summary>
/// Phone bridge (personal Telegram bot through the local helper), GitHub release update check, and
/// diary export / JSON backup. The bot token is stored only by the helper in its own local config file,
/// is never logged and never returned by the status endpoints.
/// </summary>
public partial class MateCompanionExtras
{
    public const string CompanionVersion = "1.5.0";
    const string UpdateRepo = "caneraktandmr-dot/Mate-Engine";

    // ---------- Telegram ----------
    [Serializable]
    class TelegramStatusReply
    {
        public bool ok;
        public bool enabled;
        public bool has_token;
        public bool paired;
        public string username;
        public string last_error;
        public int pending;
        public string error;
    }

    [Serializable]
    class TelegramMessage
    {
        public long id;
        public string text;
        public string from;
        public double ts;
    }

    [Serializable]
    class TelegramPollReply
    {
        public bool ok;
        public bool enabled;
        public bool has_token;
        public bool paired;
        public string username;
        public string last_error;
        public List<TelegramMessage> messages;
    }

    [Serializable]
    class TelegramConfigPayload
    {
        public string token;
        public bool enabled;
    }

    [Serializable]
    class TextPayload
    {
        public string text;
    }

    string telegramTokenDraft = "";
    string telegramUiStatus = "Telegram bağlı değil.";
    bool telegramEnabled;
    bool telegramHasToken;
    bool telegramPaired;
    string telegramUsername = "";
    string telegramLastError = "";
    bool telegramStatusBusy;
    bool telegramPollBusy;
    float nextTelegramStatusAt;
    float nextTelegramPollAt;
    bool pendingTelegramReply;
    bool telegramLoggedInboxOnce;
    bool telegramLoggedNotConfiguredOnce;

    void UpdateTelegram()
    {
        if (!helperReady) return;
        float now = Time.realtimeSinceStartup;
        if (!telegramStatusBusy && now >= nextTelegramStatusAt)
        {
            nextTelegramStatusAt = now + 6f;
            StartCoroutine(TelegramStatusRoutine());
        }
        if (!telegramPollBusy && now >= nextTelegramPollAt && (telegramEnabled || telegramHasToken))
        {
            nextTelegramPollAt = now + 1.6f;
            StartCoroutine(TelegramPollRoutine());
        }
    }

    IEnumerator TelegramStatusRoutine()
    {
        telegramStatusBusy = true;
        using (var req = UnityWebRequest.Get(HelperBaseUrl + "telegram/status"))
        {
            req.timeout = 4;
            yield return req.SendWebRequest();
            if (req.result == UnityWebRequest.Result.Success)
            {
                TelegramStatusReply r = null;
                try { r = JsonUtility.FromJson<TelegramStatusReply>(req.downloadHandler.text); } catch { }
                if (r != null && r.ok) ApplyTelegramStatus(r.enabled, r.has_token, r.paired, r.username, r.last_error);
            }
        }
        telegramStatusBusy = false;
    }

    void ApplyTelegramStatus(bool enabled, bool hasToken, bool paired, string username, string lastError)
    {
        telegramEnabled = enabled;
        telegramHasToken = hasToken;
        telegramPaired = paired;
        telegramUsername = username ?? "";
        telegramLastError = lastError ?? "";
        if (!telegramHasToken)
            telegramUiStatus = "Telegram bağlı değil. @BotFather'dan aldığın bot tokenini girip 'Bağla' de.";
        else if (!telegramPaired)
            telegramUiStatus = "Bot hazır (@" + (telegramUsername.Length > 0 ? telegramUsername : "?") + "). Telefondan botuna ilk mesajı yaz; bu bilgisayarla eşleşsin.";
        else if (!string.IsNullOrEmpty(telegramLastError))
            telegramUiStatus = "Bağlı (@" + telegramUsername + "), son hata: " + lastError;
        else
            telegramUiStatus = "Bağlı: @" + (telegramUsername.Length > 0 ? telegramUsername : "?") + ". Telefondan yazabilirsin; yanıtlar oraya da gider.";
    }

    IEnumerator TelegramPollRoutine()
    {
        telegramPollBusy = true;
        using (var req = UnityWebRequest.Get(HelperBaseUrl + "telegram/poll"))
        {
            req.timeout = 6;
            yield return req.SendWebRequest();
            if (req.result == UnityWebRequest.Result.Success)
            {
                TelegramPollReply r = null;
                try { r = JsonUtility.FromJson<TelegramPollReply>(req.downloadHandler.text); } catch { }
                if (r != null && r.ok)
                {
                    ApplyTelegramStatus(r.enabled, r.has_token, r.paired, r.username, r.last_error);
                    if (r.messages != null && r.messages.Count > 0)
                    {
                        foreach (var msg in r.messages)
                        {
                            string text = (msg != null && msg.text != null) ? msg.text.Trim() : "";
                            if (text.Length == 0) continue;
                            if (!telegramLoggedInboxOnce)
                            {
                                telegramLoggedInboxOnce = true;
                                Debug.Log("[Mate Companion] Telefondan mesaj alindi: " + Shorten(text, 80));
                            }
                            ProcessUserTextFromSource(text, "telegram");
                        }
                    }
                }
                else
                {
                    var status = req.downloadHandler.text ?? "";
                    if (status.IndexOf("bilinmeyen yol", StringComparison.OrdinalIgnoreCase) >= 0 && !telegramLoggedNotConfiguredOnce)
                    {
                        telegramLoggedNotConfiguredOnce = true;
                        telegramUiStatus = "Yardımcı eski sürüm olabilir; Telegram için yardımcıyı yeniden başlat.";
                    }
                }
            }
        }
        telegramPollBusy = false;
    }

    void TelegramConfigure()
    {
        if (!helperReady) { telegramUiStatus = "Yardımcı hazır değil; biraz sonra tekrar dene."; return; }
        if (telegramStatusBusy) return;
        StartCoroutine(TelegramConfigRoutine((telegramTokenDraft ?? "").Trim(), true));
    }

    void TelegramDisconnect()
    {
        if (!helperReady) { telegramUiStatus = "Yardımcı hazır değil."; return; }
        if (telegramStatusBusy) return;
        StartCoroutine(TelegramDisconnectRoutine());
    }

    IEnumerator TelegramConfigRoutine(string token, bool enabled)
    {
        telegramStatusBusy = true;
        telegramUiStatus = "Telegram'a bağlanıyor...";
        var payload = new TelegramConfigPayload { token = token ?? "", enabled = enabled };
        byte[] body = Encoding.UTF8.GetBytes(JsonUtility.ToJson(payload));
        using (var req = new UnityWebRequest(HelperBaseUrl + "telegram/config", "POST"))
        {
            req.uploadHandler = new UploadHandlerRaw(body);
            req.downloadHandler = new DownloadHandlerBuffer();
            req.SetRequestHeader("Content-Type", "application/json");
            req.timeout = 30;
            yield return req.SendWebRequest();
            TelegramStatusReply r = null;
            try { r = JsonUtility.FromJson<TelegramStatusReply>(req.downloadHandler.text); } catch { }
            if (r != null && r.has_token && r.ok)
            {
                telegramTokenDraft = "";
                ApplyTelegramStatus(r.enabled, r.has_token, r.paired, r.username, r.last_error);
                Debug.Log("[Mate Companion] Telegram baglantisi kuruldu: bot @" + (r.username ?? "") + ", esli=" + r.paired);
                if (!string.IsNullOrEmpty(r.error)) telegramUiStatus = r.error;
            }
            else
            {
                string err = r != null && !string.IsNullOrEmpty(r.error) ? r.error : (r != null && !string.IsNullOrEmpty(r.last_error) ? r.last_error : (req.error ?? "yanıt geçersiz"));
                telegramUiStatus = "Bağlanamadı: " + err;
                Debug.LogWarning("[Mate Companion] Telegram baglanamadi: " + err);
            }
        }
        telegramStatusBusy = false;
    }

    IEnumerator TelegramDisconnectRoutine()
    {
        telegramStatusBusy = true;
        byte[] body = Encoding.UTF8.GetBytes("{}");
        using (var req = new UnityWebRequest(HelperBaseUrl + "telegram/disconnect", "POST"))
        {
            req.uploadHandler = new UploadHandlerRaw(body);
            req.downloadHandler = new DownloadHandlerBuffer();
            req.SetRequestHeader("Content-Type", "application/json");
            req.timeout = 10;
            yield return req.SendWebRequest();
            telegramTokenDraft = "";
            ApplyTelegramStatus(false, false, false, "", "");
            telegramUiStatus = "Telegram bağlantısı kesildi; bot tokeni bu bilgisayardan silindi.";
            Debug.Log("[Mate Companion] Telegram baglantisi kesildi ve token silindi.");
        }
        telegramStatusBusy = false;
    }

    IEnumerator SendTelegramRoutine(string text)
    {
        if (!helperReady || string.IsNullOrWhiteSpace(text)) yield break;
        var payload = new TextPayload { text = text };
        byte[] body = Encoding.UTF8.GetBytes(JsonUtility.ToJson(payload));
        using (var req = new UnityWebRequest(HelperBaseUrl + "telegram/send", "POST"))
        {
            req.uploadHandler = new UploadHandlerRaw(body);
            req.downloadHandler = new DownloadHandlerBuffer();
            req.SetRequestHeader("Content-Type", "application/json");
            req.timeout = 20;
            yield return req.SendWebRequest();
            if (req.result != UnityWebRequest.Result.Success)
                Debug.LogWarning("[Mate Companion] Telefona yanit gonderilemedi: " + req.error);
        }
    }

    // ---------- GitHub update check ----------

    [Serializable]
    class GitHubAsset
    {
        public string name;
        public string browser_download_url;
    }

    [Serializable]
    class GitHubRelease
    {
        public string tag_name;
        public string name;
        public string html_url;
        public GitHubAsset[] assets;
    }

    string updateStatus = "Güncelleme denetlenmedi.";
    string updateVersion = "";
    string updateDownloadUrl = "";
    bool updateAvailable;
    bool updateCheckBusy;

    void CheckForUpdates()
    {
        if (updateCheckBusy) return;
        StartCoroutine(CheckForUpdatesRoutine());
    }

    IEnumerator CheckForUpdatesRoutine()
    {
        updateCheckBusy = true;
        updateStatus = "Güncellemeler denetleniyor...";
        using (var req = UnityWebRequest.Get("https://api.github.com/repos/" + UpdateRepo + "/releases/latest"))
        {
            req.timeout = 15;
            req.SetRequestHeader("User-Agent", "YoldasCompanion/" + CompanionVersion);
            req.SetRequestHeader("Accept", "application/vnd.github+json");
            yield return req.SendWebRequest();
            if (req.responseCode == 404)
            {
                updateAvailable = false;
                updateStatus = "Henüz yayınlanmış bir sürüm yok. İlk sürüm yayınlandığında güncelleme buradan indirilebilir.";
            }
            else if (req.result != UnityWebRequest.Result.Success)
            {
                updateAvailable = false;
                updateStatus = "Güncelleme denetlenemedi: " + (string.IsNullOrEmpty(req.error) ? "bağlantı hatası" : req.error);
            }
            else
            {
                GitHubRelease release = null;
                try { release = JsonUtility.FromJson<GitHubRelease>(req.downloadHandler.text); } catch { }
                if (release == null || string.IsNullOrEmpty(release.tag_name))
                {
                    updateStatus = "Güncelleme bilgisi okunamadı.";
                }
                else
                {
                    updateVersion = release.tag_name.Trim();
                    if (IsNewerVersion(updateVersion, CompanionVersion))
                    {
                        updateAvailable = true;
                        updateDownloadUrl = release.html_url ?? "";
                        if (release.assets != null)
                        {
                            foreach (var a in release.assets)
                            {
                                if (a == null || string.IsNullOrEmpty(a.browser_download_url)) continue;
                                string n = (a.name ?? "").ToLowerInvariant();
                                if (n.Contains("kurulum") || n.EndsWith(".exe"))
                                {
                                    updateDownloadUrl = a.browser_download_url;
                                    break;
                                }
                            }
                        }
                        updateStatus = "Yeni sürüm hazır: " + updateVersion + " (bu sürüm " + CompanionVersion + ").";
                        Debug.Log("[Mate Companion] Guncelleme bulundu: " + updateVersion + " (mevcut " + CompanionVersion + ")");
                    }
                    else
                    {
                        updateAvailable = false;
                        updateStatus = "Güncelsin (sürüm " + CompanionVersion + ", en son yayın " + updateVersion + ").";
                        Debug.Log("[Mate Companion] Guncelleme yok: mevcut " + CompanionVersion + ", en son " + updateVersion);
                    }
                }
            }
        }
        updateCheckBusy = false;
    }

    static bool IsNewerVersion(string candidate, string current)
    {
        try
        {
            string a = (candidate ?? "").Trim().TrimStart('v', 'V');
            string b = (current ?? "").Trim().TrimStart('v', 'V');
            int cutA = a.IndexOfAny(new[] { '-', '+' });
            int cutB = b.IndexOfAny(new[] { '-', '+' });
            if (cutA >= 0) a = a.Substring(0, cutA);
            if (cutB >= 0) b = b.Substring(0, cutB);
            string[] pa = a.Split('.');
            string[] pb = b.Split('.');
            for (int i = 0; i < 4; i++)
            {
                int va = 0, vb = 0;
                if (i < pa.Length) int.TryParse(pa[i], out va);
                if (i < pb.Length) int.TryParse(pb[i], out vb);
                if (va != vb) return va > vb;
            }
            return false;
        }
        catch { return false; }
    }

    void OpenUpdateDownload()
    {
        if (string.IsNullOrEmpty(updateDownloadUrl)) { updateStatus = "İndirilecek güncelleme bağlantısı yok."; return; }
        try
        {
            Application.OpenURL(updateDownloadUrl);
            Debug.Log("[Mate Companion] Guncelleme indirme baglantisi acildi: " + updateDownloadUrl);
        }
        catch (Exception e) { updateStatus = "Bağlantı açılamadı: " + e.Message; }
    }

    // ---------- diary export & backup ----------

    string dataStatus = "";

    string ExportDiaryToFile()
    {
        try
        {
            string folder = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            if (string.IsNullOrEmpty(folder)) folder = Application.persistentDataPath;
            Directory.CreateDirectory(folder);
            string path = Path.Combine(folder, "YoldasGunluk_" + DateTime.Now.ToString("yyyyMMdd_HHmm") + ".txt");
            var sb = new StringBuilder();
            sb.AppendLine("Yoldaş Günlüğü - " + DateTime.Now.ToString("dd.MM.yyyy HH:mm"));
            sb.AppendLine("Kayıt sayısı: " + (data.diary != null ? data.diary.Count : 0));
            sb.AppendLine(new string('=', 48));
            if (data.diary != null)
            {
                foreach (var e in data.diary)
                {
                    if (e == null) continue;
                    sb.AppendLine("[" + (e.time ?? "") + "]" + (string.IsNullOrEmpty(e.note) ? "" : " (" + e.note + ")"));
                    if (!string.IsNullOrEmpty(e.user)) sb.AppendLine("Sen: " + e.user);
                    if (!string.IsNullOrEmpty(e.mate)) sb.AppendLine("Yoldaş: " + e.mate);
                    sb.AppendLine();
                }
            }
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
            dataStatus = "Günlük dışa aktarıldı: " + path;
            Debug.Log("[Mate Companion] Gunluk disa aktarildi: " + path);
            return path;
        }
        catch (Exception e)
        {
            dataStatus = "Günlük dışa aktarılamadı: " + e.Message;
            Debug.LogWarning("[Mate Companion] Gunluk disa aktarilamadi: " + e.Message);
            return null;
        }
    }

    string BackupDataToFile()
    {
        try
        {
            string folder = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            if (string.IsNullOrEmpty(folder)) folder = Application.persistentDataPath;
            Directory.CreateDirectory(folder);
            string path = Path.Combine(folder, "YoldasYedek_" + DateTime.Now.ToString("yyyyMMdd_HHmm") + ".json");
            data.version = 4;
            File.WriteAllText(path, JsonUtility.ToJson(data, true), new UTF8Encoding(false));
            dataStatus = "Yedek alındı: " + path;
            Debug.Log("[Mate Companion] Yedek alindi: " + path);
            return path;
        }
        catch (Exception e)
        {
            dataStatus = "Yedek alınamadı: " + e.Message;
            Debug.LogWarning("[Mate Companion] Yedek alinamadi: " + e.Message);
            return null;
        }
    }
}
