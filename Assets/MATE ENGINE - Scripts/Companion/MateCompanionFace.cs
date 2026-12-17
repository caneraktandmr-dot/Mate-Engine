using System;
using UnityEngine;

/// <summary>
/// Drives Mate Engine's existing UniversalBlendshapes (VRM 0 / VRM 1 expressions) while the companion speaks:
/// a light lip-sync that cycles Turkish vowels while the Emel audio plays and a short facial expression chosen
/// from the reply's wording (joy, sad, angry, relaxed). Nothing is changed while she is quiet.
/// </summary>
public partial class MateCompanionExtras
{
    UniversalBlendshapes faceTarget;
    float nextFaceFindAt;
    bool faceFoundLogged;
    bool faceWarnedMissing;
    bool faceWasSpeaking;
    bool faceEnabledLast = true;
    float faceMouthClock;
    float faceJoy, faceSad, faceAngry, faceFun;
    float faceJoyTarget, faceSadTarget, faceAngryTarget, faceFunTarget;
    float faceEmotionHoldUntil;
    string faceEmotionName = "notr";

    void UpdateFace()
    {
        if (faceTarget == null && Time.unscaledTime >= nextFaceFindAt)
        {
            nextFaceFindAt = Time.unscaledTime + 3f;
            try { faceTarget = FindFirstObjectByType<UniversalBlendshapes>(); } catch { faceTarget = null; }
            if (faceTarget == null)
            {
                try
                {
                    var all = Resources.FindObjectsOfTypeAll<UniversalBlendshapes>();
                    for (int i = 0; i < all.Length; i++)
                    {
                        if (all[i] != null && all[i].gameObject != null && all[i].gameObject.scene.IsValid() && all[i].gameObject.activeInHierarchy)
                        {
                            faceTarget = all[i];
                            break;
                        }
                    }
                }
                catch { /* ignore */ }
            }
            if (faceTarget != null && !faceFoundLogged)
            {
                faceFoundLogged = true;
                Debug.Log("[Mate Companion] Yuz ifadeleri hazir: UniversalBlendshapes bulundu ('" + faceTarget.gameObject.name + "'), dudak senkronu ve ifadeler etkin.");
            }
        }

        if (!data.faceEnabled)
        {
            if (faceEnabledLast)
            {
                ZeroFaceBlends();
                faceEnabledLast = false;
                faceJoy = faceSad = faceAngry = faceFun = 0f;
                faceJoyTarget = faceSadTarget = faceAngryTarget = faceFunTarget = 0f;
                Debug.Log("[Mate Companion] Yuz ifadeleri kapatildi.");
            }
            return;
        }
        faceEnabledLast = true;

        bool speaking = audioSource != null && audioSource.isPlaying;
        if (speaking != faceWasSpeaking)
        {
            faceWasSpeaking = speaking;
            if (speaking)
            {
                faceMouthClock = 0f;
                if (faceTarget != null) Debug.Log("[Mate Companion] Dudak senkronu basladi (ifade=" + faceEmotionName + ").");
                else if (!faceWarnedMissing)
                {
                    faceWarnedMissing = true;
                    Debug.LogWarning("[Mate Companion] Dudak senkronu icin UniversalBlendshapes bulunamadi; ses normal caliyor.");
                }
            }
            else if (faceTarget != null)
            {
                Debug.Log("[Mate Companion] Dudak senkronu bitti (ifade=" + faceEmotionName + ").");
            }
        }

        if (faceTarget == null) return;
        float dt = Mathf.Min(Time.unscaledDeltaTime, 0.05f);
        float[] target = new float[5]; // A, I, U, E, O
        if (speaking)
        {
            faceMouthClock += Time.unscaledDeltaTime;
            int slot = Mathf.FloorToInt(faceMouthClock / 0.11f);
            uint h = (uint)(slot * 2654435761u + 97u);
            h ^= h >> 13; h *= 1274126177u; h ^= h >> 16;
            int vowel = slot % 5;
            // Occasional short closure between syllables, otherwise a syllable-like amplitude wobble.
            float amp = (slot % 9 == 0) ? 0.06f : (0.30f + 0.42f * ((h & 0xFF) / 255f));
            amp *= 0.8f + 0.2f * Mathf.Sin(faceMouthClock * 23f);
            target[vowel] = amp;
            target[(vowel + 2) % 5] = amp * 0.32f;
        }
        faceTarget.A = Mathf.MoveTowards(faceTarget.A, target[0], dt * 5.5f);
        faceTarget.I = Mathf.MoveTowards(faceTarget.I, target[1], dt * 5.5f);
        faceTarget.U = Mathf.MoveTowards(faceTarget.U, target[2], dt * 5.5f);
        faceTarget.E = Mathf.MoveTowards(faceTarget.E, target[3], dt * 5.5f);
        faceTarget.O = Mathf.MoveTowards(faceTarget.O, target[4], dt * 5.5f);

        if (Time.unscaledTime > faceEmotionHoldUntil)
        {
            faceJoyTarget = 0f;
            faceSadTarget = 0f;
            faceAngryTarget = 0f;
            faceFunTarget = 0f;
        }
        faceJoy = Mathf.MoveTowards(faceJoy, faceJoyTarget, dt * 1.4f);
        faceSad = Mathf.MoveTowards(faceSad, faceSadTarget, dt * 1.4f);
        faceAngry = Mathf.MoveTowards(faceAngry, faceAngryTarget, dt * 1.4f);
        faceFun = Mathf.MoveTowards(faceFun, faceFunTarget, dt * 1.4f);
        faceTarget.Joy = faceJoy;
        faceTarget.Sorrow = faceSad;
        faceTarget.Angry = faceAngry;
        faceTarget.Fun = faceFun;
    }

    void ZeroFaceBlends()
    {
        if (faceTarget == null) return;
        faceTarget.A = 0f; faceTarget.I = 0f; faceTarget.U = 0f; faceTarget.E = 0f; faceTarget.O = 0f;
        faceTarget.Joy = 0f; faceTarget.Sorrow = 0f; faceTarget.Angry = 0f; faceTarget.Fun = 0f;
    }

    /// <summary>Picks a short facial expression from the reply wording and refreshes its hold timer.</summary>
    void ReactToReplyText(string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        string folded = FoldTr(text);
        int joy = CountAny(folded, "harika", "super", "tebrik", "sevindim", "mutlu", "neseli", "kahkaha", "haha", "bravo", "aferin", "bayildim", "sevgi", "gunaydin", "hos geldin", "afiyet", "keyifli", "iyi ki", "guzel haber", "muhtesem", "cok iyi");
        int sad = CountAny(folded, "uzul", "uzgun", "kotu", "maalesef", "gecmis olsun", "yazik", "huzun", "kayip", "basin sagolsun", "uzucu", "keder", "agla", "yorgun gorunuyorsun", "endişe", "endise");
        int angry = CountAny(folded, "sinir", "ofke", "lanet", "sacma", "kabul etmiyorum", "rahatsiz edici", "kizgin");
        int fun = CountAny(folded, "rahat", "sakin", "huzur", "tatli", "komik", "espri", "saka", "dinlen", "uyku", "keyif", "gulums");
        float baseHold = 2.2f;
        if (joy == 0 && sad == 0 && angry == 0 && fun == 0)
        {
            // Friendly default: a soft warm smile (Fun expression is VRM's relaxed/soft smile).
            faceJoyTarget = 0.28f; faceFunTarget = 0.32f; faceSadTarget = 0f; faceAngryTarget = 0f;
            faceEmotionName = "sicak";
        }
        else if (sad >= joy && sad >= angry && sad >= fun)
        {
            faceSadTarget = 0.72f; faceJoyTarget = 0f; faceAngryTarget = 0f; faceFunTarget = 0.1f;
            faceEmotionName = "uzgun";
        }
        else if (angry > joy && angry > sad && angry > fun)
        {
            faceAngryTarget = 0.62f; faceJoyTarget = 0f; faceSadTarget = 0f; faceFunTarget = 0f;
            faceEmotionName = "ofkeli";
        }
        else if (fun > joy && fun >= sad)
        {
            faceFunTarget = 0.78f; faceJoyTarget = 0.25f; faceSadTarget = 0f; faceAngryTarget = 0f;
            faceEmotionName = "rahat";
        }
        else
        {
            faceJoyTarget = 0.82f; faceFunTarget = 0.42f; faceSadTarget = 0f; faceAngryTarget = 0f;
            faceEmotionName = "mutlu";
        }
        faceEmotionHoldUntil = Time.unscaledTime + baseHold + Mathf.Clamp(text.Length / 160f, 0f, 1.5f);
        Debug.Log("[Mate Companion] Yuz ifadesi: " + faceEmotionName + " (joy=" + faceJoyTarget.ToString("0.00") + ", sad=" + faceSadTarget.ToString("0.00") + ", angry=" + faceAngryTarget.ToString("0.00") + ", fun=" + faceFunTarget.ToString("0.00") + ")");
    }

    static int CountAny(string folded, params string[] words)
    {
        int count = 0;
        foreach (string w in words)
        {
            int idx = folded.IndexOf(w, StringComparison.Ordinal);
            if (idx >= 0) count++;
        }
        return count;
    }
}
