using GrowthDesk.Crm.Api.Data;
using GrowthDesk.Crm.Api.Endpoints;
using Microsoft.EntityFrameworkCore;

namespace GrowthDesk.Crm.Api.Inbox;

/// Day 6 start-up step, once per workspace (InboxSetUpAt): gives each workspace its inbox channels and, for the
/// demo workspaces, a few invented conversations so the Day 7 inbox screen has something to show.
///
/// Channel addresses: Harbourline and Northpaw read email from the local GreenMail mailboxes; Harbourline owns the
/// Twilio number (Inbox:Seed:SmsNumber, TWILIO_FROM_NUMBER, bought on Day 10) and Falcon the WhatsApp test number
/// (Inbox:Seed:WhatsAppPhoneNumberId, WHATSAPP_PHONE_NUMBER_ID) and the Telegram bot. Every workspace gets a web chat
/// key. A manager can change any of them (PUT /inbox/channels/{channel}).
public static class InboxSeeder
{
    public static async Task UpgradeToDay6Async(IServiceProvider services, IConfiguration config)
    {
        List<Guid> pending;
        using (var scope = services.CreateScope())
            pending = await scope.ServiceProvider.GetRequiredService<CrmDb>().Workspaces.AsNoTracking()
                .Where(w => w.InboxSetUpAt == null).Select(w => w.Id).ToListAsync();

        foreach (var id in pending)
        {
            using var scope = services.CreateScope();
            var sp = scope.ServiceProvider;
            var db = sp.GetRequiredService<CrmDb>();
            var access = sp.GetRequiredService<WorkspaceAccess>();
            var inbox = sp.GetRequiredService<InboxService>();
            var log = sp.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(InboxSeeder));
            var now = sp.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime;
            var ws = await db.Workspaces.SingleAsync(w => w.Id == id);
            access.Set(ws, null, MemberRole.Manager);

            var channels = 0;
            foreach (var (channel, address, label) in ChannelsFor(ws, config))
            {
                if (address is null || await db.InboxChannels.AnyAsync(c => c.Channel == channel)) continue;
                if (await db.InboxChannels.IgnoreQueryFilters().AnyAsync(c => c.Channel == channel && c.Address == address)) continue;
                db.InboxChannels.Add(new InboxChannel { Channel = channel, Address = address, Label = label, CreatedAt = now });
                channels++;
            }

            int threads = 0, messages = 0;
            if (DemoThreads.TryGetValue(ws.Slug, out var demo) && !await db.Conversations.AnyAsync())
            {
                var emails = demo.Select(t => t.Email).ToList();
                var contacts = await db.Contacts.Where(c => c.Email != null && emails.Contains(c.Email)).ToListAsync();
                var author = await db.Members.Where(m => m.Role == MemberRole.Manager).OrderBy(m => m.AddedAt)
                    .Select(m => m.DisplayName).FirstOrDefaultAsync() ?? "Team";
                foreach (var t in demo)
                {
                    var c = contacts.FirstOrDefault(x => x.Email == t.Email);
                    if (c is null) continue;
                    var conversation = await inbox.GetOrCreateConversationAsync(c, CancellationToken.None);
                    conversation.CreatedAt = now.AddMinutes(-t.Lines.Max(l => l.MinutesAgo));
                    foreach (var line in t.Lines.OrderByDescending(l => l.MinutesAgo))
                    {
                        var at = now.AddMinutes(-line.MinutesAgo);
                        var inbound = line.Status == MessageStatus.Received;
                        db.InboxMessages.Add(new InboxMessage
                        {
                            ConversationId = conversation.Id, ContactId = c.Id, Channel = line.Channel,
                            Direction = inbound ? MessageDirection.In : MessageDirection.Out,
                            Subject = line.Subject, Body = line.Body, Status = line.Status, At = at, StatusAt = at,
                            By = inbound ? $"{c.FirstName} {c.LastName}".Trim() : author, Detail = inbound ? null : "Demo seed",
                        });
                        if (conversation.LastPreview.Length == 0 || at >= conversation.LastMessageAt)
                        {
                            conversation.LastMessageAt = at;
                            conversation.LastPreview = InboxText.Preview(line.Subject, line.Body);
                            conversation.LastDirection = inbound ? MessageDirection.In : MessageDirection.Out;
                            conversation.LastChannel = line.Channel;
                        }
                        if (inbound)
                        {
                            conversation.LastInboundAt = conversation.LastInboundAt is { } li && li > at ? li : at;
                            conversation.Unread++;
                        }
                        else conversation.Unread = 0;
                        messages++;
                    }
                    if (t.Closed) conversation.Status = ConversationStatus.Closed;
                    threads++;
                }
            }

            ws.InboxSetUpAt = now;
            await db.SaveChangesAsync();
            log.LogInformation("Day 6 upgrade of {Workspace}: {Channels} inbox channels, {Threads} demo conversations ({Messages} messages)",
                ws.Slug, channels, threads, messages);
        }
    }

    private static IEnumerable<(MessageChannel, string?, string)> ChannelsFor(Workspace ws, IConfiguration config)
    {
        var sms = config["Inbox:Seed:SmsNumber"];
        var whatsApp = config["Inbox:Seed:WhatsAppPhoneNumberId"];
        switch (ws.Slug)
        {
            case "harbourline":
                yield return (MessageChannel.Email, "harbourline@growthdesk.local", "Harbourline mailbox");
                yield return (MessageChannel.Sms, string.IsNullOrWhiteSpace(sms) ? "+447700900999" : sms.Trim(), "Harbourline texts");
                break;
            case "northpaw":
                yield return (MessageChannel.Email, "northpaw@growthdesk.local", "Northpaw mailbox");
                yield return (MessageChannel.Sms, "+12025550199", "Northpaw texts (not bought)");
                break;
            case "falcon":
                yield return (MessageChannel.Email, "falcon@growthdesk.local", "Falcon mailbox");
                yield return (MessageChannel.WhatsApp, string.IsNullOrWhiteSpace(whatsApp) ? "100000000000001" : whatsApp.Trim(),
                    "Falcon WhatsApp (Meta test number)");
                yield return (MessageChannel.Telegram, "bot", "Falcon Telegram bot");
                break;
        }
        yield return (MessageChannel.WebChat, InboxEndpoints.NewWidgetKey(), "Website chat");
    }

    private sealed record Line(MessageChannel Channel, int MinutesAgo, MessageStatus Status, string Body, string? Subject = null);
    private sealed record DemoThread(string Email, Line[] Lines, bool Closed = false);

    private const MessageStatus In = MessageStatus.Received;

    // Invented conversations with the Day 3 demo contacts (matched by email). Minutes ago, newest last.
    private static readonly Dictionary<string, DemoThread[]> DemoThreads = new()
    {
        ["harbourline"] =
        [
            new("olivia.grant@example.com",
            [
                new(MessageChannel.Sms, 26 * 60, In, "Hi, it's Olivia. Is Saturday at 10 still OK for the valuation on Kingsbridge Road?"),
                new(MessageChannel.Sms, 25 * 60, MessageStatus.Delivered, "Hi Olivia, yes: Saturday 10:00 is booked with Ben. He'll bring the local comparables."),
                new(MessageChannel.Sms, 40, In, "Great, thanks. Could he also look at the garage conversion while he's there?"),
            ]),
            new("aisha.rahman@example.org",
            [
                new(MessageChannel.Email, 3 * 60, In,
                    "Hello, I filled in your valuation quiz yesterday. When could someone come round? Weekday evenings suit us best.\n\nThanks,\nAisha",
                    "Valuation for our 4-bed detached"),
            ]),
            new("priya.shah@example.org",
            [
                new(MessageChannel.WhatsApp, 2 * 24 * 60, In, "Do you have any 2-bed flats under £300k near the station?"),
                new(MessageChannel.WhatsApp, 2 * 24 * 60 - 20, MessageStatus.Read, "Hi Priya, three at the moment. I'll email you the links this afternoon."),
                new(MessageChannel.Email, 2 * 24 * 60 - 180, MessageStatus.Sent,
                    "Hi Priya,\n\nHere are the three 2-bed flats under £300k within ten minutes of the station. Viewings are open this Thursday and Saturday.\n\nBest wishes,\nHarbourline Estates",
                    "2-bed flats near the station"),
            ], Closed: true),
        ],
        ["northpaw"] =
        [
            new("jenna@pawsandco.example.com",
            [
                new(MessageChannel.Email, 5 * 60, In,
                    "Hi Northpaw team,\n\nCould we reorder 40 tubs of the salmon bites and 20 bags of duck chews for delivery by next Friday?\n\nJenna, Paws & Co",
                    "Reorder for Paws & Co"),
            ]),
            new("kevin.park@example.net",
            [
                new(MessageChannel.Sms, 26 * 60, In, "Do you ship to vet clinics in Maryland?"),
                new(MessageChannel.Sms, 25 * 60, MessageStatus.Delivered, "Hi Kevin, yes: free shipping to Maryland clinics on orders over $150."),
            ]),
        ],
        ["falcon"] =
        [
            new("omar.alfarsi@example.com",
            [
                new(MessageChannel.WhatsApp, 3 * 60, In, "السلام عليكم، هل يوجد مكان لابني في فصل كرة القدم يوم السبت؟"),
                new(MessageChannel.WhatsApp, 3 * 60 - 10, MessageStatus.Read,
                    "وعليكم السلام! نعم، بقي مكانان في فصل السبت الساعة 4 مساءً. Yes: two places left in Saturday's 4 pm football class."),
            ]),
            new("layla.haddad@example.org",
            [
                new(MessageChannel.WhatsApp, 30, In, "Hi, can I pay the term fee in two parts?"),
            ]),
            new("james.carter@example.net",
            [
                new(MessageChannel.Email, 2 * 24 * 60, In, "Hello, is the free swimming trial on Wednesday still on?\n\nJames", "Swimming trial"),
                new(MessageChannel.Email, 2 * 24 * 60 - 60, MessageStatus.Sent, "Hi James, yes: Wednesday at 5 pm. Bring goggles and a towel.", "Re: Swimming trial"),
            ], Closed: true),
        ],
    };
}
