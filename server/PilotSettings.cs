using System.Text.Json;
using System.Text.RegularExpressions;

internal sealed record PilotSettings
{
    public OperationsSettings Operations { get; init; } = new();
    internal string? OwnerBootstrapCode { get; init; }
    public bool DossierExportsEnabled { get; init; }
    public bool ManagerCommandsEnabled { get; init; } = true;
    public bool AppSimulationEnabled { get; init; }
    public AppAccount[] AppAccounts { get; init; } = [];
    public StaffAccount[] Staff { get; init; } = [];
    public string? StoreConnection { get; init; }
    public bool ActivateStagedStore { get; init; }
    public string DataPath { get; init; } = "pilot-data";
    public PanelSettings Panel { get; init; } = new();
    public TelegramSettings Telegram { get; init; } = new();
    public OllamaSettings Ollama { get; init; } = new();
    public bool InstructionDispatchEnabled { get; init; }
    public bool AllocationEnabled { get; init; }
    public string[] AllocationCustomers { get; init; } = [];
    public bool ReceiveApprovalsEnabled { get; init; }
    public Dictionary<string, string> ReceiveBanks { get; init; } = new(StringComparer.Ordinal);
    public ManagerPolicySettings ManagerPolicy { get; init; } = new();
    public SettlementDaySettings SettlementDays { get; init; } = new();
    public ManagerReportSettings ManagerReports { get; init; } = new();
    public long[] SummaryRecipients { get; init; } = [];
    public bool MockPostingEnabled { get; init; }
    public PaymentMatchingSettings PaymentMatching { get; init; } = new();
    public ReviewPolicy ReviewQueue { get; init; } = new();
    public OcrSettings Ocr { get; init; } = new();

    internal static PilotSettings Load(string appDirectory)
    {
        var configuredFile = Environment.GetEnvironmentVariable("GOLDSETTLE_CONFIG");
        var explicitFile = !string.IsNullOrWhiteSpace(configuredFile);
        var path = Path.GetFullPath(explicitFile ? configuredFile!
            : Path.Combine(appDirectory, "..", "goldsettle.local.json"));
        var publicDirectory = Path.Combine(appDirectory, "wwwroot");
        if (IsInside(path, publicDirectory))
            throw new PilotException("فایل تنظیمات را بیرون از wwwroot قرار دهید.");

        PilotSettings settings;
        if (File.Exists(path))
        {
            try
            {
                settings = JsonSerializer.Deserialize<PilotSettings>(File.ReadAllText(path),
                    new JsonSerializerOptions(JsonSerializerDefaults.Web)
                    {
                        ReadCommentHandling = JsonCommentHandling.Skip,
                        AllowTrailingCommas = true,
                        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow
                    }) ?? throw new PilotException("فایل تنظیمات باید یک شیء JSON داشته باشد.");
            }
            catch (JsonException)
            {
                throw new PilotException("فایل تنظیمات JSON معتبر نیست یا نام و نوع یکی از گزینه‌ها اشتباه است.");
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                throw new PilotException("خواندن فایل تنظیمات محلی ممکن نشد.");
            }
        }
        else if (explicitFile)
        {
            throw new PilotException("فایل تنظیمات محلی پیدا نشد.");
        }
        else
        {
            // The installed launcher always sets a config path. These values also
            // allow an existing command-line or development launch to keep working.
            var portValue = Environment.GetEnvironmentVariable("GOLDSETTLE_OLLAMA_PORT");
            var port = string.IsNullOrWhiteSpace(portValue) ? 11434 :
                int.TryParse(portValue, out var value) ? value : 0;
            settings = new()
            {
                DataPath = Environment.GetEnvironmentVariable("GOLDSETTLE_DATA") ?? "pilot-data",
                Telegram = new() { Token = Environment.GetEnvironmentVariable("GOLDSETTLE_BOT_TOKEN") },
                Ollama = new() { Model = Environment.GetEnvironmentVariable("GOLDSETTLE_OLLAMA_MODEL"), Port = port },
                Ocr = new() { TesseractPath = Environment.GetEnvironmentVariable("GOLDSETTLE_TESSERACT") }
            };
        }

        if (settings.Panel is null || settings.Telegram is null || settings.Ollama is null || settings.Ocr is null)
            throw new PilotException("بخش‌های panel، telegram، ollama و ocr باید شیء JSON باشند.");
        if (settings.Panel.Port is < 1 or > 65535 || settings.Ollama.Port is < 1 or > 65535)
            throw new PilotException("پورت پنل و Ollama باید بین ۱ تا ۶۵۵۳۵ باشد.");
        if (settings.Panel.Port == settings.Ollama.Port && !string.IsNullOrWhiteSpace(settings.Ollama.Model))
            throw new PilotException("پورت پنل و Ollama باید متفاوت باشند.");
        if (settings.Telegram.TimeoutSeconds is < 25 or > 600 ||
            settings.Ollama.TimeoutSeconds is < 1 or > 600 || settings.Ocr.TimeoutSeconds is < 1 or > 600)
            throw new PilotException("زمان انتظار Telegram باید ۲۵ تا ۶۰۰، و Ollama و OCR باید ۱ تا ۶۰۰ ثانیه باشد.");

        if (settings.Operations is null || settings.Operations.MediaAccessDays is <= 0 or > 3650)
            throw new PilotException("تنظیمات عملیاتی یا دوره دسترسی به مدرک معتبر نیست.");
        if (settings.Operations.Managed)
            settings = ApplyCredentials(settings, publicDirectory);
        settings.ValidateStaff();
        if (settings.ReceiveBanks is null || settings.ReceiveBanks.Any(pair =>
            !Regex.IsMatch(pair.Key, @"\A(?:iban:[0-9]{3}|card:[0-9]{6})\z") || string.IsNullOrWhiteSpace(pair.Value)))
            throw new PilotException("نگاشت بانک باید نام بانک و پیشوند معتبر شبا یا کارت داشته باشد.");
        var dataPath = Path.GetFullPath(string.IsNullOrWhiteSpace(settings.DataPath)
            ? "pilot-data" : settings.DataPath, appDirectory);
        if (IsInside(dataPath, publicDirectory))
            throw new PilotException("پوشه داده را بیرون از wwwroot قرار دهید.");
        var token = settings.Telegram.Token?.Trim();
        if (!string.IsNullOrEmpty(token) && !Regex.IsMatch(token, "^[0-9]{5,}:[a-zA-Z0-9_-]{20,}$"))
            throw new PilotException("قالب توکن در تنظیمات Telegram معتبر نیست. برای حالت آفلاین مقدار آن را خالی بگذارید.");

        return settings with
        {
            DataPath = dataPath,
            Telegram = settings.Telegram with { Token = token },
            Ollama = settings.Ollama with { Model = settings.Ollama.Model?.Trim() },
            Ocr = settings.Ocr with { TesseractPath = string.IsNullOrWhiteSpace(settings.Ocr.TesseractPath) ? null : settings.Ocr.TesseractPath.Trim() }
        };
    }

    private static PilotSettings ApplyCredentials(PilotSettings settings, string publicDirectory)
    {
        if (settings.Operations.MediaAccessDays is null ||
            !Uri.TryCreate(settings.Operations.PanelOrigin, UriKind.Absolute, out var panelOrigin) ||
            panelOrigin.Scheme != "https" || panelOrigin.GetLeftPart(UriPartial.Authority) != settings.Operations.PanelOrigin ||
            !string.IsNullOrEmpty(panelOrigin.UserInfo) || settings.StoreConnection is not null || settings.Telegram.Token is not null ||
            settings.Staff is null || settings.Staff.Length != 0 || settings.AppAccounts is null || settings.AppAccounts.Length != 0 ||
            Environment.GetEnvironmentVariable("CREDENTIALS_DIRECTORY") is not { Length: > 0 } directory ||
            !Path.IsPathFullyQualified(directory) || IsInside(directory, publicDirectory))
            throw new PilotException("استقرار مدیریت‌شده به نشانی HTTPS، زمان انقضا و مخزن خصوصی اعتبارنامه نیاز دارد.");
        try
        {
            string? Read(string name)
            {
                var file = new FileInfo(Path.Combine(directory, name));
                if (!file.Exists) return null;
                if (file.LinkTarget is not null || file.Length > 1024 * 1024) throw new InvalidDataException();
                return File.ReadAllText(file.FullName).Trim();
            }
            var connection = Read("store-connection") ?? throw new InvalidDataException();
            var database = new Npgsql.NpgsqlConnectionStringBuilder(connection);
            if (string.IsNullOrWhiteSpace(database.Host) || string.IsNullOrWhiteSpace(database.Database) ||
                database.SslMode != Npgsql.SslMode.VerifyFull || database.IncludeErrorDetail || database.LogParameters)
                throw new InvalidDataException();
            var staff = JsonSerializer.Deserialize<StaffAccount[]>(Read("staff") ?? "[]", JsonSerializerOptions.Web)
                ?? throw new InvalidDataException();
            if (staff.Length == 0) throw new InvalidDataException();
            var accounts = JsonSerializer.Deserialize<AppAccount[]>(Read("app-accounts") ?? "[]", JsonSerializerOptions.Web)
                ?? throw new InvalidDataException();
            var bootstrap = Read("owner-bootstrap");
            if (bootstrap is not null && !Regex.IsMatch(bootstrap, @"\A[0-9A-Fa-f]{24}\z"))
                throw new InvalidDataException();
            return settings with
            {
                StoreConnection = connection, Staff = staff, AppAccounts = accounts,
                Telegram = settings.Telegram with { Token = Read("telegram-token") },
                OwnerBootstrapCode = bootstrap
            };
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException or ArgumentException or JsonException)
        { throw new PilotException("خواندن اعتبارنامه‌های استقرار ممکن نشد یا پارامترهای امن پایگاه معتبر نیست."); }
    }

    internal void ValidateStaff()
    {
        if (Staff is null || Staff.Any(account => account is null || account.TelegramId <= 0 ||
            !Enum.IsDefined(account.Role) || account.TokenSha256 is null ||
            !Regex.IsMatch(account.TokenSha256, "^[0-9a-fA-F]{64}$")) ||
            Staff.Select(account => account.TokenSha256).Distinct(StringComparer.OrdinalIgnoreCase).Count() != Staff.Length ||
            Staff.Select(account => account.TelegramId).Distinct().Count() != Staff.Length ||
            Staff.Count(account => account.Role == StaffRole.Owner) > 1)
            throw new PilotException("پیکربندی هویت کارکنان معتبر نیست.");
        if (AppAccounts is null || AppSimulationEnabled && (!string.IsNullOrWhiteSpace(Telegram.Token) || !MockPostingEnabled) ||
            AppAccounts.Any(a => a is null || a.CustomerId == Guid.Empty || a.Version <= 0 ||
                !AppAccount.IsChannel(a.ChannelId) || string.IsNullOrWhiteSpace(a.KimiaCode) || a.KimiaCode.Length > 128 ||
                a.KimiaCode != a.KimiaCode.Trim() || a.TokenSha256 is null ||
                !Regex.IsMatch(a.TokenSha256, @"\A[0-9a-fA-F]{64}\z") ||
                a.ReviewOperators?.Any(id => !Staff.Any(s => s.TelegramId == id && s.Role == StaffRole.Operator)) == true) ||
            AppAccounts.Select(a => a.ChannelId).Distinct().Count() != AppAccounts.Length ||
            AppAccounts.Select(a => a.CustomerId).Distinct().Count() != AppAccounts.Length ||
            AppAccounts.Select(a => a.KimiaCode).Distinct(StringComparer.Ordinal).Count() != AppAccounts.Length ||
            AppAccounts.Select(a => a.TokenSha256).Concat(Staff.Select(a => a.TokenSha256))
                .Distinct(StringComparer.OrdinalIgnoreCase).Count() != AppAccounts.Length + Staff.Length ||
            (SummaryRecipients ?? []).Any(AppAccount.IsChannel))
            throw new PilotException("آداپتور آزمایشی اپ، هویت‌ها یا مجوزهای تحویل نامعتبرند.");
        if (SettlementDays is null || SettlementDays.ReminderAt >= TehranClock.Cutoff ||
            SettlementDays.AutomaticCloseDays?.Contains(default) == true)
            throw new PilotException("زمان یادآوری باید پیش از ۱۸ تهران باشد و روزهای بستن باید تاریخ معتبر صریح داشته باشند.");
        if (ReviewQueue is null || ReviewQueue.Enabled && (ReviewQueue.LeaseSeconds <= 0 ||
            ReviewQueue.Capacity is null || ReviewQueue.Capacity.Count == 0 ||
            ReviewQueue.Capacity.Any(limit => limit.Value <= 0 ||
                !Staff.Any(account => account.TelegramId == limit.Key && account.Role is StaffRole.Owner or StaffRole.Operator))))
            throw new PilotException("مدت واگذاری و ظرفیت کارکنان صف بررسی را در تنظیمات خصوصی وارد کنید.");
        if (AllocationCustomers is null || AllocationCustomers.Any(customer => string.IsNullOrWhiteSpace(customer) ||
            customer != customer.Trim() || customer.Length > 128) ||
            AllocationCustomers.Distinct(StringComparer.Ordinal).Count() != AllocationCustomers.Length)
            throw new PilotException("کدهای مشتریان تخصیص در تنظیمات خصوصی معتبر نیستند.");
        if (ManagerReports is null || (ManagerReports.Recipients ?? []).Any(id =>
                (ManagerReports.Recipients ?? []).Count(value => value == id) != 1 || AppAccount.IsChannel(id) ||
                !Staff.Any(account => account.TelegramId == id && account.Role is StaffRole.Owner or StaffRole.Manager)))
            throw new PilotException("گیرندگان گزارش روزانهٔ مدیر باید کارکنان مجاز مالک یا مدیر بدون تکرار باشند.");
        if (ManagerPolicy is null || ManagerPolicy.PreviewSeconds is <= 0 ||
            ManagerPolicy.SnapshotMaxAgeSeconds is <= 0 ||
            ManagerPolicy.SnapshotTimeoutSeconds is <= 0 or > 4_294_967 || // Maximum bounded .NET timer interval, in seconds.
            ManagerPolicy.Scopes?.Any(scope => !Staff.Any(account => account.TelegramId == scope.Key && account.Role == StaffRole.Manager) ||
                scope.Value is null || scope.Value.Customers is null || scope.Value.Customers.Any(string.IsNullOrWhiteSpace) ||
                scope.Value.Customers.Distinct(StringComparer.Ordinal).Count() != scope.Value.Customers.Length) == true)
            throw new PilotException("مدت‌ها یا دامنهٔ سیاست مدیر در تنظیمات خصوصی معتبر نیستند.");

    }

    private static bool IsInside(string path, string directory)
    {
        var relative = Path.GetRelativePath(directory, path);
        return relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar)
            && !Path.IsPathRooted(relative);
    }
}

internal sealed record PanelSettings(int Port = 5182);
internal sealed record TelegramSettings(string? Token = null, int TimeoutSeconds = 35);
internal sealed record OllamaSettings(string? Model = null, int Port = 11434, int TimeoutSeconds = 120, bool ProposalFilling = true);
internal sealed record OcrSettings(string? TesseractPath = null, int TimeoutSeconds = 20, bool ReceiptReaderEnabled = true);

internal sealed record OperationsSettings(bool Managed = false, string? PanelOrigin = null, int? MediaAccessDays = null);
