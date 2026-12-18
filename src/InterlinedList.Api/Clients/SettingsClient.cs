using System.Text.Json;
using InterlinedList.Api.Http;
using InterlinedList.Core.Errors;
using InterlinedList.Core.Models;

namespace InterlinedList.Api.Clients;

/// <summary>
/// Settings → Profile/Account/Subscription/Notifications endpoints (spec §10.1–§10.5). The account
/// endpoints are proxied to SubstratalApps and may answer <c>401 platform_session_required</c>.
/// </summary>
public sealed class SettingsClient(ApiClient api, MediaClient media)
{
    /// <summary>Largest avatar SubstratalApps accepts (2 MB).</summary>
    public const long AvatarMaxBytes = 2_097_152;

    public static readonly IReadOnlyList<string> AvatarContentTypes = ["image/png", "image/jpeg", "image/webp"];

    // ── Email ──

    public Task<EmailState> GetEmailAsync(CancellationToken ct = default) =>
        api.GetAsync<EmailState>("/v1/me/email", null, ct);

    /// <summary>The new address becomes <c>pending_email</c> until the link sent to it is clicked.</summary>
    public Task<EmailState> ChangeEmailAsync(string email, CancellationToken ct = default) =>
        api.PostAsync<EmailState>("/v1/me/email", new { email = email.Trim() }, null, ct);

    // ── Password ──

    /// <summary>Changes the password (12–128). The account's other SubstratalApps sessions are signed out.</summary>
    public Task ChangePasswordAsync(string currentPassword, string newPassword, CancellationToken ct = default) =>
        api.PostAsync<JsonElement>("/v1/me/password", new { current_password = currentPassword, new_password = newPassword }, null, ct);

    // ── Avatar (SubstratalApps flow: start → presigned POST → complete) ──

    public Task<AvatarUpload> StartAvatarUploadAsync(string contentType, long length, CancellationToken ct = default) =>
        api.PostAsync<AvatarUpload>("/v1/me/avatar/uploads", new { content_type = contentType, content_length = length }, null, ct);

    public Task<PlatformProfile> CompleteAvatarUploadAsync(string uploadId, CancellationToken ct = default) =>
        api.PostAsync<PlatformProfile>($"/v1/me/avatar/uploads/{Uri.EscapeDataString(uploadId)}/complete", new { }, null, ct);

    public Task RemoveAvatarAsync(CancellationToken ct = default) => api.DeleteAsync("/v1/me/avatar", null, ct);

    /// <summary>The whole avatar flow for a PNG, JPEG or WebP of at most 2 MB.</summary>
    public async Task<PlatformProfile> UploadAvatarAsync(Stream content, string fileName, string contentType, long length,
        IProgress<double>? progress = null, CancellationToken ct = default)
    {
        if (!AvatarContentTypes.Contains(contentType, StringComparer.OrdinalIgnoreCase))
            throw new ApiException(System.Net.HttpStatusCode.UnprocessableEntity, ErrorCodes.ValidationFailed, "Use a PNG, JPEG or WebP image.");
        if (length <= 0 || length > AvatarMaxBytes)
            throw new ApiException(System.Net.HttpStatusCode.UnprocessableEntity, ErrorCodes.ValidationFailed, "Avatars can be at most 2 MB.");
        var upload = await StartAvatarUploadAsync(contentType, length, ct).ConfigureAwait(false);
        var presigned = new MediaUpload
        {
            MediaId = upload.Id ?? "",
            Upload = new MediaUploadUpload { Url = upload.Url ?? "", Fields = upload.Fields ?? new Dictionary<string, string>() },
            ExpiresAt = upload.ExpiresAt ?? "",
        };
        await media.UploadToPresignedAsync(presigned, content, fileName, contentType, progress, ct).ConfigureAwait(false);
        return await CompleteAvatarUploadAsync(upload.Id ?? "", ct).ConfigureAwait(false);
    }

    // ── Header (IL media flow with purpose header, then PATCH /v1/me/profile header_media_id) ──

    public Task<MediaUpload> StartHeaderUploadAsync(string contentType, long bytes, CancellationToken ct = default) =>
        api.PostAsync<MediaUpload>("/v1/me/header/uploads", new { content_type = contentType, bytes }, null, ct);

    /// <summary>Uploads a header image, waits for processing, and attaches it to the profile.</summary>
    public async Task<Me> UploadHeaderAsync(Stream content, string fileName, string contentType, long length,
        IProgress<double>? progress = null, CancellationToken ct = default)
    {
        var upload = await StartHeaderUploadAsync(contentType, length, ct).ConfigureAwait(false);
        await media.UploadToPresignedAsync(upload, content, fileName, contentType, progress, ct).ConfigureAwait(false);
        var ready = await media.WaitUntilReadyAsync(upload.MediaId, TimeSpan.FromMinutes(2), ct).ConfigureAwait(false);
        if (ready.Status is "failed" or "quarantined")
            throw new ApiException(System.Net.HttpStatusCode.UnprocessableEntity, "invalid_image", "That image couldn't be used as a header.");
        return await SetHeaderAsync(upload.MediaId, ct).ConfigureAwait(false);
    }

    /// <summary>Attaches a ready header image, or removes the header with null.</summary>
    public Task<Me> SetHeaderAsync(string? mediaId, CancellationToken ct = default) =>
        api.PatchAsync<Me>("/v1/me/profile", new Dictionary<string, object?> { ["header_media_id"] = mediaId }, null, ct);

    // ── Sessions ──

    public Task<SessionList> GetSessionsAsync(CancellationToken ct = default) =>
        api.GetAsync<SessionList>("/v1/me/sessions", null, ct);

    public Task RevokeSessionAsync(string sessionId, CancellationToken ct = default) =>
        api.DeleteAsync($"/v1/me/sessions/{Uri.EscapeDataString(sessionId)}", null, ct);

    public Task<RevokedCount> RevokeAllSessionsAsync(bool keepCurrent = true, CancellationToken ct = default) =>
        api.PostAsync<RevokedCount>("/v1/me/sessions/revoke-all", new { keep_current = keepCurrent }, null, ct);

    // ── Two-factor (TOTP) ──

    /// <summary>Starts enrollment: show <c>otpauth_uri</c> as a QR code and <c>secret</c> for manual entry.</summary>
    public Task<TotpEnrollment> StartTotpAsync(CancellationToken ct = default) =>
        api.PostAsync<TotpEnrollment>("/v1/me/mfa/totp", new { }, null, ct);

    /// <summary>Turns TOTP on. <c>recovery_codes</c> are returned only once.</summary>
    public Task<TotpConfirmed> ConfirmTotpAsync(string code, CancellationToken ct = default) =>
        api.PostAsync<TotpConfirmed>("/v1/me/mfa/totp/confirm", new { code = code.Trim() }, null, ct);

    /// <summary>Turns TOTP off with exactly one of a current code or a recovery code.</summary>
    public Task DisableTotpAsync(string? code, string? recoveryCode, CancellationToken ct = default) =>
        api.PostAsync<JsonElement>("/v1/me/mfa/totp/disable", new
        {
            code = string.IsNullOrWhiteSpace(code) ? null : code.Trim(),
            recovery_code = string.IsNullOrWhiteSpace(recoveryCode) ? null : recoveryCode.Trim(),
        }, null, ct);

    // ── Subscription ──

    public Task<UserSubscription> GetSubscriptionAsync(CancellationToken ct = default) =>
        api.GetAsync<UserSubscription>("/v1/me/subscription", null, ct);

    /// <summary>A SubstratalApps billing portal session; open <c>url</c> in the browser.</summary>
    public Task<RedirectSession> CreateBillingPortalAsync(string returnUrl, CancellationToken ct = default) =>
        api.PostAsync<RedirectSession>("/v1/me/subscription/portal", new { return_url = returnUrl }, null, ct);

    // ── Deletion (always needs step-up: 403 reauthentication_required) ──

    /// <summary>Schedules deletion: hidden at once, deleted for good at <c>scheduled_for</c> (7 days).</summary>
    public Task<ErasureRequest> RequestDeletionAsync(string? reason = null, CancellationToken ct = default) =>
        api.PostAsync<ErasureRequest>("/v1/me/deletion", new { reason }, null, ct);

    public Task CancelDeletionAsync(CancellationToken ct = default) => api.DeleteAsync("/v1/me/deletion", null, ct);

    // ── Push devices (Windows has no provider yet, gaps.md G14; read-only) ──

    public Task<JsonElement> GetDevicesAsync(CancellationToken ct = default) =>
        api.GetAsync<JsonElement>("/v1/me/devices", null, ct);

    // ── Notification preferences ──

    /// <summary>The whole matrix, every category with defaults filled in, keyed by <c>NotificationCategory</c>.</summary>
    public async Task<Dictionary<string, AppSettingsNotificationMatrixValue>> GetNotificationPreferencesAsync(CancellationToken ct = default)
    {
        var prefs = await api.GetAsync<NotificationMatrixEnvelope>("/v1/me/notification-preferences", null, ct).ConfigureAwait(false);
        return prefs.Matrix;
    }

    /// <summary>Replaces the whole matrix: categories left out go back to their defaults, so send every row.</summary>
    public async Task<Dictionary<string, AppSettingsNotificationMatrixValue>> PutNotificationPreferencesAsync(
        IReadOnlyDictionary<string, AppSettingsNotificationMatrixValue> matrix, CancellationToken ct = default)
    {
        var body = new NotificationMatrixEnvelope { Matrix = matrix.ToDictionary(kv => kv.Key, kv => kv.Value) };
        var prefs = await api.PutAsync<NotificationMatrixEnvelope>("/v1/me/notification-preferences", body, null, ct).ConfigureAwait(false);
        return prefs.Matrix;
    }

    /// <summary><c>{matrix: {category: {in_app, push, email}}}</c> with open-ended categories.</summary>
    public sealed class NotificationMatrixEnvelope
    {
        [System.Text.Json.Serialization.JsonPropertyName("matrix")]
        public Dictionary<string, AppSettingsNotificationMatrixValue> Matrix { get; set; } = new();
    }
}
