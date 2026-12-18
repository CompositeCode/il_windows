using InterlinedList.App.Views.Social;
using InterlinedList.Presentation.Services;
using InterlinedList.Presentation.Social;
using Microsoft.Extensions.DependencyInjection;

namespace InterlinedList.App.Services;

/// <summary>Shows the shared Share dialog for lists, documents and folders (spec §11).</summary>
public sealed class ShareDialogService(IServiceProvider services) : IShareDialogService
{
    public async Task ShowAsync(ShareTarget target)
    {
        var vm = services.GetRequiredService<ShareViewModel>();
        await vm.LoadAsync(target);
        var dialog = new ShareDialog(vm);
        await ((DialogService)services.GetRequiredService<InterlinedList.Presentation.Services.IDialogService>()).ShowAsync(dialog);
    }
}
