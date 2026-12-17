using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using UnityEngine;

/// <summary>
/// Smarter memory helpers: relevance-ranked retrieval for the prompt, merging near-duplicate notes and
/// understanding "unut ..." / "hafızandan sil ..." commands.
/// </summary>
public partial class MateCompanionExtras
{
    string lastUserTextForPrompt = "";
    string memorySearch = "";
    int editingMemoryIndex = -1;
    string memoryEditDraft = "";

    static string FoldTr(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        string lower = s.ToLower(new CultureInfo("tr-TR"));
        var sb = new System.Text.StringBuilder(lower.Length);
        foreach (char c in lower)
        {
            switch (c)
            {
                case 'ı': sb.Append('i'); break;
                case 'ü': sb.Append('u'); break;
                case 'ş': sb.Append('s'); break;
                case 'ğ': sb.Append('g'); break;
                case 'ç': sb.Append('c'); break;
                case 'ö': sb.Append('o'); break;
                default: sb.Append(c); break;
            }
        }
        return sb.ToString();
    }

    static List<string> TokenizeTr(string text)
    {
        var tokens = new List<string>();
        if (string.IsNullOrEmpty(text)) return tokens;
        string folded = FoldTr(text);
        foreach (Match m in Regex.Matches(folded, @"[a-z0-9]+"))
        {
            string t = m.Value;
            if (t.Length >= 2) tokens.Add(t);
        }
        return tokens;
    }

    // Turkish is agglutinative: "kedi", "kedinin", "kedimi" share a stem. Two tokens match when they are equal
    // or when they share a prefix of at least 4 characters (or the shorter one is at least 3 chars and a prefix).
    static bool TokensMatch(string a, string b)
    {
        if (a == b) return true;
        int min = Mathf.Min(a.Length, b.Length);
        if (min >= 4 && a.Substring(0, 4) == b.Substring(0, 4)) return true;
        if (min >= 3 && (a.StartsWith(b) || b.StartsWith(a))) return true;
        return false;
    }

    static int CountTokenMatches(List<string> queryTokens, List<string> memoryTokens)
    {
        int matched = 0;
        var used = new HashSet<int>();
        foreach (string q in queryTokens)
        {
            for (int i = 0; i < memoryTokens.Count; i++)
            {
                if (used.Contains(i)) continue;
                if (TokensMatch(q, memoryTokens[i])) { used.Add(i); matched++; break; }
            }
        }
        return matched;
    }

    float MemoryRelevance(string memory, List<string> queryTokens)
    {
        if (queryTokens == null || queryTokens.Count == 0) return 0f;
        var mt = TokenizeTr(memory);
        if (mt.Count == 0) return 0f;
        int matched = CountTokenMatches(queryTokens, mt);
        if (matched == 0) return 0f;
        return (float)matched / Mathf.Sqrt(mt.Count);
    }

    /// <summary>Returns the memories for the prompt. All of them when they fit under the limit; otherwise
    /// the notes most related to the user's latest message come first, filled up with the rest in order.</summary>
    List<string> SelectMemoriesForPrompt()
    {
        var result = new List<string>();
        if (data.memories == null || data.memories.Count == 0) return result;
        int limit = Mathf.Max(1, maxMemoriesInPrompt);
        if (data.memories.Count <= limit)
        {
            result.AddRange(data.memories);
            return result;
        }
        var queryTokens = TokenizeTr(lastUserTextForPrompt);
        var entries = new List<KeyValuePair<int, float>>();
        for (int i = 0; i < data.memories.Count; i++)
            entries.Add(new KeyValuePair<int, float>(i, MemoryRelevance(data.memories[i], queryTokens)));
        // Stable sort: relevance desc, original order asc.
        entries.Sort((x, y) =>
        {
            int c = y.Value.CompareTo(x.Value);
            return c != 0 ? c : x.Key.CompareTo(y.Key);
        });
        for (int k = 0; k < limit && k < entries.Count; k++) result.Add(data.memories[entries[k].Key]);
        return result;
    }

    static bool SimilarMemories(string a, string b)
    {
        string na = NormalizeForCompare(a), nb = NormalizeForCompare(b);
        if (na.Length == 0 || nb.Length == 0) return false;
        if (na.Contains(nb) || nb.Contains(na)) return true;
        var ta = TokenizeTr(a);
        var tb = TokenizeTr(b);
        if (ta.Count == 0 || tb.Count == 0) return false;
        int shared = 0;
        var used = new HashSet<int>();
        foreach (string x in ta)
        {
            for (int i = 0; i < tb.Count; i++)
            {
                if (used.Contains(i)) continue;
                if (TokensMatch(x, tb[i])) { used.Add(i); shared++; break; }
            }
        }
        int union = ta.Count + tb.Count - shared;
        if (union <= 0) return false;
        float jaccard = (float)shared / union;
        return shared >= 2 && jaccard >= 0.62f;
    }

    /// <summary>Merges near-duplicate memories, keeping the longer (more informative) wording.</summary>
    int MergeSimilarMemories()
    {
        int removed = 0;
        for (int i = 0; i < data.memories.Count; i++)
        {
            for (int j = i + 1; j < data.memories.Count;)
            {
                if (SimilarMemories(data.memories[i], data.memories[j]))
                {
                    if ((data.memories[j] ?? "").Length > (data.memories[i] ?? "").Length) data.memories[i] = data.memories[j];
                    data.memories.RemoveAt(j);
                    removed++;
                }
                else j++;
            }
        }
        if (removed > 0)
        {
            Save();
            ApplyMemoryToPrompt();
        }
        return removed;
    }

    List<string> FilteredMemories()
    {
        var result = new List<string>();
        var queryTokens = TokenizeTr(memorySearch);
        for (int i = 0; i < data.memories.Count; i++)
        {
            string m = data.memories[i] ?? "";
            if (queryTokens.Count == 0 || CountTokenMatches(queryTokens, TokenizeTr(m)) > 0) result.Add(m);
        }
        return result;
    }

    bool TryForgetMemoryCommand(string raw, out string ack)
    {
        ack = null;
        string folded = FoldTr(raw ?? "");
        bool forgetVerb = Regex.IsMatch(folded, @"(^|[^a-z])unut(ur musun|abilir misin)?([^a-z]|$)");
        bool forgetByMemoryNoun = folded.Contains("hafiza") && Regex.IsMatch(folded, @"(^|[^a-z])(sil|kaldir|temizle)([^a-z]|$)");
        if (!forgetVerb && !forgetByMemoryNoun) return false;

        bool clearAll = Regex.IsMatch(folded, @"(hepsini|her seyi|tumunu|tum notlari|butun notlari|all)" ) || Regex.IsMatch(folded, @"hafizayi (sil|temizle|bosalt)");
        string target = folded;
        if (clearAll) target = "";
        else
        {
            target = Regex.Replace(target, @"\b(hey|yuki|yoldas|lutfen|bana|hafizamdan|hafizandan|hafizamda|hafizanda|hafiza|notunu|notu|bilgiyi|bilgi|bunu|sunu|kaydi|kaydini|unutur musun|unutabilir misin|unut|sil|kaldir|temizle|mi|misin|musun)\b", " ");
            target = Regex.Replace(target, @"[^a-z0-9]+", " ").Trim();
        }
        var targetTokens = TokenizeTr(target);

        if (clearAll)
        {
            int count = data.memories != null ? data.memories.Count : 0;
            if (count == 0) { ack = "Hafızamda zaten hiç not yok."; return true; }
            data.memories.Clear();
            Save();
            ApplyMemoryToPrompt();
            ack = "Tamam, hafızamdaki tüm notları sildim (" + count + " not).";
            Debug.Log("[Mate Companion] Hafiza notlari topluca silindi: " + count);
            return true;
        }

        if (targetTokens.Count == 0)
        {
            ack = "Neyi unutmamı istersin? Örneğin 'kedimin adını unut' diyebilirsin.";
            return true;
        }

        int best = -1;
        float bestScore = 0f;
        for (int i = 0; i < data.memories.Count; i++)
        {
            var mt = TokenizeTr(data.memories[i]);
            int matched = CountTokenMatches(targetTokens, mt);
            if (matched == 0) continue;
            float score = (float)matched / Mathf.Max(1, targetTokens.Count) + (float)matched / Mathf.Max(1, mt.Count) * 0.25f;
            if (score > bestScore) { bestScore = score; best = i; }
        }
        if (best < 0 || bestScore < 0.33f)
        {
            ack = "Bunu hafızamda bulamadım; silmem için ilgili bir not yok.";
            return true;
        }
        string removedText = data.memories[best];
        data.memories.RemoveAt(best);
        if (editingMemoryIndex == best) { editingMemoryIndex = -1; memoryEditDraft = ""; }
        else if (editingMemoryIndex > best) editingMemoryIndex--;
        Save();
        ApplyMemoryToPrompt();
        ack = "Tamam, hafızamdan şu notu sildim: " + Shorten(removedText, 70);
        Debug.Log("[Mate Companion] Hafiza notu silindi: " + removedText);
        return true;
    }
}
