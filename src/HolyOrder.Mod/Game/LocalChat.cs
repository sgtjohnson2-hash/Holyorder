#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using HolyOrder.Core.Speech;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Config;
using Vintagestory.API.Datastructures;
using Vintagestory.API.Server;

namespace HolyOrder.Mod.Game;

public enum Volume { Whisper, Say, Yell }

/// <summary>A line a player spoke aloud, as the knights can hear it.</summary>
public sealed record HeardLine(IServerPlayer Player, Vintagestory.API.MathTools.Vec3d Pos, Volume Volume, string Text, string? Language, bool Understood);

/// <summary>
/// Range-limited speech for the knights, both ways. Uses The BASICs proximity chat when it is installed
/// (a soft dependency through reflection: holyorder still loads without it, and never links to its code).
/// Without it, falls back to vanilla General chat filtered by distance.
///  - Hearing: BASICs' ProximityChatMessageProcessed event, or vanilla PlayerChat.
///  - Speaking: BASICs' SendEntitySpeech when that version has it (ranges, walls, languages, bubbles),
///    otherwise our own distance-filtered send with a vanilla bubble.
/// </summary>
public sealed class LocalChat
{
    private readonly ICoreServerAPI api;
    private readonly HolyOrderConfig cfg;
    private object? basics;
    private MethodInfo? sendEntitySpeech;
    private Type? requestType, modeType;
    private readonly List<PendingQuestion> pending = new();
    private static readonly Regex VanillaLine = new(@"^.*?> (.+)$", RegexOptions.Singleline);
    private static readonly Regex Tags = new(@"<[^>]*>");

    /// <summary>Every player line heard anywhere. Listeners decide which knights were in earshot (see <see cref="InEarshot"/>).</summary>
    public event Action<HeardLine>? Heard;

    public bool BasicsHearing { get; private set; }
    public bool BasicsSpeech => sendEntitySpeech != null;
    public int GroupId { get; private set; } = GlobalConstants.GeneralChatGroup;

    public LocalChat(ICoreServerAPI api, HolyOrderConfig cfg)
    {
        this.api = api;
        this.cfg = cfg;
    }

    /// <summary>Call once all mods have started (RunGame phase), so BASICs is there to be found.</summary>
    public void Start()
    {
        if (cfg.UseTheBasicsChat) HookBasics();
        if (!BasicsHearing) api.Event.PlayerChat += OnVanillaChat;
        api.Event.RegisterGameTickListener(_ => ExpireQuestions(), 1000);
        api.Logger.Notification("[HolyOrder] Local chat: hearing via {0}, speech via {1}.",
            BasicsHearing ? "The BASICs" : "vanilla chat", BasicsSpeech ? "The BASICs entity speech" : "holyorder (distance-filtered)");
    }

    // ------------------------------------------------------------------ speaking

    public int Range(Volume v) => v switch { Volume.Whisper => cfg.ChatRangeWhisper, Volume.Yell => cfg.ChatRangeYell, _ => cfg.ChatRangeSay };

    /// <summary>Speak aloud from an entity. Returns how many players heard it.</summary>
    public int Speak(Entity speaker, string name, string text, Volume volume = Volume.Say)
    {
        if (speaker?.Pos == null || string.IsNullOrWhiteSpace(text)) return 0;
        if (sendEntitySpeech != null)
        {
            try
            {
                var req = Activator.CreateInstance(requestType!)!;
                Set(req, "Speaker", speaker);
                Set(req, "SpeakerName", name);
                Set(req, "SpeakerNameColor", cfg.KnightNameColor);
                Set(req, "Message", text);
                Set(req, "Mode", Enum.Parse(modeType!, volume == Volume.Say ? "Normal" : volume.ToString()));
                Set(req, "Language", cfg.KnightSpeechLanguage);
                return (int)sendEntitySpeech.Invoke(basics, new[] { req })!;
            }
            catch (Exception e)
            {
                api.Logger.Warning("[HolyOrder] BASICs entity speech failed, using our own: {0}", e.InnerException?.Message ?? e.Message);
                sendEntitySpeech = null;
            }
        }
        return SpeakOurselves(speaker, name, text, volume);
    }

    private int SpeakOurselves(Entity speaker, string name, string text, Volume volume)
    {
        string verb = volume switch { Volume.Whisper => "whispers", Volume.Yell => "shouts", _ => "says" };
        string safe = Escape(text.Trim());
        string line = $"<strong>{Escape(name)}</strong> {verb}, \"{safe}\"";
        string? bubble = speaker.EntityId is > 0 and <= int.MaxValue ? $"from:{speaker.EntityId},msg:{safe}" : null;
        int range = Range(volume), heard = 0;
        foreach (var plr in api.World.AllOnlinePlayers.OfType<IServerPlayer>())
        {
            if (plr.Entity?.Pos == null || plr.Entity.Pos.Dimension != speaker.Pos.Dimension || plr.Entity.Pos.DistanceTo(speaker.Pos) >= range) continue;
            plr.SendMessage(GroupId, line, EnumChatType.OthersMessage, bubble);
            heard++;
        }
        api.Logger.Chat($"{name} {verb}: {text}");
        return heard;
    }

    // ------------------------------------------------------------------ questions

    private sealed record PendingQuestion(Entity Asker, string AskerName, string PlayerUid, double Expires, Action<Answer> OnAnswer)
    {
        public int Reminders { get; set; }
    }

    /// <summary>
    /// The knight asks a player a yes/no question aloud and waits for the answer in local chat.
    /// The callback gets Yes or No, or Unclear when the player walked off, stayed silent past the timeout,
    /// or never answered plainly. A new question to the same player replaces the old one.
    /// </summary>
    public void Ask(Entity asker, string askerName, IServerPlayer player, string question, Action<Answer> onAnswer, double timeoutSeconds = 30)
    {
        pending.RemoveAll(q => q.PlayerUid == player.PlayerUID);
        pending.Add(new PendingQuestion(asker, askerName, player.PlayerUID, api.World.ElapsedMilliseconds / 1000.0 + timeoutSeconds, onAnswer));
        Speak(asker, askerName, question, Volume.Say);
    }

    public bool IsAwaitingAnswerFrom(string playerUid) => pending.Any(q => q.PlayerUid == playerUid);

    private void TryAnswer(HeardLine line)
    {
        var q = pending.FirstOrDefault(p => p.PlayerUid == line.Player.PlayerUID);
        if (q == null || !q.Asker.Alive || !InEarshot(q.Asker, line)) return;
        var answer = line.Understood ? AnswerParser.Parse(line.Text) : Answer.Unclear;
        if (answer == Answer.Unclear)
        {
            if (q.Reminders++ == 0) Speak(q.Asker, q.AskerName, line.Understood ? "Answer plainly. Yes or no." : "Speak a tongue I know. Yes or no.");
            return;
        }
        pending.Remove(q);
        Safe(() => q.OnAnswer(answer));
    }

    private void ExpireQuestions()
    {
        if (pending.Count == 0) return;
        double now = api.World.ElapsedMilliseconds / 1000.0;
        foreach (var q in pending.Where(q => now > q.Expires || !q.Asker.Alive).ToList())
        {
            pending.Remove(q);
            Safe(() => q.OnAnswer(Answer.Unclear));
        }
    }

    /// <summary>Whether an entity stood close enough to hear the line at the volume it was spoken.</summary>
    public bool InEarshot(Entity listener, HeardLine line) =>
        listener?.Pos != null && listener.Pos.Dimension == line.Player.Entity?.Pos.Dimension &&
        listener.Pos.XYZ.DistanceTo(line.Pos) < Range(line.Volume);

    // ------------------------------------------------------------------ hearing

    private void Publish(HeardLine line)
    {
        TryAnswer(line);
        var handlers = Heard;
        if (handlers == null) return;
        foreach (Action<HeardLine> h in handlers.GetInvocationList()) Safe(() => h(line));
    }

    private void OnVanillaChat(IServerPlayer byPlayer, int channelId, ref string message, ref string data, BoolRef consumed)
    {
        if (channelId != GlobalConstants.GeneralChatGroup || byPlayer?.Entity?.Pos == null || string.IsNullOrWhiteSpace(message)) return;
        var m = VanillaLine.Match(message);
        string text = Unescape(Tags.Replace(m.Success ? m.Groups[1].Value : message, "")).Trim();
        if (text.Length == 0 || text.StartsWith("/")) return;
        // Vanilla chat has no volume; the knights treat it as normal speech.
        Publish(new HeardLine(byPlayer, byPlayer.Entity.Pos.XYZ, Volume.Say, text, null, true));
    }

    private void HookBasics()
    {
        try
        {
            basics = api.ModLoader.GetModSystem("thebasics.ModSystems.ProximityChat.RPProximityChatSystem");
            if (basics == null) return;
            var t = basics.GetType();
            GroupId = (int)(t.GetProperty("ProximityChatGroupId")?.GetValue(basics) ?? GlobalConstants.GeneralChatGroup);

            var ev = t.GetEvent("ProximityChatMessageProcessed");
            if (ev?.EventHandlerType != null)
            {
                var handler = Delegate.CreateDelegate(ev.EventHandlerType, this, typeof(LocalChat).GetMethod(nameof(OnBasicsMessage), BindingFlags.NonPublic | BindingFlags.Instance)!);
                ev.AddEventHandler(basics, handler);
                BasicsHearing = true;
            }

            sendEntitySpeech = t.GetMethod("SendEntitySpeech");
            requestType = sendEntitySpeech?.GetParameters().FirstOrDefault()?.ParameterType;
            modeType = requestType?.GetProperty("Mode")?.PropertyType;
            if (requestType == null || modeType == null) sendEntitySpeech = null;
        }
        catch (Exception e)
        {
            api.Logger.Warning("[HolyOrder] Could not hook The BASICs, using vanilla chat: {0}", e.Message);
            BasicsHearing = false;
            sendEntitySpeech = null;
            GroupId = GlobalConstants.GeneralChatGroup;
        }
    }

    // Bound to BASICs' EventHandler<ProximityChatMessageEventArgs> by delegate contravariance.
    private void OnBasicsMessage(object? sender, EventArgs args)
    {
        try
        {
            var t = args.GetType();
            if (t.GetProperty("Kind")?.GetValue(args)?.ToString() != "Speech") return;
            if (t.GetProperty("SendingPlayer")?.GetValue(args) is not IServerPlayer player || player.Entity?.Pos == null) return;
            string text = Unescape(t.GetProperty("ProcessedMessage")?.GetValue(args) as string ?? "").Trim();
            if (text.Length == 0) return;
            var volume = t.GetProperty("Mode")?.GetValue(args)?.ToString() switch { "Whisper" => Volume.Whisper, "Yell" => Volume.Yell, _ => Volume.Say };
            var langObj = t.GetProperty("Language")?.GetValue(args);
            string? lang = langObj?.GetType().GetProperty("Name")?.GetValue(langObj) as string;
            bool understood = lang == null || cfg.KnightLanguages == null || cfg.KnightLanguages.Count == 0 ||
                              cfg.KnightLanguages.Any(l => string.Equals(l, lang, StringComparison.OrdinalIgnoreCase));
            Publish(new HeardLine(player, player.Entity.Pos.XYZ, volume, text, lang, understood));
        }
        catch (Exception e)
        {
            api.Logger.Warning("[HolyOrder] Could not read a BASICs chat line: {0}", e.Message);
        }
    }

    // ------------------------------------------------------------------ helpers

    private static void Set(object target, string prop, object? value) => target.GetType().GetProperty(prop)?.SetValue(target, value);
    private static string Escape(string s) => s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
    private static string Unescape(string s) => s.Replace("&lt;", "<").Replace("&gt;", ">").Replace("&quot;", "\"").Replace("&amp;", "&");

    private void Safe(Action a)
    {
        try { a(); }
        catch (Exception e) { api.Logger.Error("[HolyOrder] Chat handler failed: {0}", e); }
    }
}
