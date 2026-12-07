using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace HolyOrder.Core.Speech;

public enum Answer { Unclear, Yes, No }

/// <summary>
/// Reads a yes or no out of what a player said in local chat. Plain words only: no language model.
/// Unclear when the line has both, neither, or is a question back.
/// </summary>
public static class AnswerParser
{
    private static readonly HashSet<string> YesWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "yes", "yea", "yeah", "yep", "yup", "aye", "ay", "ok", "okay", "sure", "agreed", "agree", "certainly",
        "indeed", "gladly", "accept", "accepted", "affirmative", "y", "ja", "oui", "si", "da",
    };

    private static readonly HashSet<string> NoWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "no", "nay", "nope", "nah", "never", "refuse", "refused", "decline", "declined", "negative", "n", "nein", "non",
    };

    // Whole phrases, checked before single words. "I will not" must not read as "I will".
    private static readonly (string Phrase, Answer Answer)[] Phrases =
    {
        ("will not", Answer.No), ("won't", Answer.No), ("wont", Answer.No), ("shall not", Answer.No), ("do not", Answer.No),
        ("don't", Answer.No), ("dont", Answer.No), ("not at all", Answer.No), ("no way", Answer.No), ("go to hell", Answer.No),
        ("of course not", Answer.No), ("i refuse", Answer.No), ("i decline", Answer.No), ("not today", Answer.No),
        ("of course", Answer.Yes), ("i will", Answer.Yes), ("i shall", Answer.Yes), ("i do", Answer.Yes), ("i swear", Answer.Yes),
        ("very well", Answer.Yes), ("so be it", Answer.Yes), ("as you wish", Answer.Yes), ("as you say", Answer.Yes),
        ("i accept", Answer.Yes), ("i agree", Answer.Yes), ("fine", Answer.Yes), ("alright", Answer.Yes), ("all right", Answer.Yes),
    };

    private static readonly Regex Words = new(@"[\p{L}']+", RegexOptions.Compiled);
    private static readonly Regex Emote = new(@"\*[^*]*\*", RegexOptions.Compiled);

    public static Answer Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return Answer.Unclear;
        var line = Emote.Replace(text, " ").Trim().ToLowerInvariant();
        if (line.Length == 0) return Answer.Unclear;

        // "Yes?" and "why should I?" are questions back, not answers.
        if (line.EndsWith("?")) return Answer.Unclear;

        var padded = " " + string.Join(" ", Words.Matches(line).Select(m => m.Value)) + " ";
        bool phraseYes = false, phraseNo = false;
        foreach (var (phrase, answer) in Phrases)
        {
            if (!padded.Contains(" " + phrase + " ")) continue;
            if (answer == Answer.No) phraseNo = true; else phraseYes = true;
            padded = padded.Replace(" " + phrase + " ", " ");
        }

        var words = padded.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        bool yes = phraseYes || words.Any(YesWords.Contains);
        bool no = phraseNo || words.Any(NoWords.Contains);
        if (yes == no) return Answer.Unclear;
        return yes ? Answer.Yes : Answer.No;
    }
}
