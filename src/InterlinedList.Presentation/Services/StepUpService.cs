using InterlinedList.Api.Clients;
using InterlinedList.Core.Errors;

namespace InterlinedList.Presentation.Services;

/// <summary>
/// Runs an action that may need step-up: on <c>403 reauthentication_required</c>, asks for a
/// two-factor or recovery code, calls <c>/v1/auth/reauthenticate</c> and replays once.
/// </summary>
public sealed class StepUpService(AuthClient auth, IDialogService dialogs)
{
    public async Task<T?> RunAsync<T>(Func<Task<T>> action)
    {
        try
        {
            return await action().ConfigureAwait(false);
        }
        catch (ApiException e) when (e.Is(ErrorCodes.ReauthenticationRequired))
        {
            var code = await dialogs.PromptAsync("Confirm it's you",
                "Enter a code from your authenticator app, or a recovery code.", "123456").ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(code)) return default;
            code = code.Trim();
            var isRecovery = code.Length > 8 || code.Contains('-');
            try
            {
                await auth.ReauthenticateAsync(isRecovery ? null : code, isRecovery ? code : null).ConfigureAwait(false);
            }
            catch (ApiException re) when (re.Is(ErrorCodes.MfaNotEnabled))
            {
                await dialogs.ShowMessageAsync("Two-factor authentication needed",
                    "This change needs two-factor authentication. Turn it on in Settings → Account first.").ConfigureAwait(false);
                return default;
            }
            return await action().ConfigureAwait(false);
        }
    }

    public Task RunAsync(Func<Task> action) => RunAsync(async () => { await action().ConfigureAwait(false); return true; });
}
