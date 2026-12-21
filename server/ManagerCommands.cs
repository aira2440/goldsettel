using System.Globalization;

sealed record ManagerCommandInput(string? Text);
sealed record ManagerVoiceInput(string? ContentBase64, string? Mime);

sealed partial class Pilot
{
    private readonly bool managerCommandsEnabled;

    private bool CanUseManagerCommands(StaffAccount actor) =>
        managerCommandsEnabled && actor.Role == StaffRole.Manager &&
        managerSettings.Scopes?.GetValueOrDefault(actor.TelegramId) is { } scope &&
        (scope.Customers.Length != 0 || scope.GlobalEmergency);

    private void RequireManagerCommands(StaffAccount actor)
    {
        if (!CanUseManagerCommands(actor)) throw new ScopeDenied();
    }

    internal PolicyPreview PreviewManagerText(StaffAccount actor, ManagerCommandInput input)
    {
        RequireManagerCommands(actor);
        if (input.Text is not { Length: > 0 and <= 4096 } text) throw CommandFormatError();
        var fields = AccountFormat.Digits(text).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length == 0) throw CommandFormatError();
        var action = fields[0] switch
        {
            "توقف‌تخصیص" => PolicyAction.StopAllocation,
            "توقف‌ثبت" => PolicyAction.StopPosting,
            "انحصار" => PolicyAction.ExclusivePayer,
            "اولویت" => PolicyAction.Priority,
            "حد" => PolicyAction.Restrictions,
            "تمدید" => PolicyAction.Extension,
            "توقف‌اضطراری" => PolicyAction.EmergencyStop,
            "رفع‌توقف" => PolicyAction.EmergencyResume,
            _ => throw CommandFormatError()
        };
        if (action is PolicyAction.EmergencyStop or PolicyAction.EmergencyResume)
        {
            if (fields.Length != 1) throw CommandFormatError();
            return PreviewPolicy(actor, new(null, action, clock.GetUtcNow(), null));
        }
        var expected = action == PolicyAction.Extension || action == PolicyAction.Restrictions ? 7 :
            action is PolicyAction.Priority or PolicyAction.ExclusivePayer ? 6 : 5;
        if (fields.Length != expected ||
            !DateOnly.TryParseExact(fields[2], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var due) ||
            !DateTimeOffset.TryParseExact(fields[3], "yyyy-MM-dd'T'HH:mmzzz", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var from) ||
            !DateTimeOffset.TryParseExact(fields[4], "yyyy-MM-dd'T'HH:mmzzz", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var until))
            throw CommandFormatError();
        var scope = new PolicyScope(fields[1], due);
        var draft = new PolicyDraft(scope, action, from, until);
        switch (action)
        {
            case PolicyAction.ExclusivePayer or PolicyAction.Priority:
                draft = draft with { Payer = fields[5] };
                break;
            case PolicyAction.Restrictions:
                draft = draft with { MaximumIrr = fields[5] == "-" ? null : fields[5],
                    MinimumCreditIrr = fields[6] == "-" ? null : fields[6] };
                break;
            case PolicyAction.Extension:
                if (!int.TryParse(fields[5], NumberStyles.None, CultureInfo.InvariantCulture, out var id) ||
                    !DateOnly.TryParseExact(fields[6], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var extended))
                    throw CommandFormatError();
                draft = draft with { Scope = scope with { RequestId = id }, ExtendedDue = extended };
                break;
        }
        return PreviewPolicy(actor, draft);
    }

    internal async Task<object> ReadManagerVoice(StaffAccount actor, ManagerVoiceInput input,
        MessageReader reader, CancellationToken ct)
    {
        RequireManagerCommands(actor);
        if (input.Mime is not ("audio/ogg" or "audio/wav" or "audio/webm" or "audio/mpeg" or "audio/mp4") ||
            input.ContentBase64 is not { Length: > 0 and <= 2_800_000 })
            throw new PilotException("فرمت صوت یا اندازهٔ فایل مجاز نیست.");
        byte[] audio;
        try { audio = Convert.FromBase64String(input.ContentBase64); }
        catch (FormatException) { throw new PilotException("فایل صوتی قابل خواندن نیست."); }
        if (audio.Length is 0 or > 2_097_152) throw new PilotException("حد فایل صوتی دو مگابایت است.");
        // The transcript is evidence for manual review. This request cannot create or authorize a policy preview.
        var text = await reader.Transcribe(audio, ct);
        return new { text, state = string.IsNullOrWhiteSpace(text) ? "manual_required" : "transcribed" };
    }

    private static PilotException CommandFormatError() =>
        new("ساختار فرمان مبهم یا ناقص است. فرمان و دامنه را به‌صورت صریح وارد کنید.");
}
