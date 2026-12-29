// P2-B2 过渡：旧 v1 执行链已标 [Obsolete]，本版本保留（一个版本后随旧链删除代码与测试）。届时移除本抑制。
#pragma warning disable CS0618
namespace OurSky.Hosting;

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OurSky.Agent;
using OurSky.Annotations;
using OurSky.Automation.Authorization;
using OurSky.Automation.Execution;
using OurSky.Capture;
using OurSky.Configuration;
using OurSky.Desktop;
using OurSky.Diagnostics;
using OurSky.Sessions;
using OurSky.Speech;
using OurSky.Vision;
using OurSky.Vision.DeepSeek;

public static class ServiceRegistration
{
    public static IServiceCollection AddOurSkyCore(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<CloudServicesOptions>(configuration.GetSection(CloudServicesOptions.SectionName));
        services.AddSingleton<VisionAccess>();
        services.AddSingleton<ModelProfilesStore>();
        services.AddSingleton<ISecretStore>(sp => sp.GetRequiredService<VisionAccess>());
        services.AddSingleton<IDiagnosticSink, LoggingDiagnosticSink>();
        services.AddSingleton<ISessionResourceHub, SessionResourceHub>();
        services.AddSingleton<ISessionCoordinator, SessionCoordinator>();
        services.AddSingleton<ITurnPipeline, TurnPipeline>();
        services.AddSingleton<InMemoryAuthorizationService>();
        services.AddSingleton<IAuthorizationService>(sp => sp.GetRequiredService<InMemoryAuthorizationService>());
        services.AddSingleton<AnnotationOverlayLocator>();
        services.AddSingleton<IAnnotationOverlay>(sp => sp.GetRequiredService<AnnotationOverlayLocator>());
        services.AddSingleton<IScreenCaptureService, WgcScreenCaptureService>();
        services.AddSingleton<ImageRequestGate>();
        services.AddSingleton<ActionExecutionCounter>();
        services.AddSingleton<MousePriority>();
        services.AddSingleton<IDesktopController, DesktopController>();
        services.AddSingleton<TaskAuthorizationController>();
        services.AddSingleton<IHotkeyService, HotkeyService>();
        services.AddSingleton<PlatformCapabilityProbe>();

        // 本地 OCR 不经过 HTTP。只有 VisionAccess 启用才进入云端问答。
        services.AddHttpClient<DeepSeekVisionClient>()
            .ConfigurePrimaryHttpMessageHandler(() => new System.Net.Http.HttpClientHandler { AllowAutoRedirect = false });
        services.AddTransient<IVisionClient>(sp => sp.GetRequiredService<DeepSeekVisionClient>());
        services.AddSingleton<ConversationContext>();
        services.AddSingleton(new TimelineMemory());
        services.AddSingleton(sp => new RecentConversation(sp.GetRequiredService<ConversationContext>()));
        services.AddSingleton<IComputerPlanner, DeepSeekComputerPlanner>();
        services.AddSingleton<IComputerDriver, WindowsComputerDriver>();
        services.AddSingleton<ComputerTaskRunner>();
        services.AddSingleton<CompanionHub>();
        services.AddSingleton<AgentRuntimeService>();
        services.AddSingleton<LocalScreenReader>();
        services.AddSingleton<VisionAskOrchestrator>();

        // 保留离线插话测试入口，实际开麦由 LiveVoice 独立管理。
        services.AddSingleton<MicSession>();
        services.AddSingleton<SimulatedVoiceActivityDetector>();
        services.AddSingleton<IVoiceActivityDetector>(sp => sp.GetRequiredService<SimulatedVoiceActivityDetector>());
        services.AddSingleton<PlaybackController>();
        services.AddSingleton<SpeechInteractionCoordinator>();

        services.AddHttpClient<CloudSpeechClient>(client => client.MaxResponseContentBufferSize = 32 * 1024 * 1024)
            .ConfigurePrimaryHttpMessageHandler(() => new System.Net.Http.HttpClientHandler { AllowAutoRedirect = false });
        services.AddTransient<ISpeechRecognitionClient>(sp => sp.GetRequiredService<CloudSpeechClient>());
        services.AddTransient<ISpeechSynthesisClient>(sp => sp.GetRequiredService<CloudSpeechClient>());
        services.AddSingleton<LiveVoice>();

        return services;
    }

    public static ServiceProvider BuildOurSkyServices(IConfiguration? configuration = null)
    {
        configuration ??= new ConfigurationBuilder()
            .SetBasePath(AppContext.BaseDirectory)
            .AddJsonFile("Configuration/appsettings.example.json", optional: true)
            .AddJsonFile("appsettings.json", optional: true)
            .AddEnvironmentVariables(prefix: "OURSKY_")
            .Build();

        var services = new ServiceCollection();
        services.AddLogging(b => b.AddDebug().SetMinimumLevel(LogLevel.Debug));
        services.AddSingleton(configuration);
        services.AddOurSkyCore(configuration);
        return services.BuildServiceProvider();
    }
}
