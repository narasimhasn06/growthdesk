using System.Globalization;
using System.Text;
using GrowthDesk.Crm.Api.Data;
using GrowthDesk.Crm.Api.WarRoom;

namespace GrowthDesk.Crm.Api.Bot;

/// What the customer asked for: a menu number (Arabic-Indic digits too) or a keyword in English or Arabic.
/// Greeting ("hi", "مرحبا") starts the bot but, unlike Menu ("menu", "0"), never takes a thread back from a person.
public enum BotChoice { None, Greeting, Menu, Register, Renew, Pricing, Staff, English, Arabic }

/// The bot's state for one conversation, read before the new message.
public sealed record BotContext(BotStage? Stage, string? Language, int Misses, DateTime? At, bool WasClosed);

/// What the bot does with one message. Reply is null when it stays quiet (a person has the thread).
/// Handoff: the thread now needs a person; HumanReason says why.
public sealed record BotTurn(string? Reply, BotStage? Stage, string Language, int Misses, bool Handoff, string? HumanReason,
    BotChoice Choice);

/// Day 10: the WhatsApp and Telegram menu bot. Pure rules, no database and no AI: the same message always gets the
/// same answer, which is what a sports club wants for registration, renewal, prices and "talk to staff".
/// - The language is picked from the first message (Arabic letters: Arabic) and can be switched by typing
///   "English" or "عربي".
/// - A menu choice is answered with the workspace's link or price list. "4", or two replies in a row that aren't a
///   choice, hand the thread to a person (NeedsHuman), and the bot stays quiet until the thread is closed or the
///   customer types "menu".
/// - The caller sends the reply through the usual send check (consent, opt-out, the 24-hour window).
public static class BotScript
{
    public const string By = "Bot";
    public const int MaxMisses = 2;
    public static readonly TimeSpan MenuExpiry = TimeSpan.FromHours(24);

    /// The bot answers only on WhatsApp and Telegram, and only where the workspace switched it on.
    public static bool Runs(Workspace ws, MessageChannel channel) => IsOn(ws, channel) && !ws.IsPaused(PauseRules.Bot);

    /// Day 36: also while it is paused, so the AI texter doesn't take over a paused bot's threads.
    public static bool IsOn(Workspace ws, MessageChannel channel) =>
        ws.BotEnabled && channel is MessageChannel.WhatsApp or MessageChannel.Telegram;

    public static BotTurn? Next(Workspace ws, BotContext c, string text, string firstName, DateTime nowUtc)
    {
        var choice = Parse(text);
        var lang = Language(text, choice, c.Language);
        var stage = c.WasClosed ? null : c.Stage;
        if (stage == BotStage.Menu && (c.At is null || nowUtc - c.At.Value > MenuExpiry)) stage = null;

        if (stage == BotStage.Staff)
        {
            if (choice != BotChoice.Menu) return null;   // a person has the thread; only "menu" or "0" starts the bot again
            stage = null;
        }

        switch (choice)
        {
            case BotChoice.Register:
                return Link(ws, lang, ws.BotRegistrationUrl, choice,
                    ar: url => $"رائع! يمكنك التسجيل من هنا: {url}\nيستغرق التسجيل حوالي 3 دقائق، وسيؤكد فريقنا موعد الحصة التجريبية برسالة.",
                    en: url => $"Great! You can register here: {url}\nIt takes about 3 minutes, and our team will confirm your trial session by message.");
            case BotChoice.Renew:
                return Link(ws, lang, ws.BotRenewalUrl, choice,
                    ar: url => $"يمكنك تجديد الاشتراك من هنا: {url}\nستصلك الفاتورة والإيصال بالبريد الإلكتروني.",
                    en: url => $"You can renew here: {url}\nYou'll get the invoice and the receipt by email.");
            case BotChoice.Pricing:
            {
                var prices = (lang == "ar" ? ws.BotPricingAr : ws.BotPricing).Trim();
                if (prices.Length == 0) prices = (lang == "ar" ? ws.BotPricing : ws.BotPricingAr).Trim();   // the other language
                if (prices.Length == 0) return Handoff(ws, lang, choice, "Asked for prices; the bot has no price list.");
                return new(prices + "\n\n" + Footer(lang), BotStage.Menu, lang, 0, false, null, choice);
            }
            case BotChoice.Staff:
                return Handoff(ws, lang, choice, "Asked to talk to a staff member (bot menu).");
            case BotChoice.Menu or BotChoice.Greeting or BotChoice.English or BotChoice.Arabic:
                return new(Welcome(ws, lang, firstName), BotStage.Menu, lang, 0, false, null, choice);
            default:
                if (stage is null) return new(Welcome(ws, lang, firstName), BotStage.Menu, lang, 0, false, null, choice);
                if (c.Misses + 1 >= MaxMisses)
                    return Handoff(ws, lang, choice, "The bot didn't understand two replies in a row.", understood: false);
                return new(Sorry(lang), BotStage.Menu, lang, c.Misses + 1, false, null, choice);
        }
    }

    // ---- reading the message ----

    private static readonly Dictionary<string, BotChoice> Words = Build(
        (BotChoice.Menu, new[] { "menu", "start", "قائمه", "القائمه" }),
        (BotChoice.Greeting, new[] { "hi", "hello", "hey", "salam", "مرحبا", "السلام", "اهلا", "هلا" }),
        (BotChoice.Register, new[] { "register", "registration", "join", "signup", "enrol", "enroll", "new", "تسجيل", "التسجيل", "سجل", "جديد" }),
        (BotChoice.Renew, new[] { "renew", "renewal", "تجديد", "التجديد", "جدد" }),
        (BotChoice.Pricing, new[] { "price", "prices", "pricing", "fee", "fees", "cost", "costs", "سعر", "السعر", "اسعار", "الاسعار", "رسوم", "الرسوم" }),
        (BotChoice.Staff, new[] { "staff", "human", "person", "agent", "someone", "talk", "speak", "call", "موظف", "الموظف", "شخص", "تحدث", "اتصال" }),
        (BotChoice.English, new[] { "english", "انجليزي", "انجليزيه", "الانجليزيه" }),
        (BotChoice.Arabic, new[] { "arabic", "عربي", "العربيه" }));

    private static Dictionary<string, BotChoice> Build(params (BotChoice Choice, string[] Words)[] groups)
    {
        var d = new Dictionary<string, BotChoice>(StringComparer.Ordinal);
        foreach (var (choice, words) in groups)
            foreach (var w in words) d[Normalize(w)] = choice;
        return d;
    }

    // When a short message names two things ("hi, prices?"), the more specific one wins.
    private static readonly BotChoice[] Priority =
        [BotChoice.Staff, BotChoice.Renew, BotChoice.Register, BotChoice.Pricing, BotChoice.English, BotChoice.Arabic, BotChoice.Menu,
         BotChoice.Greeting];

    /// A menu number, or a keyword in a short message. Longer messages are questions for a person, not choices.
    public static BotChoice Parse(string? text)
    {
        var t = Normalize(text);
        if (t.Length == 0) return BotChoice.None;
        switch (t)
        {
            case "0": return BotChoice.Menu;
            case "1": return BotChoice.Register;
            case "2": return BotChoice.Renew;
            case "3": return BotChoice.Pricing;
            case "4": return BotChoice.Staff;
        }
        if (t.StartsWith("/start", StringComparison.Ordinal)) return BotChoice.Menu;   // Telegram's Start button
        if (t.Length > 40) return BotChoice.None;
        var found = t.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(w => Words.TryGetValue(w, out var ch) ? ch : BotChoice.None).Where(ch => ch != BotChoice.None).ToHashSet();
        return Priority.FirstOrDefault(found.Contains, BotChoice.None);
    }

    /// "ar" when the message has Arabic letters or asks for Arabic, "en" when it has Latin letters or asks for
    /// English, else the conversation's language so far (a lone "2" keeps it), else English.
    public static string Language(string? text, BotChoice choice, string? current)
    {
        if (choice == BotChoice.Arabic) return "ar";
        if (choice == BotChoice.English) return "en";
        var s = text ?? "";
        if (s.Any(IsArabicLetter)) return "ar";
        if (s.Any(ch => ch is >= 'a' and <= 'z' or >= 'A' and <= 'Z')) return "en";
        return current is "ar" or "en" ? current : "en";
    }

    private static bool IsArabicLetter(char ch) => ch is >= 'ء' and <= 'ي';

    /// Lower case; Arabic-Indic and Persian digits become 0-9; Arabic diacritics dropped and alef, teh marbuta and
    /// alef maksura forms folded; punctuation and emoji become spaces.
    internal static string Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var sb = new StringBuilder(text.Length);
        foreach (var raw in text.Trim().ToLowerInvariant())
        {
            var ch = raw switch
            {
                >= '٠' and <= '٩' => (char)('0' + (raw - '٠')),
                >= '۰' and <= '۹' => (char)('0' + (raw - '۰')),
                'أ' or 'إ' or 'آ' => 'ا',
                'ة' => 'ه',
                'ى' => 'ي',
                _ => raw,
            };
            if (ch is >= 'ً' and <= 'ٟ' or 'ـ') continue;   // tashkeel and tatweel
            if (ch == '/' && sb.Length == 0) { sb.Append(ch); continue; }   // keep /start
            var cat = CharUnicodeInfo.GetUnicodeCategory(ch);
            sb.Append(char.IsLetterOrDigit(ch) || cat == UnicodeCategory.NonSpacingMark ? ch : ' ');
        }
        return string.Join(' ', sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    // ---- what the bot says ----

    public static string Welcome(Workspace ws, string lang, string firstName)
    {
        var name = firstName.Length > 0 ? " " + firstName : "";
        return lang == "ar"
            ? $"أهلاً{name}! مرحباً بك في {ws.Name}. أرسل رقم الخيار:\n{Menu("ar")}\n\nFor English, type: English"
            : $"Hi{name}! Welcome to {ws.Name}. Reply with a number:\n{Menu("en")}\n\nللعربية، اكتب: عربي";
    }

    public static string Menu(string lang) => lang == "ar"
        ? "1. تسجيل جديد\n2. تجديد الاشتراك\n3. الأسعار\n4. التحدث مع أحد الموظفين"
        : "1. New registration\n2. Renew a subscription\n3. Prices\n4. Talk to a staff member";

    private static string Sorry(string lang) => lang == "ar"
        ? $"عذراً، لم أفهم. أرسل رقماً من 1 إلى 4:\n{Menu("ar")}"
        : $"Sorry, I didn't catch that. Please reply with a number from 1 to 4:\n{Menu("en")}";

    private static string Footer(string lang) => lang == "ar"
        ? "أرسل 0 للقائمة أو 4 للتحدث مع أحد الموظفين."
        : "Reply 0 for the menu or 4 to talk to a staff member.";

    private static BotTurn Link(Workspace ws, string lang, string url, BotChoice choice, Func<string, string> ar, Func<string, string> en)
    {
        url = url.Trim();
        if (url.Length == 0) return Handoff(ws, lang, choice, $"Asked for {(choice == BotChoice.Renew ? "renewal" : "registration")}; the bot has no link.");
        return new((lang == "ar" ? ar(url) : en(url)) + "\n\n" + Footer(lang), BotStage.Menu, lang, 0, false, null, choice);
    }

    private static BotTurn Handoff(Workspace ws, string lang, BotChoice choice, string reason, bool understood = true)
    {
        var hours = $"{ws.TextingStartHour:00}:00–{ws.TextingEndHour:00}:00";
        var text = (lang, understood) switch
        {
            ("ar", true) => $"شكراً! تم تحويل محادثتك إلى فريقنا، وسيرد عليك أحد الموظفين هنا قريباً (من {ws.TextingStartHour:00}:00 إلى {ws.TextingEndHour:00}:00).",
            ("ar", false) => "سأحوّل رسالتك إلى فريقنا ليساعدك أحد الموظفين، وسيرد عليك هنا قريباً.",
            (_, true) => $"Thanks! I've passed your chat to our team. A staff member will reply here soon ({hours}).",
            _ => "I'll pass your message to our team so a person can help. Someone will reply here soon.",
        };
        return new(text, BotStage.Staff, lang, 0, true, reason, choice);
    }
}
