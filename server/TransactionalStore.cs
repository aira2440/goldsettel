using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;

// The pilot's public DTO continues to use toman. The relational boundary uses IRR.
internal static class StoreUnits
{
    internal static long ToIrr(long toman) => checked(toman * 10);
    internal static long ToToman(long irr) => irr % 10 == 0 ? irr / 10
        : throw new InvalidDataException("Legacy DTO cannot represent fractional toman.");
    internal static Order ReadOrder(StoreOrder row, Order evidence, bool includeQuarantine = true) => evidence with
    {
        Amount = row.AllocationPlanId is not null ? row.AmountIrr / 10 : ToToman(row.AmountIrr),
        AllocationPlanId = row.AllocationPlanId,
        AllocationAmountIrr = row.AllocationPlanId is not null ? row.AmountIrr : null,
        Paid = row.AllocationPlanId is not null ? row.PaidIrr / 10 : ToToman(row.PaidIrr),
        PaidAmountIrr = evidence.PaidAmountIrr is not null ? row.PaidIrr : null,
        Quarantined = includeQuarantine ? row.Quarantined : evidence.Quarantined,
        SendStatus = includeQuarantine && row.Quarantined ? "held" : evidence.SendStatus
    };

    internal static string Id(long id) => id.ToString(CultureInfo.InvariantCulture);
}

// Source evidence is retained as JSON for fields not yet promoted to typed columns.
// Keys, relationships, money and time are relational fields, not JSON lookups.
internal sealed class StoreCustomer { public string Id { get; set; } = ""; public int Version { get; set; } = 1; }
internal sealed class StoreChannel { public string Id { get; set; } = ""; public string CustomerId { get; set; } = ""; public int Version { get; set; } = 1; public string Title { get; set; } = ""; }
internal sealed class StoreMember { public string ChannelId { get; set; } = ""; public string UserId { get; set; } = ""; public int Version { get; set; } = 1; }
internal sealed class StoreInbox
{
    public int Id { get; set; }
    public string Channel { get; set; } = "";
    public string ChatId { get; set; } = "";
    public string MessageId { get; set; } = "";
    public int Revision { get; set; }
    public string CustomerId { get; set; } = "";
    public string SenderId { get; set; } = "";
    public DateTimeOffset SentUtc { get; set; }
    public int OffsetMinutes { get; set; }
    public string Evidence { get; set; } = "";
    public bool Quarantined { get; set; }
}
internal sealed class StoreAttachment { public int InboxId { get; set; } public string Path { get; set; } = ""; public string Sha256 { get; set; } = ""; }
internal sealed class StoreOrder { public int Id { get; set; } public int InboxId { get; set; } public Guid? AllocationPlanId { get; set; } public long AmountIrr { get; set; } public long PaidIrr { get; set; } public string Evidence { get; set; } = ""; public bool Quarantined { get; set; } }
internal sealed class StoreEntry { public int InboxId { get; set; } public int OrderId { get; set; } public long AmountIrr { get; set; } public string Reference { get; set; } = ""; public string Evidence { get; set; } = ""; public bool Quarantined { get; set; } }
internal sealed class StoreAudit { public int Id { get; set; } public DateTimeOffset AtUtc { get; set; } public int OffsetMinutes { get; set; } public string Evidence { get; set; } = ""; }
internal sealed class StoreJob { public int InboxId { get; set; } public string Evidence { get; set; } = ""; }
internal sealed class StoreOutbox { public string BusinessKey { get; set; } = ""; public int? OrderId { get; set; } public int? EntryId { get; set; } public string Status { get; set; } = ""; public bool Quarantined { get; set; } }
internal sealed class StoreUpdate { public string BotId { get; set; } = ""; public string UpdateId { get; set; } = ""; public string? Envelope { get; set; } }
internal sealed class StoreRevision { public int InboxId { get; set; } public int Revision { get; set; } public string UpdateId { get; set; } = ""; public string Evidence { get; set; } = ""; }
internal sealed class StoreCheckpoint
{
    public int Id { get; set; } = 1;
    public int SchemaVersion { get; set; } = 1;
    public string SourceSha256 { get; set; } = "";
    public string AttachmentLinksSha256 { get; set; } = "";
    public string? BotId { get; set; }
    public string? OwnerId { get; set; }
    public string Cursor { get; set; } = "0";
    public string Counts { get; set; } = "";
    public string Stage { get; set; } = "staged";
    public DateTimeOffset ImportedUtc { get; set; }
    public string? MediaProjection { get; set; }
    public string? SecurityProjection { get; set; }
    public string? ActivationId { get; set; }
    public string OriginalSnapshotBase64 { get; set; } = "";
}
internal sealed class StoreDb(string connection, NpgsqlConnection? session = null) : DbContext
{
    internal DbSet<StoreCheckpoint> Checkpoints => Set<StoreCheckpoint>();
    internal DbSet<StoreCustomer> Customers => Set<StoreCustomer>();
    internal DbSet<StoreChannel> Channels => Set<StoreChannel>();
    internal DbSet<StoreMember> Members => Set<StoreMember>();
    internal DbSet<StoreInbox> Inbox => Set<StoreInbox>();
    internal DbSet<StoreAttachment> Attachments => Set<StoreAttachment>();
    internal DbSet<StoreOrder> Orders => Set<StoreOrder>();
    internal DbSet<StoreEntry> Entries => Set<StoreEntry>();
    internal DbSet<StoreAudit> Audit => Set<StoreAudit>();
    internal DbSet<StoreJob> Jobs => Set<StoreJob>();
    internal DbSet<StoreOutbox> Outbox => Set<StoreOutbox>();
    internal DbSet<StoreUpdate> Updates => Set<StoreUpdate>();
    internal DbSet<StoreRevision> Revisions => Set<StoreRevision>();
    protected override void OnConfiguring(DbContextOptionsBuilder options)
    { if (session is null) options.UseNpgsql(connection); else options.UseNpgsql(session); }
    protected override void OnModelCreating(ModelBuilder b)
    {
        b.HasDefaultSchema("goldsettle");
        b.Entity<StoreCheckpoint>().HasKey(x => x.Id);
        b.Entity<StoreCustomer>().HasKey(x => x.Id);
        b.Entity<StoreChannel>().HasKey(x => x.Id);
        b.Entity<StoreChannel>().HasIndex(x => x.CustomerId).IsUnique();
        b.Entity<StoreChannel>().HasOne<StoreCustomer>().WithMany().HasForeignKey(x => x.CustomerId);
        b.Entity<StoreMember>().HasKey(x => new { x.ChannelId, x.UserId, x.Version });
        b.Entity<StoreMember>().HasOne<StoreChannel>().WithMany().HasForeignKey(x => x.ChannelId);
        b.Entity<StoreInbox>().HasKey(x => x.Id);
        b.Entity<StoreInbox>().HasIndex(x => new { x.Channel, x.ChatId, x.MessageId, x.Revision }).IsUnique();
        b.Entity<StoreInbox>().HasOne<StoreCustomer>().WithMany().HasForeignKey(x => x.CustomerId);
        b.Entity<StoreAttachment>().HasKey(x => x.InboxId);
        b.Entity<StoreAttachment>().HasOne<StoreInbox>().WithMany().HasForeignKey(x => x.InboxId);
        b.Entity<StoreOrder>().HasKey(x => x.Id);
        b.Entity<StoreOrder>().HasIndex(x => x.InboxId, "IX_Orders_SourceInboxId");
        b.Entity<StoreOrder>().HasIndex(x => x.InboxId, "IX_Orders_LegacyInboxId")
            .IsUnique().HasFilter("\"AllocationPlanId\" IS NULL");
        b.Entity<StoreOrder>().HasOne<StoreInbox>().WithMany().HasForeignKey(x => x.InboxId);
        b.Entity<StoreEntry>().HasKey(x => x.InboxId);
        b.Entity<StoreEntry>().HasOne<StoreInbox>().WithMany().HasForeignKey(x => x.InboxId);
        b.Entity<StoreEntry>().HasOne<StoreOrder>().WithMany().HasForeignKey(x => x.OrderId);
        b.Entity<StoreAudit>().HasKey(x => x.Id);
        b.Entity<StoreJob>().HasKey(x => x.InboxId);
        b.Entity<StoreJob>().HasOne<StoreInbox>().WithMany().HasForeignKey(x => x.InboxId);
        b.Entity<StoreOutbox>().HasKey(x => x.BusinessKey);
        b.Entity<StoreOutbox>().HasOne<StoreOrder>().WithMany().HasForeignKey(x => x.OrderId);
        b.Entity<StoreOutbox>().HasOne<StoreEntry>().WithMany().HasForeignKey(x => x.EntryId);
        b.Entity<StoreRevision>().HasKey(x => new { x.InboxId, x.Revision });
        b.Entity<StoreRevision>().HasOne<StoreInbox>().WithMany().HasForeignKey(x => x.InboxId);
        b.Entity<StoreUpdate>().HasKey(x => new { x.BotId, x.UpdateId });
        b.Entity<StoreOrder>().ToTable(t => t.HasCheckConstraint("order_amounts", "\"AmountIrr\" > 0 AND \"PaidIrr\" >= 0 AND \"PaidIrr\" <= \"AmountIrr\""));
        b.Entity<StoreEntry>().ToTable(t => t.HasCheckConstraint("entry_amount", "\"AmountIrr\" > 0"));
    }
}

internal sealed record StageResult(string SourceSha256, string AttachmentLinksSha256, string Counts, bool AlreadyImported);
internal static class LegacyStage
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static string Encode<T>(T value) => JsonSerializer.Serialize(value, Json);
    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    private static string Hash(string value) => Hash(Encoding.UTF8.GetBytes(value));
    private static string Id(long value) => StoreUnits.Id(value);

    // Non-destructive staging only. Must target an empty dedicated database.
    // No Telegram, Worker, API host or Kimia client is instantiated here.
    internal static StageResult Import(string connection, string snapshotPath, Action? beforeCommit = null)
    {
        var target = new NpgsqlConnectionStringBuilder(connection);
        if (target.Database is null || !target.Database.StartsWith("goldsettle_stage_", StringComparison.Ordinal))
            throw new InvalidDataException("Use a dedicated database named goldsettle_stage_*. No live database is allowed.");
        var source = File.ReadAllBytes(snapshotPath);
        var hash = Hash(source);
        var state = JsonSerializer.Deserialize<PilotState>(source, Json) ?? throw new InvalidDataException("Empty legacy snapshot.");
        if (state.Offset < 0 || state.Messages.Any(x => x.Id <= 0) || state.Orders.Any(x => x.Id <= 0))
            throw new InvalidDataException("Invalid legacy identifiers or cursor.");
        if (state.Messages.Where((m, i) => m.Id != i + 1).Any() || state.Orders.Where((o, i) => o.Id != i + 1).Any())
            throw new InvalidDataException("Non-contiguous legacy identifiers; review manually.");
        // Legacy amounts are explicitly documented as toman. Other source formats are not accepted.
        if (state.Orders.Any(x => x.StoredAmountIrr <= 0 || x.Paid < 0 || x.Paid > x.Amount) || state.Entries.Any(x => x.Amount <= 0))
            throw new InvalidDataException("Invalid legacy amounts; review source manually.");
        var messages = state.Messages.ToDictionary(x => x.Id);
        var orders = state.Orders.ToDictionary(x => x.Id);
        foreach (var order in state.Orders)
        {
            if (!messages.ContainsKey(order.SourceId) || state.Entries.Where(x => x.OrderId == order.Id).Sum(x => x.Amount) != order.Paid)
                throw new InvalidDataException("Legacy balance or source link is ambiguous; review manually.");
        }
        if (state.Entries.Any(x => !messages.ContainsKey(x.MessageId) || !orders.ContainsKey(x.OrderId)) ||
            state.PendingTelegram.Any(x => !messages.ContainsKey(x.MessageId)))
            throw new InvalidDataException("Orphan legacy entry or job; review manually.");
        // AUTH-01: invalid panel account/credential data in a legacy snapshot is rejected before any row
        // is inserted (zero rows inserted; fail closed).
        PanelAccountRules.Validate(state);
        var root = Path.GetDirectoryName(Path.GetFullPath(snapshotPath))!;
        var attachments = new List<StoreAttachment>();
        foreach (var message in state.Messages.Where(x => x.File is not null).OrderBy(x => x.Id))
        {
            var name = message.File!;
            if (Path.GetFileName(name) != name || name.Contains('\\') || name is "." or "..")
                throw new InvalidDataException("Invalid attachment link; review manually.");
            var file = new FileInfo(Path.Combine(root, name));
            if (!file.Exists || file.LinkTarget is not null) throw new InvalidDataException("Missing or linked attachment; review manually.");
            var digest = Hash(File.ReadAllBytes(file.FullName));
            if ((message.StorageDigest ?? message.Digest) is not string expected || !digest.Equals(expected, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Attachment checksum mismatch; review manually.");
            attachments.Add(new() { InboxId = message.Id, Path = name, Sha256 = digest });
        }
        var linksHash = Hash(Encode(attachments));
        using var db = new StoreDb(connection);
        // EnsureCreated is deliberately restricted to staging databases; no production migration is invoked.
        db.Database.EnsureCreated();
        // C11M: single active group per customer — reject conflicting snapshots before inserting any row
        // (zero rows; no reduction, silent drop or automatic conflict resolution in staging).
        GroupRules.ValidateLegacySnapshot(state);
        using var tx = db.Database.BeginTransaction(System.Data.IsolationLevel.Serializable);
        db.Database.ExecuteSqlRaw("SELECT pg_advisory_xact_lock(505005)");
        RuntimeStore.UpgradeSchema(db);
        var prior = db.Checkpoints.SingleOrDefault();
        if (prior is not null)
        {
            if (prior.SourceSha256 != hash || prior.AttachmentLinksSha256 != linksHash || prior.Stage != "staged")
                throw new InvalidDataException("Staging contains a different or activated import; use a new dedicated database.");
            VerifyCounts(db, prior.Counts);
            tx.Commit();
            return new(hash, linksHash, prior.Counts, true);
        }
        var customerIds = state.CustomerProfiles.Select(x => x.KimiaCode).Concat(state.Groups.Select(x => x.Customer)).Concat(state.Messages.Select(x => x.Customer))
            .Concat(state.Orders.SelectMany(x => new[] { x.Payer, x.Receiver })).Distinct(StringComparer.Ordinal);
        db.Customers.AddRange(customerIds.Select(x => new StoreCustomer { Id = x }));
        db.Channels.AddRange(state.Groups.Select(x => new StoreChannel { Id = Id(x.ChatId), CustomerId = x.Customer, Title = x.Title }));
        db.Members.AddRange(state.Groups.SelectMany(x => x.Members.Select(m => new StoreMember { ChannelId = Id(x.ChatId), UserId = Id(m) })));
        db.Inbox.AddRange(state.Messages.Select(x => new StoreInbox
        {
            Id = x.Id, Channel = x.Mode is "sample" or "manual" or "app" ? x.Mode : "telegram", ChatId = Id(x.ChatId),
            MessageId = Id(x.Mode is "sample" or "manual" ? x.Id : x.MessageId), Revision = x.Revision, CustomerId = x.Customer,
            SenderId = Id(x.Sender), SentUtc = x.SentAt.ToUniversalTime(), OffsetMinutes = (int)x.SentAt.Offset.TotalMinutes,
            Evidence = Encode(x), Quarantined = x.Mode != "live" || x.Edited || x.Status is "ordered" or "booked"
        }));
        db.Attachments.AddRange(attachments);
        db.Revisions.AddRange(state.Revisions.Select(x => new StoreRevision { InboxId = x.InboxId, Revision = x.Revision, UpdateId = x.UpdateId, Evidence = x.Evidence }));
        // The entire prior pilot used fake Kimia entries, including Telegram mode.
        // Keep the original values and references, never create active obligations/outgoing jobs from them.
        db.Orders.AddRange(state.Orders.Select(x => new StoreOrder { Id = x.Id, InboxId = x.SourceId, AllocationPlanId = x.AllocationPlanId,
            AmountIrr = x.StoredAmountIrr, PaidIrr = x.StoredPaidIrr, Quarantined = true,
            Evidence = Encode(x with { Amount = 0, Paid = 0 }) }));
        db.Entries.AddRange(state.Entries.Select(x => new StoreEntry { InboxId = x.MessageId, OrderId = x.OrderId,
            AmountIrr = StoreUnits.ToIrr(x.Amount), Reference = x.Reference, Quarantined = true, Evidence = Encode(x with { Amount = 0 }) }));
        db.Audit.AddRange(state.Activity.Select((x, i) => new StoreAudit { Id = i + 1, AtUtc = x.At.ToUniversalTime(), OffsetMinutes = (int)x.At.Offset.TotalMinutes, Evidence = Encode(x) }));
        db.Jobs.AddRange(state.PendingTelegram.Select(x => new StoreJob { InboxId = x.MessageId, Evidence = Encode(x) }));
        db.Outbox.AddRange(state.Orders.Select(x => new StoreOutbox { BusinessKey = $"order:{x.Id}", OrderId = x.Id, Quarantined = true, Status = "held" })
            .Concat(state.Orders.Where(x => x.Cancellation is { NoticeStatus: not "unneeded" })
                .Select(x => new StoreOutbox { BusinessKey = $"order:{x.Id}:cancel", OrderId = x.Id, Quarantined = true, Status = "held" }))
            .Concat(state.Entries.Select(x => new StoreOutbox { BusinessKey = $"entry:{x.MessageId}", EntryId = x.MessageId, Quarantined = true, Status = "held" }))
            .Concat(state.DayNotices.Select(x => new StoreOutbox { BusinessKey = x.Key, Quarantined = true, Status = "held" }))
            .Concat(state.ManagerReports.Select(x => new StoreOutbox { BusinessKey = x.Key, Quarantined = true, Status = "held" }))
            .Concat(RuntimeStore.PostingOutbox(state, quarantine: true)));
        // The old cursor does not prove which update IDs were observed. Never fabricate them.
        if (state.TelegramEnvelopes.Count > 0)
        {
            if (state.Bot is not long envelopeBot) throw new InvalidDataException("Raw envelopes require an identified bot.");
            db.Updates.AddRange(state.TelegramEnvelopes.Select(x => new StoreUpdate
            { BotId = Id(envelopeBot), UpdateId = x.UpdateId, Envelope = Encode(x) }));
        }
        var counts = Encode(new { customers = db.Customers.Local.Count, channels = db.Channels.Local.Count,
            members = db.Members.Local.Count, inbox = state.Messages.Count, attachments = attachments.Count, orders = state.Orders.Count,
            entries = state.Entries.Count, audit = state.Activity.Count, jobs = state.PendingTelegram.Count, outbox = db.Outbox.Local.Count,
            reservedIrr = state.Orders.Sum(x => x.StoredAmountIrr), paidIrr = state.Orders.Sum(x => x.StoredPaidIrr) });
        db.Checkpoints.Add(new() { SchemaVersion = RuntimeStore.CurrentSchemaVersion, SourceSha256 = hash, AttachmentLinksSha256 = linksHash, Counts = counts,
            MediaProjection = Encode(state.MediaReferences),
            SecurityProjection = JsonSerializer.Serialize(new SecurityProjection(state.Bindings, state.Groups, state.ReceiveRequests, state.Policies, state.Allocations,
                state.DayClosures, state.DayNotices.Select(x =>
                    x.Status is "queued" or "sending" ? x with { Status = "held" } : x).ToList(),
                state.ReminderDays, state.TimingCases, state.ExtraLedger, state.PaymentClaims, state.Postings, state.NonPaymentReports, state.CustomerProfiles, state.CustomerChanges, state.Representatives, state.Discoveries, state.RepresentativeChanges,
                state.ReleaseFlags, state.ReleaseEvents, state.ShadowDecisions,
                state.ManagerReports.Select(x =>
                    x.Status is "queued" or "sending" or "retry" ? x with { Status = "held" } : x).ToList(),
                state.GroupMembers, state.GroupMemberEvents, state.Trades, state.TradeChanges, state.TradeReviews, state.Obligations, state.TradePostings, state.PaymentShares, state.StaffDirectory ?? [], state.ArchivedGroups ?? [], state.ObservedChats ?? [],
                state.QueueWarningSettings, state.QueueWarnings, state.CreditCeilings, state.CreditReconciliations,
                state.AllocationCriteriaSettings, state.CarryOvers, state.NextDayExecutions, state.CreditorBalances,
                state.PanelAccounts, state.PanelCredentials, state.NettingProposals), Json),
            BotId = state.Bot is long bot ? Id(bot) : null, OwnerId = state.Owner is long owner ? Id(owner) : null,
            Cursor = Id(state.Offset), OriginalSnapshotBase64 = Convert.ToBase64String(source), ImportedUtc = DateTimeOffset.UtcNow });
        db.SaveChanges();
        VerifyCounts(db, counts);
        beforeCommit?.Invoke();
        tx.Commit();
        return new(hash, linksHash, counts, false);
    }

    internal static void VerifyCounts(StoreDb db, string expected)
    {
        var actual = Encode(new { customers = db.Customers.Count(), channels = db.Channels.Count(),
            members = db.Members.Count(), inbox = db.Inbox.Count(), attachments = db.Attachments.Count(), orders = db.Orders.Count(),
            entries = db.Entries.Count(), audit = db.Audit.Count(), jobs = db.Jobs.Count(), outbox = db.Outbox.Count(),
            reservedIrr = db.Orders.Sum(x => x.AmountIrr), paidIrr = db.Orders.Sum(x => x.PaidIrr) });
        if (actual != expected) throw new InvalidDataException("Staged row counts or totals do not reconcile.");
    }

    // A read-only adapter for the old UI contract, not a way to activate quarantined obligations.
    internal static PilotState ReadPreview(string connection)
    {
        using var db = new StoreDb(connection);
        var checkpoint = db.Checkpoints.AsNoTracking().Single();
        var source = JsonSerializer.Deserialize<PilotState>(Convert.FromBase64String(checkpoint.OriginalSnapshotBase64), Json)!;
        var orders = db.Orders.AsNoTracking().OrderBy(x => x.Id).AsEnumerable().Select(x =>
            StoreUnits.ReadOrder(x, JsonSerializer.Deserialize<Order>(x.Evidence, Json)!, includeQuarantine: false)).ToList();
        var entries = db.Entries.AsNoTracking().OrderBy(x => x.InboxId).AsEnumerable().Select(x =>
            JsonSerializer.Deserialize<Entry>(x.Evidence, Json)! with { Amount = StoreUnits.ToToman(x.AmountIrr), Reference = x.Reference }).ToList();
        return source with { Orders = orders, Entries = entries };
    }
}
