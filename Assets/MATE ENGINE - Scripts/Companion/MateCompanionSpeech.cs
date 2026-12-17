using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using UnityEngine;
using UnityEngine.Networking;

/// <summary>
/// Queued, sentence-by-sentence text to speech. While the model streams a reply (ChatBot partial hook or
/// our own SendMessageToChat), every finished sentence is synthesized and played right away, so the first
/// sentence is heard while the rest of the answer is still being generated. Non-streaming texts (proactive
/// lines, reminders, voice test) are split into sentences and played in order as well.
/// </summary>
public partial class MateCompanionExtras
{
    readonly Queue<string> speechQueue = new Queue<string>();
    Coroutine speechWorker;
    int speechToken;
    bool speechStreamActive;
    int speechStreamEnqueued;
    System.Diagnostics.Process activeEdgeProcess;
    public string lastSpokenLine = "";
    public int lastSpokenSentences = 0;

    bool SpeechEngineIsEmel()
    {
        return string.Equals(ttsEngine, "emel", StringComparison.OrdinalIgnoreCase);
    }

    public static List<string> SplitSentencesForSpeech(string clean)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(clean)) return result;
        string normalized = Regex.Replace(clean.Replace("\r", " ").Replace("\n", " "), @"\s+", " ").Trim();
        string[] pieces = Regex.Split(normalized, @"(?<=[\.\!\?…])\s+");
        foreach (string rawPiece in pieces)
        {
            string piece = (rawPiece ?? "").Trim();
            if (piece.Length == 0) continue;
            if (piece.Length <= 190)
            {
                result.Add(piece);
                continue;
            }
            // Very long sentence: split at commas/semicolons or spaces so TTS starts sooner and stays responsive.
            int start = 0;
            while (start < piece.Length)
            {
                int remaining = piece.Length - start;
                if (remaining <= 190)
                {
                    string tail = piece.Substring(start).Trim();
                    if (tail.Length > 0) result.Add(tail);
                    break;
                }
                int windowEnd = start + 190;
                int cut = piece.LastIndexOfAny(new[] { ',', ';', ':' }, windowEnd - 1, Mathf.Min(90, remaining));
                if (cut <= start + 40) cut = piece.LastIndexOf(' ', windowEnd - 1, Mathf.Min(120, remaining));
                if (cut <= start + 20) cut = windowEnd;
                string chunk = piece.Substring(start, cut - start).Trim();
                if (chunk.Length > 0) result.Add(chunk);
                start = cut;
            }
        }
        return result;
    }

    static bool EndsWithSentenceTerminal(string text)
    {
        return !string.IsNullOrEmpty(text) && Regex.IsMatch(text.TrimEnd(), @"[\.\!\?…][""'”’\)]*\s*$");
    }

    void EnqueueSentence(string sentence)
    {
        if (string.IsNullOrWhiteSpace(sentence)) return;
        sentence = sentence.Trim();
        if (sentence.Length > 400) sentence = sentence.Substring(0, 397) + "...";
        speechQueue.Enqueue(sentence);
    }

    void EnsureSpeechWorker()
    {
        if (speechQueue.Count == 0) return;
        if (speechWorker != null) return; // the running worker will pick newly queued sentences up
        speechWorker = StartCoroutine(SpeechWorkerRoutine());
    }

    /// <summary>Called for every cumulative partial reply from the local model (via ChatBot hook or our own
    /// SendMessageToChat). Starts a fresh stream on the first partial and queues finished sentences.</summary>
    void OnChatPartial(string partial)
    {
        if (!speakReplies || !data.streamingTtsEnabled || string.IsNullOrWhiteSpace(partial)) return;
        string cleaned = CleanReply(partial);
        if (cleaned.Length == 0) return;
        if (!speechStreamActive)
        {
            StopSpeaking();
            speechStreamActive = true;
            speechStreamEnqueued = 0;
            ReactToReplyText(cleaned);
        }
        var sentences = SplitSentencesForSpeech(cleaned);
        for (int i = speechStreamEnqueued; i < sentences.Count; i++)
        {
            if (i == sentences.Count - 1 && !EndsWithSentenceTerminal(cleaned)) break;
            EnqueueSentence(sentences[i]);
            speechStreamEnqueued = i + 1;
        }
        if (speechQueue.Count > 0) EnsureSpeechWorker();
    }

    /// <summary>Called when the final reply text is known (WatchChat). If partials already started a stream,
    /// only the remaining sentences are queued; otherwise the whole reply is spoken from the start.</summary>
    void FinalizeStreamingSpeech(string finalRaw)
    {
        string cleaned = CleanForSpeech(CleanReply(finalRaw ?? ""));
        if (!speechStreamActive)
        {
            if (speakReplies) Speak(cleaned);
            return;
        }
        speechStreamActive = false;
        var sentences = SplitSentencesForSpeech(cleaned);
        for (int i = speechStreamEnqueued; i < sentences.Count; i++)
            EnqueueSentence(sentences[i]);
        speechStreamEnqueued = 0;
        EnsureSpeechWorker();
    }

    void Speak(string text)
    {
        if (!speakReplies || string.IsNullOrWhiteSpace(text)) return;
        SpeakTextDirect(CleanForSpeech(text));
    }

    /// <summary>Speaks regardless of the "Yanitlari seslendir" toggle (voice test, direct command ack).</summary>
    void SpeakTextDirect(string clean)
    {
        if (string.IsNullOrWhiteSpace(clean)) return;
        StopSpeaking();
        ReactToReplyText(clean);
        foreach (string sentence in SplitSentencesForSpeech(clean)) EnqueueSentence(sentence);
        if (speechQueue.Count > 0) EnsureSpeechWorker();
    }

    void StartSpeaking(string clean)
    {
        SpeakTextDirect(clean);
    }

    void TestVoice()
    {
        StopSpeaking();
        SpeakTextDirect(CleanForSpeech("Merhaba! Ben senin yoldaşınım. Sesimi böyle duyacaksın."));
    }

    void StopSpeaking()
    {
        speechToken++;
        speechQueue.Clear();
        speechStreamActive = false;
        speechStreamEnqueued = 0;
        if (speechWorker != null)
        {
            StopCoroutine(speechWorker);
            speechWorker = null;
        }
        try
        {
            if (activeEdgeProcess != null && !activeEdgeProcess.HasExited) activeEdgeProcess.Kill();
        }
        catch { /* process may already be gone */ }
        activeEdgeProcess = null;
        if (audioSource != null)
        {
            audioSource.Stop();
            audioSource.clip = null;
        }
    }

    IEnumerator SpeechWorkerRoutine()
    {
        int token = speechToken;
        int index = 0;
        lastSpokenSentences = 0;
        while (token == speechToken && speechQueue.Count > 0)
        {
            string sentence = speechQueue.Dequeue();
            index++;
            bool played = false;

            if (SpeechEngineIsEmel())
            {
                string python = ResolvePython();
                if (python != null)
                {
                    string dir = Path.Combine(Application.temporaryCachePath, "mate_emel");
                    string stamp = token + "_" + index;
                    string textPath = Path.Combine(dir, "text_" + stamp + ".txt");
                    string mediaPath = Path.Combine(dir, "voice_" + stamp + ".mp3");
                    bool filesReady = false;
                    try
                    {
                        Directory.CreateDirectory(dir);
                        if (File.Exists(mediaPath)) File.Delete(mediaPath);
                        File.WriteAllText(textPath, sentence, Encoding.UTF8);
                        filesReady = true;
                    }
                    catch (Exception e)
                    {
                        Debug.LogWarning("[Mate Companion] Emel gecici dosyalari yazilamadi: " + e.Message);
                    }

                    if (filesReady)
                    {
                        System.Diagnostics.Process edgeProcess = null;
                        try
                        {
                            string voice = string.IsNullOrEmpty(emelVoice) ? "tr-TR-EmelNeural" : emelVoice;
                            voice = Regex.Replace(voice, "[^A-Za-z0-9-]", "");
                            if (voice.Length == 0) voice = "tr-TR-EmelNeural";
                            var psi = new System.Diagnostics.ProcessStartInfo
                            {
                                FileName = python,
                                Arguments = "-m edge_tts --voice " + voice + " --file \"" + textPath + "\" --write-media \"" + mediaPath + "\"",
                                UseShellExecute = false,
                                CreateNoWindow = true,
                                WorkingDirectory = dir
                            };
                            edgeProcess = System.Diagnostics.Process.Start(psi);
                            activeEdgeProcess = edgeProcess;
                        }
                        catch (Exception e)
                        {
                            Debug.LogWarning("[Mate Companion] Emel sesi baslatilamadi: " + e.Message);
                        }

                        if (edgeProcess != null)
                        {
                            float deadline = Time.realtimeSinceStartup + 25f;
                            while (Time.realtimeSinceStartup < deadline)
                            {
                                bool exited = false;
                                try { exited = edgeProcess.HasExited; } catch { exited = true; }
                                if (exited) break;
                                if (token != speechToken) break;
                                yield return null;
                            }
                            if (token != speechToken)
                            {
                                try { if (!edgeProcess.HasExited) edgeProcess.Kill(); } catch { }
                                yield break;
                            }
                            try
                            {
                                if (!edgeProcess.HasExited) edgeProcess.Kill();
                            }
                            catch { }
                            try { edgeProcess.Dispose(); } catch { }
                            if (activeEdgeProcess == edgeProcess) activeEdgeProcess = null;
                            bool fileOk = false;
                            try { fileOk = File.Exists(mediaPath) && new FileInfo(mediaPath).Length > 0; } catch { }
                            if (fileOk)
                            {
                                yield return PlaySentenceRoutine(mediaPath, AudioType.MPEG, "Emel", sentence, token);
                                if (token != speechToken) yield break;
                                played = true;
                                TryDeleteFile(textPath);
                            }
                            if (!played)
                                Debug.LogWarning("[Mate Companion] Emel sesi uretilemedi, pocket-tts deneniyor.");
                        }
                    }
                }
                else
                {
                    Debug.LogWarning("[Mate Companion] edge-tts icin python bulunamadi, pocket-tts'e geciliyor.");
                }
            }

            if (!played && token == speechToken)
            {
                EnsureTtsServer();
                string url = (ttsServerUrl ?? "http://127.0.0.1:8791").TrimEnd('/') + "/tts";
                string body = "text=" + Uri.EscapeDataString(sentence) + "&voice=" + Uri.EscapeDataString(ttsVoice ?? "");
                string path = Path.Combine(Application.temporaryCachePath, "mate_sentence_" + token + "_" + index + ".wav");
                using (var request = new UnityWebRequest(url, "POST"))
                {
                    request.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(body));
                    request.downloadHandler = new DownloadHandlerBuffer();
                    request.SetRequestHeader("Content-Type", "application/x-www-form-urlencoded");
                    request.timeout = 90;
                    yield return request.SendWebRequest();
                    if (token != speechToken) yield break;
                    if (request.result != UnityWebRequest.Result.Success)
                    {
                        Debug.LogWarning("[Mate Companion] pocket-tts istegi basarisiz: " + request.error);
                        continue;
                    }
                    try { File.WriteAllBytes(path, request.downloadHandler.data); }
                    catch (Exception e)
                    {
                        Debug.LogWarning("[Mate Companion] Ses dosyasi yazilamadi: " + e.Message);
                        continue;
                    }
                }
                yield return PlaySentenceRoutine(path, AudioType.WAV, "pocket-tts", sentence, token);
                if (token != speechToken) yield break;
                played = true;
                TryDeleteFile(path);
            }
            if (played) lastSpokenSentences++;
            lastSpokenLine = sentence;
        }
        if (token == speechToken) speechWorker = null;
    }

    IEnumerator PlaySentenceRoutine(string path, AudioType type, string label, string sentence, int token)
    {
        using (var clipRequest = UnityWebRequestMultimedia.GetAudioClip(new Uri(path).AbsoluteUri, type))
        {
            yield return clipRequest.SendWebRequest();
            if (token != speechToken) yield break;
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
            audioSource.loop = false;
            audioSource.clip = clip;
            audioSource.Play();
            Debug.Log("[Mate Companion] Ses oynatiliyor (" + label + "): " + clip.length.ToString("0.0") + " sn | " + Shorten(sentence, 60));
            float deadline = Time.realtimeSinceStartup + Mathf.Max(1.5f, clip.length + 4f);
            while (token == speechToken && audioSource != null && audioSource.isPlaying && Time.realtimeSinceStartup < deadline)
                yield return null;
            if (audioSource != null) { audioSource.Stop(); audioSource.clip = null; }
        }
    }

    static void TryDeleteFile(string path)
    {
        try { if (!string.IsNullOrEmpty(path) && File.Exists(path)) File.Delete(path); } catch { }
    }
}
