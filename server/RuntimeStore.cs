using System.Data;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;

// A pilot-sized unit of work. Relational rows are the source of truth; the in-memory
// DTO is a compatibility projection. All changes to a projection commit together.
internal sealed class RuntimeStore : IDisposable
{
    internal const int CurrentSchemaVersion = 23;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly NpgsqlConnection session;
    private readonly string connection;
    private bool faulted;
    private static string Encode<T>(T value) => JsonSerializer.Serialize(value, Json);
    private static T Decode<T>(string text) => JsonSerializer.Deserialize<T>(text, Json)!;
    private static string Id(long number) => StoreUnits.Id(number);
    private static long Number(string id) => long.Parse(id, System.Globalization.CultureInfo.InvariantCulture);
    internal bool IsReady()
    {
        if (faulted || session.State != ConnectionState.Open) return false;
        try
        {
            using var command = new NpgsqlCommand("SELECT 1", session) { CommandTimeout = 2 };
            return command.ExecuteScalar() is 1;
        }
        catch (NpgsqlException) { return false; }
    }

    private StoreDb Db() => new(connection, session);

    internal RuntimeStore(string connection, string directory, bool activate, long? configuredOwner)
    {
        this.connection = connection;
        var builder = new NpgsqlConnectionStringBuilder(connection) { Pooling = false };
        session = new NpgsqlConnection(builder.ConnectionString);
        try
        {
            session.Open();
            using (var command = new NpgsqlCommand("SELECT pg_try_advisory_lock(505005)", session))
                if (command.ExecuteScalar() is not true) throw new InvalidOperationException("Database already has a writer.");
            using var db = Db();
            using var tx = db.Database.BeginTransaction();
            // v1 staging can predate the runtime columns. Upgrade forward, transactionally,
            // only after checking the version using SQL independent of the EF model.
            using (var command = new NpgsqlCommand("SELECT \"SchemaVersion\" FROM goldsettle.\"Checkpoints\" WHERE \"Id\"=1", session, (NpgsqlTransaction)Microsoft.EntityFrameworkCore.Storage.DbContextTransactionExtensions.GetDbTransaction(tx)))
                if (command.ExecuteScalar() is not int version || version is < 1 or > CurrentSchemaVersion)
                    throw new InvalidDataException("Unknown or missing staging schema.");
            UpgradeSchema(db);
            var checkpoint = db.Checkpoints.Single();
            if (checkpoint.OwnerId is not null && (configuredOwner is null || Id(configuredOwner.Value) != checkpoint.OwnerId))
                throw new InvalidDataException("Validate the stored owner before activation.");
            if (checkpoint.OwnerId is null && db.Channels.Any())
                throw new InvalidDataException("Unowned channels require review.");
            var marker = Path.Combine(directory, "store.postgres");
            if (checkpoint.Stage == "staged")
            {
                if (!activate) throw new InvalidOperationException("Explicit staging activation required.");
                var source = Path.Combine(directory, "store.json");
                if (!File.Exists(source) || Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(source))) != checkpoint.SourceSha256)
                    throw new InvalidDataException("Source snapshot changed since staging.");
                LegacyStage.VerifyCounts(db, checkpoint.Counts);
                var attachments = db.Attachments.AsNoTracking().OrderBy(x => x.InboxId).ToList();
                var linkHash = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Encode(attachments))));
                if (linkHash != checkpoint.AttachmentLinksSha256) throw new InvalidDataException("Attachment links changed since staging.");
                foreach (var attachment in attachments) VerifyAttachment(directory, attachment.Path, attachment.Sha256);
                // The old Pilot indexes internal IDs by position; reject incompatible imports rather than adjusting IDs.
                if (!db.Inbox.OrderBy(x => x.Id).Select(x => x.Id).ToList().SequenceEqual(Enumerable.Range(1, db.Inbox.Count())) ||
                    !db.Orders.OrderBy(x => x.Id).Select(x => x.Id).ToList().SequenceEqual(Enumerable.Range(1, db.Orders.Count())))
                    throw new InvalidDataException("Non-contiguous pilot IDs require review.");
                // The marker is written BEFORE activation: failure leaves the directory held,
                // never silently falling back to JSON. Retry the same activation after inspection.
                var activationId = File.Exists(marker) ? File.ReadAllText(marker) : Guid.NewGuid().ToString("N");
                if (!Guid.TryParseExact(activationId, "N", out _)) throw new InvalidDataException("Invalid cutover marker.");
                if (!File.Exists(marker))
                {
                    using var file = new FileStream(marker, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    file.Write(System.Text.Encoding.UTF8.GetBytes(activationId)); file.Flush(true);
                }
                checkpoint.ActivationId = activationId;
                checkpoint.Stage = "active";
                foreach (var row in db.Inbox) row.Quarantined = true;
                foreach (var row in db.Orders) row.Quarantined = true;
                foreach (var row in db.Entries) row.Quarantined = true;
                foreach (var row in db.Outbox) { row.Quarantined = true; row.Status = "held"; }
            }
            else if (checkpoint.Stage != "active" || !File.Exists(marker) || checkpoint.ActivationId != File.ReadAllText(marker))
                throw new InvalidOperationException("Database and data directory do not match.");
            checkpoint.SchemaVersion = CurrentSchemaVersion;
            db.SaveChanges(); tx.Commit();
        }
        catch { session.Dispose(); throw new PilotException("فعال‌سازی یا بازکردن پایگاه تراکنشی ناموفق بود؛ داده‌ها را تطبیق دهید و دوباره راه‌اندازی کنید."); }
    }

    internal static void UpgradeSchema(StoreDb db)
    {
            db.Database.ExecuteSqlRaw("""
                ALTER TABLE goldsettle."Checkpoints" ADD COLUMN IF NOT EXISTS "ActivationId" text;
                ALTER TABLE goldsettle."Checkpoints" ADD COLUMN IF NOT EXISTS "SecurityProjection" text;
                ALTER TABLE goldsettle."Checkpoints" ADD COLUMN IF NOT EXISTS "MediaProjection" text;
                ALTER TABLE goldsettle."Updates" ADD COLUMN IF NOT EXISTS "Envelope" text;
                ALTER TABLE goldsettle."Orders" ADD COLUMN IF NOT EXISTS "AllocationPlanId" uuid;
                CREATE UNIQUE INDEX IF NOT EXISTS "IX_Orders_LegacyInboxId"
                    ON goldsettle."Orders" ("InboxId") WHERE "AllocationPlanId" IS NULL;
                CREATE INDEX IF NOT EXISTS "IX_Orders_SourceInboxId" ON goldsettle."Orders" ("InboxId");
                DROP INDEX IF EXISTS goldsettle."IX_Orders_InboxId";
                CREATE TABLE IF NOT EXISTS goldsettle."Revisions" (
                  "InboxId" integer NOT NULL REFERENCES goldsettle."Inbox"("Id") ON DELETE CASCADE,
                  "Revision" integer NOT NULL, "UpdateId" text NOT NULL, "Evidence" text NOT NULL,
                  PRIMARY KEY ("InboxId", "Revision"));
                """);
            // v19 (C11B): StaffDirectory is appended to the existing SecurityProjection JSON text column;
            // no new table, column or index is required and older projections load with an empty directory.
            // v20 (C11M): ArchivedGroups is appended to the same SecurityProjection JSON text column; no new
            // table, column or index, and IX_Channels_CustomerId stays UNIQUE (never dropped or recreated).
            // v21 (C11C): ObservedChats is appended to the same SecurityProjection JSON text column; no new
            // table, column or index, and older projections load with an empty observed-chat list.
            // v22 (D08A1): CreditCeilings and CreditReconciliations are appended to the same SecurityProjection
            // JSON text column; no new table, column or index, and older projections load with empty lists.
            // v23 (D02A): AllocationCriteriaSettings is appended to the same SecurityProjection JSON text
            // column; no new table, column or index, and older projections load with an empty settings list.
            // D03A1: CarryOvers and NextDayExecutions are appended to the same SecurityProjection JSON text
            // column; no new table, column or index, and older projections load with empty lists. The lists
            // are optional trailing JSON members, so CurrentSchemaVersion stays 23 for backward compatibility.
            // D06B1: CreditorBalances is appended to the same SecurityProjection JSON text column as the final
            // trailing optional member; no new table, column or index, older projections load it as an empty
            // list and older readers ignore the unknown trailing member, so CurrentSchemaVersion stays 23.
            // AUTH-01: PanelAccounts and PanelCredentials are appended to the same SecurityProjection JSON
            // text column as trailing optional members; no new table, column or index, older v23 projections
            // load them as empty lists and older readers ignore unknown trailing members, so
            // CurrentSchemaVersion stays 23 (no DDL/UpgradeSchema change).
            // AUTH-04: CustomerScope/GroupScope are trailing optional members of each PanelAccount record in
            // the same SecurityProjection JSON text column; older projections load them as null, older readers
            // ignore unknown trailing members, and no DDL/UpgradeSchema change is required (schema stays 23).
            // D08B1: NettingProposals is appended to the same SecurityProjection JSON text column as the final
            // trailing optional member; no new table, column or index, older projections load it as an empty
            // list and older readers ignore the unknown trailing member, so CurrentSchemaVersion stays 23.
    }

    private static void VerifyAttachment(string directory, string name, string hash)
    {
        if (Path.GetFileName(name) != name || name.Contains('\\') || name is "." or "..") throw new InvalidDataException("Invalid attachment path.");
        var file = new FileInfo(Path.Combine(directory, name));
        if (!file.Exists || file.LinkTarget is not null || !Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file.FullName))).Equals(hash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Attachment mismatch.");
    }

    internal PilotState Load()
    {
        using var db = Db();
        var check = db.Checkpoints.AsNoTracking().Single();
        var projection = check.SecurityProjection is null ? null : Decode<SecurityProjection>(check.SecurityProjection);
        // AUTH-01: persisted panel account/credential data is validated fail-closed on load
        // (malformed, duplicated, unnormalized or ambiguous state is rejected, never repaired).
        var panelAccounts = projection?.PanelAccounts ?? [];
        var panelCredentials = projection?.PanelCredentials ?? [];
        PanelAccountRules.Validate(panelAccounts, panelCredentials);
        var members = db.Members.AsNoTracking().ToList();
        var channels = db.Channels.AsNoTracking().ToList();
        return new PilotState
        {
            Owner = check.OwnerId is null ? null : Number(check.OwnerId), Bot = check.BotId is null ? null : Number(check.BotId), Offset = Number(check.Cursor),
            Bindings = projection?.Bindings ?? [],
            CustomerProfiles = projection?.CustomerProfiles ?? [],
            CustomerChanges = projection?.CustomerChanges ?? [],
            Representatives = projection?.Representatives ?? [],
            Discoveries = projection?.Discoveries ?? [],
            RepresentativeChanges = projection?.RepresentativeChanges ?? [],
            ReceiveRequests = projection?.ReceiveRequests ?? [],
            Policies = projection?.Policies ?? [],
            Allocations = projection?.Allocations ?? [],
            DayClosures = projection?.DayClosures ?? [],
            DayNotices = projection?.DayNotices ?? [],
            ManagerReports = projection?.ManagerReports ?? [],
            ReminderDays = projection?.ReminderDays ?? [],
            TimingCases = projection?.TimingCases ?? [],
            ExtraLedger = projection?.ExtraLedger ?? [],
            PaymentClaims = projection?.PaymentClaims ?? [],
            Postings = projection?.Postings ?? [],
            NonPaymentReports = projection?.NonPaymentReports ?? [],
            ReleaseFlags = projection?.ReleaseFlags ?? [],
            ReleaseEvents = projection?.ReleaseEvents ?? [],
            ShadowDecisions = projection?.ShadowDecisions ?? [],
            // C11M: persisted projection groups are loaded exactly as stored; any Channel row not represented
            // there is cross-checked in read-only (never deleted or repaired) so conflicts stay visible.
            Groups = LoadGroups(projection, channels, members),
            GroupMembers = projection?.GroupMembers ?? [],
            GroupMemberEvents = projection?.GroupMemberEvents ?? [],
            Trades = projection?.Trades ?? [],
            TradeChanges = projection?.TradeChanges ?? [],
            TradeReviews = projection?.TradeReviews ?? [],
            Obligations = projection?.Obligations ?? [],
            TradePostings = projection?.TradePostings ?? [],
            PaymentShares = projection?.PaymentShares ?? [],
            StaffDirectory = projection?.StaffDirectory ?? [],
            ArchivedGroups = projection?.ArchivedGroups ?? [],
            ObservedChats = projection?.ObservedChats ?? [],
            QueueWarningSettings = projection?.QueueWarningSettings ?? [],
            QueueWarnings = projection?.QueueWarnings ?? [],
            CreditCeilings = projection?.CreditCeilings ?? [],
            CreditReconciliations = projection?.CreditReconciliations ?? [],
            AllocationCriteriaSettings = projection?.AllocationCriteriaSettings ?? [],
            CarryOvers = projection?.CarryOvers ?? [],
            NextDayExecutions = projection?.NextDayExecutions ?? [],
            CreditorBalances = projection?.CreditorBalances ?? [],
            PanelAccounts = panelAccounts,
            PanelCredentials = panelCredentials,
            NettingProposals = projection?.NettingProposals ?? [],
            Messages = db.Inbox.AsNoTracking().OrderBy(x => x.Id).AsEnumerable().Select(x => Decode<Incoming>(x.Evidence) with { Quarantined = x.Quarantined, Revision = x.Revision }).ToList(),
            Orders = db.Orders.AsNoTracking().OrderBy(x => x.Id).AsEnumerable().Select(x => StoreUnits.ReadOrder(x, Decode<Order>(x.Evidence))).ToList(),
            Entries = db.Entries.AsNoTracking().OrderBy(x => x.InboxId).AsEnumerable().Select(x => Decode<Entry>(x.Evidence) with { Amount = StoreUnits.ToToman(x.AmountIrr), Reference = x.Reference, Quarantined = x.Quarantined, Delivery = x.Quarantined ? "held" : Decode<Entry>(x.Evidence).Delivery }).ToList(),
            Activity = db.Audit.AsNoTracking().OrderBy(x => x.Id).AsEnumerable().Select(x => Decode<Activity>(x.Evidence)).ToList(),
            TelegramEnvelopes = check.BotId is null ? [] : db.Updates.AsNoTracking().Where(x => x.BotId == check.BotId && x.Envelope != null).AsEnumerable().Select(x => Decode<TelegramEnvelope>(x.Envelope!)).ToList(),
            MediaReferences = check.MediaProjection is null ? [] : Decode<List<TelegramWork>>(check.MediaProjection),
            PendingTelegram = db.Jobs.AsNoTracking().OrderBy(x => x.InboxId).AsEnumerable().Select(x => Decode<TelegramWork>(x.Evidence)).ToList(),
            Revisions = db.Revisions.AsNoTracking().OrderBy(x => x.InboxId).ThenBy(x => x.Revision).AsEnumerable().Select(x => new SourceRevision(x.InboxId, x.Revision, x.UpdateId, x.Evidence)).ToList()
        };
    }

    private static List<Group> LoadGroups(SecurityProjection? projection, List<StoreChannel> channels, List<StoreMember> members)
    {
        var groups = projection?.Groups?.ToList() ?? [];
        foreach (var row in channels.OrderBy(x => x.CustomerId, StringComparer.Ordinal).ThenBy(x => x.Id, StringComparer.Ordinal))
        {
            var chat = long.Parse(row.Id, System.Globalization.CultureInfo.InvariantCulture);
            if (groups.Any(g => g.ChatId == chat && g.Customer == row.CustomerId)) continue;
            groups.Add(new Group(row.CustomerId, chat, row.Title,
                members.Where(m => m.ChannelId == row.Id).Select(m => Number(m.UserId)).ToList()));
        }
        return groups;
    }

    // C11M: Channels rows are removed only when the same saved state carries a matching ArchivedGroups
    // snapshot (same chat and customer); any unarchived removal keeps the historical-row prohibition.
    // A persisted conflicting state may still persist bookkeeping/resolution saves: a projection-only group
    // row that cannot occupy the UNIQUE customer slot stays intact in the projection (never dropped or
    // silently rewritten) and is skipped for the relational Channels table until the conflict is resolved.
    private static HashSet<string> UpsertChannels(StoreDb db, PilotState state)
    {
        var incoming = state.Groups.Select(x => new StoreChannel { Id = Id(x.ChatId), CustomerId = x.Customer, Title = x.Title }).ToList();
        var incomingIds = incoming.Select(x => x.Id).ToHashSet(StringComparer.Ordinal);
        var existing = db.Channels.ToList();
        var removed = existing.Where(x => !incomingIds.Contains(x.Id)).ToList();
        foreach (var row in removed)
        {
            var chat = Number(row.Id);
            if (!state.ArchivedGroups.Any(a => a.Group.ChatId == chat && a.Group.Customer == row.CustomerId))
                throw new InvalidDataException("Historical row removal prohibited.");
        }
        if (removed.Count > 0)
        {
            // Remove member rows of archived channels too so the channel delete honors its foreign key
            // before the UNIQUE IX_Channels_CustomerId slot is reused.
            var removedIds = removed.Select(x => x.Id).ToHashSet(StringComparer.Ordinal);
            db.Members.RemoveRange(db.Members.Where(x => removedIds.Contains(x.ChannelId)).ToList());
            db.Channels.RemoveRange(removed);
            db.SaveChanges();
            existing = db.Channels.ToList();
        }
        var byId = existing.ToDictionary(x => x.Id, StringComparer.Ordinal);
        var byCustomer = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var row in existing) byCustomer[row.CustomerId] = row.Id;
        var skipped = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in incoming)
        {
            if (byId.TryGetValue(row.Id, out var current))
            {
                if (current.CustomerId != row.CustomerId)
                {
                    // Existing relational row moving to a customer that already holds the UNIQUE slot would
                    // violate IX_Channels_CustomerId in a persisted conflict state; keep it untouched.
                    if (byCustomer.TryGetValue(row.CustomerId, out var holder) && holder != row.Id)
                    {
                        skipped.Add(row.Id);
                        continue;
                    }
                    byCustomer.Remove(current.CustomerId);
                    byCustomer[row.CustomerId] = row.Id;
                }
                db.Entry(current).CurrentValues.SetValues(row);
                continue;
            }
            if (byCustomer.ContainsKey(row.CustomerId))
            {
                // Cannot occupy the UNIQUE IX_Channels_CustomerId slot while another row for this customer
                // remains (persisted conflict state); the projection keeps every row unchanged.
                skipped.Add(row.Id);
                continue;
            }
            db.Channels.Add(row);
            byId[row.Id] = row;
            byCustomer[row.CustomerId] = row.Id;
        }
        return skipped;
    }

    // Upsert only; never delete audit/source/history. Jobs are the sole mutable queue.
    private static void Upsert<T, TKey>(StoreDb db, DbSet<T> set, IEnumerable<T> incoming, Func<T, TKey> key, bool removeMissing = false) where T : class where TKey : notnull
    {
        var current = set.ToList().ToDictionary(key);
        foreach (var row in incoming)
            if (current.Remove(key(row), out var old)) db.Entry(old).CurrentValues.SetValues(row);
            else set.Add(row);
        if (removeMissing) set.RemoveRange(current.Values);
        else if (current.Count > 0) throw new InvalidDataException("Historical row removal prohibited.");
    }

    // C11M pre-validation before any DB write (runs outside the faulting save wrapper so nothing is written
    // and the writer stays usable): a new or worsened single-active violation is rejected explicitly. A
    // persisted conflicting state may only be saved by an explicit resolution that strictly reduces
    // violations (see GroupRules.ValidateSave). Channel removals require a matching ArchivedGroups snapshot.
    private void ValidateBeforeWrite(PilotState state)
    {
        // AUTH-01: invalid panel account/credential state is rejected before any database write.
        PanelAccountRules.Validate(state);
        using var db = Db();
        var checkpoint = db.Checkpoints.AsNoTracking().Single();
        var persisted = checkpoint.SecurityProjection is null ? null : Decode<SecurityProjection>(checkpoint.SecurityProjection);
        var channels = db.Channels.AsNoTracking().ToList();
        var baselineGroups = persisted?.Groups?.ToList() ?? [];
        foreach (var row in channels)
        {
            var chat = Number(row.Id);
            if (!baselineGroups.Any(g => g.ChatId == chat && g.Customer == row.CustomerId))
                baselineGroups.Add(new Group(row.CustomerId, chat, row.Title, []));
        }
        var incomingIds = state.Groups.Select(x => Id(x.ChatId)).ToHashSet(StringComparer.Ordinal);
        foreach (var row in channels.Where(x => !incomingIds.Contains(x.Id)))
        {
            var chat = Number(row.Id);
            if (!state.ArchivedGroups.Any(a => a.Group.ChatId == chat && a.Group.Customer == row.CustomerId))
                throw new InvalidDataException("Historical row removal prohibited.");
        }
        var violation = GroupRules.ValidateSave(state, new PilotState { Bindings = persisted?.Bindings ?? [], Groups = baselineGroups });
        if (violation is not null) throw new InvalidDataException(violation);
        if (GroupRules.UnsafeState(state) is { } unsafeState) throw new InvalidDataException(unsafeState);
    }

    internal void Save(PilotState state, string directory, long? updateId = null, Action? beforeCommit = null)
    {
        if (faulted || session.State != ConnectionState.Open) throw new IOException("Transactional writer requires restart.");
        ValidateBeforeWrite(state);
        try
        {
            using var db = Db(); using var tx = db.Database.BeginTransaction();
            var checkpoint = db.Checkpoints.Single();
            if (checkpoint.Stage != "active") throw new InvalidOperationException("Not active.");
            var customers = state.CustomerProfiles.Select(x => x.KimiaCode).Concat(state.Groups.Select(x => x.Customer)).Concat(state.Messages.Select(x => x.Customer)).Concat(state.Orders.SelectMany(x => new[] { x.Payer, x.Receiver })).Distinct(StringComparer.Ordinal);
            Upsert(db, db.Customers, customers.Select(x => new StoreCustomer { Id = x }), x => x.Id);
            var skippedChannels = UpsertChannels(db, state);
            Upsert(db, db.Members, state.Groups.Where(x => !skippedChannels.Contains(Id(x.ChatId))).SelectMany(x => x.Members.Select(m => new StoreMember { ChannelId = Id(x.ChatId), UserId = Id(m) })), x => (x.ChannelId, x.UserId, x.Version), removeMissing: true);
            Upsert(db, db.Inbox, state.Messages.Select(x => new StoreInbox { Id = x.Id, Channel = x.Mode is "sample" or "manual" or "app" ? x.Mode : "telegram", ChatId = Id(x.ChatId), MessageId = Id(x.Mode is "sample" or "manual" ? x.Id : x.MessageId), Revision = x.Revision, CustomerId = x.Customer, SenderId = Id(x.Sender), SentUtc = x.SentAt.ToUniversalTime(), OffsetMinutes = (int)x.SentAt.Offset.TotalMinutes, Evidence = Encode(x), Quarantined = x.Quarantined }), x => x.Id);
            var attachments = state.Messages.Where(x => x.File is not null).Select(x => new StoreAttachment { InboxId = x.Id, Path = x.File!, Sha256 = x.StorageDigest ?? x.Digest ?? throw new InvalidDataException("Missing digest.") }).ToList();
            var existingAttachments = db.Attachments.AsNoTracking().ToDictionary(x => x.InboxId);
            foreach (var attachment in attachments)
                if (!existingAttachments.TryGetValue(attachment.InboxId, out var existing) || existing.Path != attachment.Path || existing.Sha256 != attachment.Sha256)
                    VerifyAttachment(directory, attachment.Path, attachment.Sha256);
            Upsert(db, db.Attachments, attachments, x => x.InboxId);
            Upsert(db, db.Orders, state.Orders.Select(x => new StoreOrder { Id = x.Id, InboxId = x.SourceId, AllocationPlanId = x.AllocationPlanId, AmountIrr = x.StoredAmountIrr, PaidIrr = x.StoredPaidIrr, Evidence = Encode(x with { Amount = 0, Paid = 0 }), Quarantined = x.Quarantined }), x => x.Id);
            Upsert(db, db.Entries, state.Entries.Select(x => new StoreEntry { InboxId = x.MessageId, OrderId = x.OrderId, AmountIrr = StoreUnits.ToIrr(x.Amount), Reference = x.Reference, Evidence = Encode(x with { Amount = 0 }), Quarantined = x.Quarantined }), x => x.InboxId);
            Upsert(db, db.Audit, state.Activity.Select((x, i) => new StoreAudit { Id = i + 1, AtUtc = x.At.ToUniversalTime(), OffsetMinutes = (int)x.At.Offset.TotalMinutes, Evidence = Encode(x) }), x => x.Id);
            Upsert(db, db.Jobs, state.PendingTelegram.Select(x => new StoreJob { InboxId = x.MessageId, Evidence = Encode(x) }), x => x.InboxId, true);
            // The order ID permanently identifies one recipient binding and destination version.
            var instructions = state.Orders.Select(x => new StoreOutbox { BusinessKey = $"order:{x.Id}", OrderId = x.Id,
                Quarantined = x.Quarantined, Status = x.Quarantined ? "held" : x.InstructionStatus });
            var notices = state.Orders.Where(x => x.Cancellation is { NoticeStatus: not "unneeded" })
                .Select(x => new StoreOutbox { BusinessKey = $"order:{x.Id}:cancel", OrderId = x.Id,
                    Quarantined = x.Quarantined, Status = x.Quarantined ? "held" : x.Cancellation!.NoticeStatus });
            var summaries = state.Entries.Select(x => new StoreOutbox { BusinessKey = $"entry:{x.MessageId}", EntryId = x.MessageId,
                Quarantined = x.Quarantined, Status = x.Quarantined ? "held" : x.Delivery });
            var dayNotices = state.DayNotices.Select(x => new StoreOutbox { BusinessKey = x.Key, Status = x.Status });
            var managerReports = state.ManagerReports.Select(x => new StoreOutbox { BusinessKey = x.Key, Status = x.Status });
            var postingEvents = PostingOutbox(state);
            Upsert(db, db.Outbox, instructions.Concat(notices).Concat(summaries).Concat(dayNotices).Concat(managerReports).Concat(postingEvents), x => x.BusinessKey);
            Upsert(db, db.Revisions, state.Revisions.Select(x => new StoreRevision { InboxId = x.InboxId, Revision = x.Revision, UpdateId = x.UpdateId, Evidence = x.Evidence }), x => (x.InboxId, x.Revision));
            if (updateId is long update && state.Bot is long bot)
            {
                var key = Id(bot); var value = Id(update);
                var row = db.Updates.SingleOrDefault(x => x.BotId == key && x.UpdateId == value);
                var envelope = state.TelegramEnvelopes.LastOrDefault(x => x.UpdateId == value);
                if (row is null) db.Updates.Add(new() { BotId = key, UpdateId = value, Envelope = envelope is null ? null : Encode(envelope) });
                else if (row.Envelope is null && envelope is not null) row.Envelope = Encode(envelope);
            }
            checkpoint.BotId = state.Bot is long b ? Id(b) : null;
            checkpoint.MediaProjection = Encode(state.MediaReferences);
            checkpoint.SecurityProjection = Encode(new SecurityProjection(state.Bindings, state.Groups, state.ReceiveRequests, state.Policies, state.Allocations,
                state.DayClosures, state.DayNotices, state.ReminderDays, state.TimingCases, state.ExtraLedger, state.PaymentClaims, state.Postings, state.NonPaymentReports, state.CustomerProfiles, state.CustomerChanges, state.Representatives, state.Discoveries, state.RepresentativeChanges,
                state.ReleaseFlags, state.ReleaseEvents, state.ShadowDecisions, state.ManagerReports,
                state.GroupMembers, state.GroupMemberEvents, state.Trades, state.TradeChanges, state.TradeReviews, state.Obligations, state.TradePostings, state.PaymentShares, state.StaffDirectory ?? [], state.ArchivedGroups ?? [], state.ObservedChats ?? [],
                state.QueueWarningSettings, state.QueueWarnings, state.CreditCeilings, state.CreditReconciliations,
                state.AllocationCriteriaSettings, state.CarryOvers, state.NextDayExecutions, state.CreditorBalances,
                state.PanelAccounts, state.PanelCredentials, state.NettingProposals));
            checkpoint.OwnerId = state.Owner is long o ? Id(o) : null;
            checkpoint.Cursor = Id(state.Offset);
            db.SaveChanges(); beforeCommit?.Invoke(); tx.Commit();
        }
        catch (Exception) { faulted = true; throw new IOException("Transactional save failed; restart and reconcile before further writes."); }
    }

    // Append-only audit row for read-path auditing: never rewrites other tables or the checkpoint.
    // The next database id must match the in-memory projection so a later full Save cannot diverge.
    internal int AppendAudit(Activity item, int expectedId)
    {
        if (faulted || session.State != ConnectionState.Open) throw new IOException("Transactional writer requires restart.");
        try
        {
            using var db = Db(); using var tx = db.Database.BeginTransaction();
            var next = (db.Audit.Max(x => (int?)x.Id) ?? 0) + 1;
            if (next != expectedId) throw new InvalidDataException("Audit identity is not aligned with the in-memory projection.");
            db.Audit.Add(new StoreAudit { Id = next, AtUtc = item.At.ToUniversalTime(), OffsetMinutes = (int)item.At.Offset.TotalMinutes, Evidence = Encode(item) });
            db.SaveChanges(); tx.Commit();
            return next;
        }
        catch (Exception) { faulted = true; throw new IOException("Audit append failed; restart and reconcile before further writes."); }
    }

    internal static IEnumerable<StoreOutbox> PostingOutbox(PilotState state, bool quarantine = false)
    {
        foreach (var operation in state.Postings.Where(operation => operation.State == "verified" && operation.Summary is not null))
        {
            var order = state.Orders.Single(item => item.Id == operation.OrderId);
            var held = quarantine || order.Quarantined || order.EvidenceChanged ||
                state.NonPaymentReports.Any(report => report.PaymentId == operation.PaymentId) ||
                state.PaymentClaims.Single(claim => claim.Id == operation.PaymentId).Invalidation is not null;
            yield return new StoreOutbox
            {
                BusinessKey = $"payment:{operation.Key}:verified", OrderId = operation.OrderId,
                Quarantined = quarantine || order.Quarantined, Status = held ? "held" : operation.Delivery?.State ?? "held"
            };
        }
    }

    // Forward recovery to a NEW directory; never replace the pre-cutover JSON.
    // Pending marker blocks startup until DB retirement is committed.
    internal void RollbackTo(PilotState state, string sourceDirectory, string destination)
    {
        if (faulted || session.State != ConnectionState.Open) throw new IOException("Reconcile the transactional writer first.");
        destination = Path.GetFullPath(destination);
        if (Directory.Exists(destination) && Directory.EnumerateFileSystemEntries(destination).Any())
            throw new PilotException("مسیر بازیابی باید یک پوشه جدید و خالی باشد.");
        Directory.CreateDirectory(destination);
        using var lease = new FileStream(Path.Combine(destination, "store.writer"), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        var pending = Path.Combine(destination, "store.rollback.pending");
        using (var file = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None)) file.Flush(true);
        foreach (var item in state.Messages.Where(x => x.File is not null).DistinctBy(x => x.File))
        {
            VerifyAttachment(sourceDirectory, item.File!, (item.StorageDigest ?? item.Digest)!);
            File.Copy(Path.Combine(sourceDirectory, item.File!), Path.Combine(destination, item.File!), false);
            VerifyAttachment(destination, item.File!, (item.StorageDigest ?? item.Digest)!);
        }
        Originals.CopyKey(sourceDirectory, destination);
        using (var file = new FileStream(Path.Combine(destination, "store.json"), FileMode.CreateNew, FileAccess.Write, FileShare.None))
        { JsonSerializer.Serialize(file, state, Json); file.Flush(true); }
        using var db = Db(); using var tx = db.Database.BeginTransaction();
        var checkpoint = db.Checkpoints.Single();
        if (checkpoint.Stage != "active" || checkpoint.Cursor != Id(state.Offset)) throw new InvalidDataException("Reconcile cursor first.");
        checkpoint.Stage = "retired"; db.SaveChanges(); tx.Commit();
        faulted = true;
        File.Delete(pending);
    }

    public void Dispose() => session.Dispose();
}
