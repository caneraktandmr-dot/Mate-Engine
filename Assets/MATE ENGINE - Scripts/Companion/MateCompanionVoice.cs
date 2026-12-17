using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using LLMUnity;
using UnityEngine;
using UnityEngine.Networking;

/// <summary>
/// Microphone conversation (hold F6, speak, release) with offline Turkish speech recognition via the
/// helper, plus barge-in: while Emel is speaking, holding F6 or simply talking into the mic stops her.
/// </summary>
public partial class MateCompanionExtras
{
    const int MicSampleRate = 16000;
    const int MicBufferSeconds = 20;
    const int MicMaxTalkSeconds = 15;

    AudioClip micClip;
    float[] micSamples;
    string micDevice; // null = system default device
    int micTotalSamples;
    int micChannels = 1;
    bool micStarted;
    int micRetryCount;
    bool micWarnedOnce;
    float lastMicRetryAt;
    bool debugVoice;
    float nextDebugVoiceLogAt;

    bool pttActive;
    int pttStartPos;
    float pttStartedAt;
    float voiceAboveSeconds;
    int bargeLastSample = -1;
    float bargeCooldownUntil;
    int busyMicMessageUntil;

    [Serializable]
    class AsrReply
    {
        public bool ok;
        public string text;
        public string error;
        public float seconds;
    }

    // Test/diagnostic hook: when MATE_VOICE_TEST_WAV points to a 16 kHz mono WAV, releasing F6 transcribes that
    // file instead of the live microphone. This exercises the whole voice chat path on machines without a mic.
    static string VoiceTestWav()
    {
        try
        {
            string p = Environment.GetEnvironmentVariable("MATE_VOICE_TEST_WAV");
            if (!string.IsNullOrEmpty(p) && File.Exists(p)) return p;
        }
        catch { }
        return null;
    }

    void UpdateVoice()
    {
        if (Input.GetKeyDown(talkKey)) BeginPushToTalk();
        if (pttActive)
        {
            if (Input.GetKeyUp(talkKey)) { EndPushToTalk(); }
            else if (Time.unscaledTime - pttStartedAt >= MicMaxTalkSeconds) { EndPushToTalk(); }
        }
        UpdateBargeIn();
    }

    string PickMicDevice()
    {
        string[] devices = null;
        try { devices = Microphone.devices; } catch { devices = null; }
        if (devices == null || devices.Length == 0) return "\u0001NONE";
        try { Debug.Log("[Mate Companion] Bulunan mikrofon cihazlari (" + devices.Length + "): " + string.Join(" | ", devices) + (string.IsNullOrWhiteSpace(micDeviceName) ? "" : " [istenen: " + micDeviceName + "]")); } catch { }
        if (string.IsNullOrWhiteSpace(micDeviceName)) return null; // default device
        string wanted = micDeviceName.Trim();
        foreach (string d in devices)
        {
            if (!string.IsNullOrEmpty(d) && d.IndexOf(wanted, StringComparison.OrdinalIgnoreCase) >= 0) return d;
        }
        return null; // configured name not connected: fall back to default device
    }

    bool EnsureMicStarted()
    {
        if (micStarted && micClip != null) return true;
        if (Time.unscaledTime < lastMicRetryAt) return false;
        lastMicRetryAt = Time.unscaledTime + 15f;
        try
        {
            string device = PickMicDevice();
            if (device == "\u0001NONE")
            {
                voiceStatus = "Mikrofon bulunamadi. Bir mikrofon baglayip tekrar dene.";
                if (!micWarnedOnce) { micWarnedOnce = true; Debug.LogWarning("[Mate Companion] Mikrofon bulunamadi (cihaz yok)."); }
                return false;
            }
            micClip = Microphone.Start(device, true, MicBufferSeconds, MicSampleRate);
            if (micClip == null)
            {
                voiceStatus = "Mikrofon baslatilamadi.";
                if (!micWarnedOnce) { micWarnedOnce = true; Debug.LogWarning("[Mate Companion] Mikrofon baslatilamadi (Microphone.Start null dondu)."); }
                return false;
            }
            micDevice = device;
            micChannels = Mathf.Max(1, micClip.channels);
            micTotalSamples = micClip.samples;
            micSamples = new float[micTotalSamples * micChannels];
            micStarted = true;
            micWarnedOnce = false;
            bargeLastSample = -1;
            voiceAboveSeconds = 0f;
            micRetryCount++;
            Debug.Log("[Mate Companion] Mikrofon baslatildi: cihaz='" + (string.IsNullOrEmpty(device) ? "varsayilan" : device) + "', ornekleme=" + micClip.frequency + " Hz, sure=" + micClip.length.ToString("0.0") + " sn, kanal=" + micClip.channels);
            voiceStatus = "Mikrofon hazir: F6 basili tut, konus, birak.";
            return true;
        }
        catch (Exception e)
        {
            voiceStatus = "Mikrofon baslatilamadi: " + e.Message;
            Debug.LogWarning("[Mate Companion] Mikrofon baslatma hatasi: " + e.Message);
            return false;
        }
    }

    bool ReadMicSamples()
    {
        if (micClip == null || micSamples == null) return false;
        try { return micClip.GetData(micSamples, 0); }
        catch { return false; }
    }

    void BeginPushToTalk()
    {
        if (!helperReady)
        {
            voiceStatus = "Yardimci hazir degil; mikrofon icin birkac saniye bekle.";
            if (!helperStarting) voiceStatus = "Yardimci calismiyor; mikrofon kullanilamaz.";
            Debug.LogWarning("[Mate Companion] Mikrofon: yardimci hazir degil.");
            return;
        }
        if (mate == null)
        {
            voiceStatus = "LLM hazir degil.";
            return;
        }
        string testWav = VoiceTestWav();
        if (testWav == null)
        {
            if (!EnsureMicStarted())
            {
                Debug.LogWarning("[Mate Companion] Mikrofon kaydi baslatilamadi: " + voiceStatus);
                return;
            }
            try
            {
                if (Microphone.IsRecording(micDevice))
                {
                    int pos = Microphone.GetPosition(micDevice);
                    if (pos < 212) { pos = 0; int waited = 0; while (pos < 212 && waited < 600) { System.Threading.Thread.Sleep(10); pos = Microphone.GetPosition(micDevice); waited += 10; } }
                    pttStartPos = pos;
                }
                else pttStartPos = 0;
            }
            catch { pttStartPos = 0; }
        }
        else
        {
            pttStartPos = 0;
            Debug.Log("[Mate Companion] Mikrofon test modu etkin: canli kayit yerine su dosya cozulecek: " + testWav);
        }

        // Barge-in by key: the moment the user starts talking, Emel goes quiet.
        if (audioSource != null && audioSource.isPlaying)
        {
            StopSpeaking();
            Debug.Log("[Mate Companion] Kesintisiz ses: F6 basildi, seslendirme durduruldu.");
        }
        pttActive = true;
        pttStartedAt = Time.unscaledTime;
        voiceAboveSeconds = 0f;
        voiceStatus = "Dinliyorum... birakinca yaziya cevrilecek.";
        Debug.Log("[Mate Companion] Mikrofon kaydi basladi (F6).");
    }

    void EndPushToTalk()
    {
        if (!pttActive) return;
        pttActive = false;
        string testWav = VoiceTestWav();
        if (testWav != null)
        {
            Debug.Log("[Mate Companion] Mikrofon test dosyasi kullaniliyor (MATE_VOICE_TEST_WAV): " + testWav);
            voiceStatus = "Dinleniyor...";
            StartCoroutine(TranscribeRoutine(testWav, 0f));
            return;
        }
        int endPos;
        try { endPos = Microphone.GetPosition(micDevice); } catch { endPos = 0; }
        if (endPos < 0) endPos = 0;
        int count = endPos - pttStartPos;
        if (count < 0) count += micTotalSamples;
        if (count > micTotalSamples) count = micTotalSamples;
        float seconds = count / (float)MicSampleRate;
        if (seconds < 0.35f)
        {
            voiceStatus = "Kayit cok kisa; F6'yi basili tutup konus.";
            Debug.Log("[Mate Companion] Mikrofon kaydi cok kisa: " + seconds.ToString("0.00") + " sn");
            return;
        }
        if (!ReadMicSamples())
        {
            voiceStatus = "Mikrofon verisi okunamadi.";
            Debug.LogWarning("[Mate Companion] Mikrofon verisi AudioClip.GetData ile okunamadi.");
            return;
        }

        string path = Path.Combine(Application.temporaryCachePath, "mate_mic.wav");
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            using (var fs = new FileStream(path, FileMode.Create, FileAccess.Write))
            using (var bw = new BinaryWriter(fs))
            {
                int dataBytes = count * 2;
                bw.Write(Encoding.ASCII.GetBytes("RIFF"));
                bw.Write(36 + dataBytes);
                bw.Write(Encoding.ASCII.GetBytes("WAVE"));
                bw.Write(Encoding.ASCII.GetBytes("fmt "));
                bw.Write(16);
                bw.Write((short)1);
                bw.Write((short)1);
                bw.Write(MicSampleRate);
                bw.Write(MicSampleRate * 2);
                bw.Write((short)2);
                bw.Write((short)16);
                bw.Write(Encoding.ASCII.GetBytes("data"));
                bw.Write(dataBytes);
                double sumSq = 0;
                for (int k = 0; k < count; k++)
                {
                    int idx = pttStartPos + k;
                    if (idx >= micTotalSamples) idx -= micTotalSamples;
                    float v = micSamples[idx * micChannels];
                    if (v > 1f) v = 1f; else if (v < -1f) v = -1f;
                    sumSq += v * v;
                    short s = (short)Mathf.Clamp(Mathf.RoundToInt(v * 32767f), -32768, 32767);
                    bw.Write(s);
                }
                float rms = Mathf.Sqrt((float)(sumSq / Mathf.Max(1, count)));
                Debug.Log("[Mate Companion] Mikrofon kaydi bitti: " + seconds.ToString("0.00") + " sn, " + count + " ornek, rms=" + rms.ToString("0.000") + ", dosya=" + new FileInfo(path).Length + " bayt");
            }
        }
        catch (Exception e)
        {
            voiceStatus = "Kayit dosyasi yazilamadi: " + e.Message;
            Debug.LogWarning("[Mate Companion] Mikrofon kaydi yazilamadi: " + e.Message);
            return;
        }
        voiceStatus = "Dinleniyor...";
        StartCoroutine(TranscribeRoutine(path, seconds));
    }

    IEnumerator TranscribeRoutine(string wavPath, float seconds)
    {
        byte[] wav;
        try { wav = File.ReadAllBytes(wavPath); }
        catch (Exception e) { voiceStatus = "Kayit okunamadi: " + e.Message; yield break; }

        using (var request = new UnityWebRequest(HelperBaseUrl + "asr", "POST"))
        {
            request.uploadHandler = new UploadHandlerRaw(wav);
            request.downloadHandler = new DownloadHandlerBuffer();
            request.SetRequestHeader("Content-Type", "audio/wav");
            request.timeout = 45;
            yield return request.SendWebRequest();
            if (request.result != UnityWebRequest.Result.Success)
            {
                voiceStatus = "Tanima istegi basarisiz: " + request.error;
                Debug.LogWarning("[Mate Companion] Mikrofon tanima istegi basarisiz: " + request.error);
                yield break;
            }
            AsrReply reply = null;
            try { reply = JsonUtility.FromJson<AsrReply>(request.downloadHandler.text); }
            catch (Exception e) { Debug.LogWarning("[Mate Companion] ASR yaniti okunamadi: " + e.Message); }
            if (reply == null || !reply.ok)
            {
                voiceStatus = "Anlasilamadi: " + (reply != null && !string.IsNullOrEmpty(reply.error) ? reply.error : "yanit gecersiz");
                Debug.LogWarning("[Mate Companion] Mikrofon tanima hatasi: " + voiceStatus);
                yield break;
            }
            string text = (reply.text ?? "").Trim();
            if (text.Length == 0)
            {
                voiceStatus = "Seni duyamadim ya da anlayamadim; tekrar dener misin?";
                Debug.Log("[Mate Companion] Mikrofon tanima bos sonuc (" + seconds.ToString("0.0") + " sn ses).");
                yield break;
            }
            Debug.Log("[Mate Companion] Mikrofon tanima: '" + text + "' (" + seconds.ToString("0.0") + " sn ses)");

            // Direct local commands ("sesi kıs", "5 dakika sonra ... hatırlat", "unut ...") are answered right here;
            // everything else goes through the normal chat bubbles.
            ProcessUserTextFromSource(text, "voice");
            lastActivityAt = Time.realtimeSinceStartup;
        }
    }

    // ---------- hands-free wake word (helper side continuous Vosk listener) ----------

    [Serializable]
    class WakeEventItem
    {
        public string type;
        public string text;
    }

    [Serializable]
    class WakeReply
    {
        public bool ok;
        public bool available;
        public bool enabled;
        public string error;
        public List<WakeEventItem> events;
    }

    [Serializable]
    class WakeConfigPayload
    {
        public bool enabled;
        public string[] phrases;
    }

    bool wakeConfigSent;
    bool wakeConfigSending;
    bool wakeCfgEnabled;
    string wakeCfgPhrase = "";
    bool wakePollBusy;
    float nextWakePollAt;
    string wakeUiStatus = "Uyandırma kapalı.";
    string wakeLastLogged = "";

    string[] WakePhrasesList()
    {
        string raw = (data.wakePhrase ?? "").Trim();
        if (raw.Length == 0) raw = "yuki";
        var parts = raw.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries);
        var list = new List<string>();
        foreach (var p in parts)
        {
            string s = p.Trim();
            if (s.Length > 0) list.Add(s);
        }
        if (list.Count == 0) list.Add("yuki");
        return list.ToArray();
    }

    void UpdateWake()
    {
        if (!helperReady)
        {
            wakeConfigSent = false;
            wakeConfigSending = false;
            return;
        }
        string phrase = string.Join(",", WakePhrasesList());
        if (!wakeConfigSending && (!wakeConfigSent || wakeCfgEnabled != data.wakeWordEnabled || wakeCfgPhrase != phrase))
        {
            StartCoroutine(SendWakeConfigRoutine(data.wakeWordEnabled, phrase));
        }
        if (wakeConfigSent && !wakePollBusy && Time.unscaledTime >= nextWakePollAt)
        {
            nextWakePollAt = Time.unscaledTime + 0.45f;
            StartCoroutine(PollWakeRoutine());
        }
    }

    IEnumerator SendWakeConfigRoutine(bool enabled, string phrase)
    {
        wakeConfigSending = true;
        wakeCfgEnabled = enabled;
        wakeCfgPhrase = phrase;
        var payload = new WakeConfigPayload { enabled = enabled, phrases = WakePhrasesList() };
        byte[] body = Encoding.UTF8.GetBytes(JsonUtility.ToJson(payload));
        using (var req = new UnityWebRequest(HelperBaseUrl + "wake/config", "POST"))
        {
            req.uploadHandler = new UploadHandlerRaw(body);
            req.downloadHandler = new DownloadHandlerBuffer();
            req.SetRequestHeader("Content-Type", "application/json");
            req.timeout = 6;
            yield return req.SendWebRequest();
            if (req.result == UnityWebRequest.Result.Success)
            {
                WakeReply r = null;
                try { r = JsonUtility.FromJson<WakeReply>(req.downloadHandler.text); } catch { }
                if (r != null && r.ok)
                {
                    wakeUiStatus = r.enabled ? "Uyandırma açık: '" + data.wakePhrase + "' de, dinler." : "Uyandırma kapalı.";
                    if (r.enabled) Debug.Log("[Mate Companion] Uyandirma etkinlestirildi: " + data.wakePhrase);
                    else Debug.Log("[Mate Companion] Uyandirma kapatildi.");
                }
                else
                {
                    string err = r != null && !string.IsNullOrEmpty(r.error) ? r.error : "bilinmeyen hata";
                    wakeUiStatus = "Uyandırma başlatılamadı: " + err;
                    if (wakeLastLogged != wakeUiStatus) { wakeLastLogged = wakeUiStatus; Debug.LogWarning("[Mate Companion] " + wakeUiStatus); }
                }
            }
            else
            {
                wakeUiStatus = "Uyandırma yardımcıya ulaşamadı: " + req.error;
                if (wakeLastLogged != wakeUiStatus) { wakeLastLogged = wakeUiStatus; Debug.LogWarning("[Mate Companion] " + wakeUiStatus); }
                wakeConfigSent = false;
                wakeConfigSending = false;
                yield break;
            }
        }
        wakeConfigSent = true;
        wakeConfigSending = false;
    }

    IEnumerator PollWakeRoutine()
    {
        wakePollBusy = true;
        using (var req = UnityWebRequest.Get(HelperBaseUrl + "wake/poll"))
        {
            req.timeout = 4;
            yield return req.SendWebRequest();
            if (req.result == UnityWebRequest.Result.Success)
            {
                WakeReply r = null;
                try { r = JsonUtility.FromJson<WakeReply>(req.downloadHandler.text); } catch { }
                if (r != null && r.ok)
                {
                    if (!string.IsNullOrEmpty(r.error) && r.enabled && wakeLastLogged != r.error)
                    {
                        wakeLastLogged = r.error;
                        wakeUiStatus = "Uyandırma uyarısı: " + r.error;
                        Debug.LogWarning("[Mate Companion] " + wakeUiStatus);
                    }
                    if (r.events != null)
                    {
                        foreach (var ev in r.events)
                        {
                            if (ev == null) continue;
                            if (ev.type == "wake")
                            {
                                voiceStatus = "Uyandım, dinliyorum...";
                                Debug.Log("[Mate Companion] Uyandirma kelimesi algilandi; dinleniyor.");
                            }
                            else if (ev.type == "utterance" && !string.IsNullOrWhiteSpace(ev.text))
                            {
                                Debug.Log("[Mate Companion] Uyandirma sonrasi komut: " + Shorten(ev.text, 80));
                                ProcessUserTextFromSource(ev.text, "wake");
                                lastActivityAt = Time.realtimeSinceStartup;
                            }
                        }
                    }
                }
            }
        }
        wakePollBusy = false;
    }

    void UpdateBargeIn()
    {
        if (!data.bargeInEnabled)
        {
            voiceAboveSeconds = 0f;
            return;
        }
        if (audioSource == null || !audioSource.isPlaying)
        {
            voiceAboveSeconds = 0f;
            bargeLastSample = -1;
            return;
        }
        if (pttActive) return; // F6 already stopped her
        if (!micStarted && !EnsureMicStarted()) return;

        int pos;
        try { pos = Microphone.GetPosition(micDevice); } catch { return; }
        if (pos < 0) return;
        if (bargeLastSample < 0 || bargeLastSample >= micTotalSamples) { bargeLastSample = pos; return; }
        if (Time.unscaledTime < bargeCooldownUntil) { bargeLastSample = pos; return; }

        int count = pos - bargeLastSample;
        if (count < 0) count += micTotalSamples;
        if (count < 1600) return; // ~100 ms chunks
        if (count > MicSampleRate) count = MicSampleRate;

        if (!ReadMicSamples()) return;
        double sumSq = 0;
        for (int k = 35; k < count; k += 2) // every second sample is enough for a level check
        {
            int idx = bargeLastSample + k;
            if (idx >= micTotalSamples) idx -= micTotalSamples;
            float v = micSamples[idx * micChannels];
            sumSq += v * v;
        }
        int used = Mathf.Max(1, (count - 35) / 2);
        float rms = Mathf.Sqrt((float)(sumSq / used));
        float chunkSeconds = count / (float)MicSampleRate;
        bargeLastSample = pos;

        if (debugVoice && Time.unscaledTime >= nextDebugVoiceLogAt)
        {
            nextDebugVoiceLogAt = Time.unscaledTime + 0.8f;
            Debug.Log("[Mate Companion] mic rms=" + rms.ToString("0.000") + " esik=" + bargeInThreshold.ToString("0.000") + " ust=" + voiceAboveSeconds.ToString("0.00"));
        }

        if (rms >= bargeInThreshold)
        {
            voiceAboveSeconds += Mathf.Max(chunkSeconds, Time.unscaledDeltaTime);
            if (voiceAboveSeconds >= 0.35f)
            {
                StopSpeaking();
                Debug.Log("[Mate Companion] Kesintisiz ses: kullanici konusmaya basladi, yanit durduruldu (rms=" + rms.ToString("0.000") + ", esik=" + bargeInThreshold.ToString("0.000") + ").");
                voiceStatus = "Seni duydum, sustum; konusmani bitirince F6 ile yazabilirsin.";
                voiceAboveSeconds = 0f;
                bargeCooldownUntil = Time.unscaledTime + 1.5f;
            }
        }
        else
        {
            voiceAboveSeconds = Mathf.Max(0f, voiceAboveSeconds - chunkSeconds * 0.5f);
        }
    }

    void StopMicrophone()
    {
        if (!micStarted) return;
        try { Microphone.End(micDevice); } catch { }
        micStarted = false;
        micClip = null;
    }
}
