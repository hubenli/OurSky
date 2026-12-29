using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using OurSky.Hosting;

namespace OurSky;

public partial class App : Application
{
    public static ServiceProvider Services { get; private set; } = null!;

    protected override void OnStartup(StartupEventArgs e)
    {
        Services = ServiceRegistration.BuildOurSkyServices();
        base.OnStartup(e);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        var services = Services;
        if (services is not null)
        {
            // 容器内有只实现 IAsyncDisposable 的单例（如 MicSession），不能在 UI 线程同步 Dispose。
            Task.Run(async () => await services.DisposeAsync().ConfigureAwait(false))
                .GetAwaiter()
                .GetResult();
        }

        base.OnExit(e);
    }
}
