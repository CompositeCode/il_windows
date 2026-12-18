using InterlinedList.Api;
using InterlinedList.Api.Auth;
using InterlinedList.Api.Clients;
using InterlinedList.Api.Http;
using InterlinedList.Core.Abstractions;
using InterlinedList.Presentation.Auth;
using InterlinedList.Presentation.Services;
using InterlinedList.Presentation.Shell;
using InterlinedList.Realtime;
using Microsoft.Extensions.DependencyInjection;

namespace InterlinedList.Presentation;

public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registers the API, realtime, session and every feature's view models. Platform services
    /// (<see cref="IDispatcher"/>, <see cref="IDialogService"/>, <see cref="ILauncher"/>,
    /// <see cref="INotifier"/>, <see cref="IClipboard"/>, <see cref="IFilePicker"/>,
    /// <see cref="INavigationService"/>, <see cref="ISecureStore"/>) are registered by the host.
    /// </summary>
    public static IServiceCollection AddInterlinedList(this IServiceCollection services, ApiOptions options,
        Func<IServiceProvider, HttpMessageHandler>? primaryHandler = null,
        Func<IServiceProvider, Func<IWebSocketTransport>>? transportFactory = null)
    {
        services.AddSingleton(options);
        services.AddSingleton<SessionStore>();
        var http = services.AddHttpClient<ApiClient>((sp, client) =>
        {
            client.BaseAddress = options.BaseUrl;
            client.Timeout = options.Timeout;
        });
        if (primaryHandler is not null) http.ConfigurePrimaryHttpMessageHandler(primaryHandler);
        var uploads = services.AddHttpClient("uploads");
        if (primaryHandler is not null) uploads.ConfigurePrimaryHttpMessageHandler(primaryHandler);
        // One ApiClient for the whole app, so refreshes are serialised per device.
        services.AddSingleton(sp => sp.GetRequiredService<IHttpClientFactory>().CreateClient(nameof(ApiClient)) is var c
            ? new ApiClient(c, sp.GetRequiredService<SessionStore>(), options,
                sp.GetService<Microsoft.Extensions.Logging.ILogger<ApiClient>>())
            : null!);

        services.AddSingleton<AuthClient>();
        services.AddSingleton<AccountClient>();
        services.AddSingleton<MediaClient>();
        services.AddSingleton<JobsClient>();

        services.AddSingleton<Func<RealtimeClient>>(sp => () =>
        {
            var account = sp.GetRequiredService<AccountClient>();
            return new RealtimeClient(
                (channels, ct) => account.GetRealtimeTicketAsync(channels, ct),
                transportFactory?.Invoke(sp),
                sp.GetService<TimeProvider>());
        });

        services.AddSingleton<AppSession>();
        services.AddSingleton<Badges>();
        services.AddSingleton<StepUpService>();
        services.AddSingleton<MediaUploader>();
        services.AddSingleton<LinkNavigator>();
        services.AddSingleton<ShellViewModel>();
        services.AddTransient<SignInViewModel>();

        Features.Register(services);
        return services;
    }
}
