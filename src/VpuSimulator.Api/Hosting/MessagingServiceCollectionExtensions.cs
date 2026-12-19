using VpuSimulator.Application.Commands;
using VpuSimulator.Application.Configuration;
using VpuSimulator.Application.Events;
using VpuSimulator.Application.Frames;
using VpuSimulator.Application.Identity;
using VpuSimulator.Application.Interfaces;
using VpuSimulator.Application.Interfaces.Frames;
using VpuSimulator.Application.Interfaces.Messaging;
using VpuSimulator.Application.Interfaces.Metrics;
using VpuSimulator.Application.Interfaces.Simulation;
using VpuSimulator.Application.Logging;
using VpuSimulator.Application.Options;
using VpuSimulator.Application.Scenario;
using VpuSimulator.Application.Scheduling;
using VpuSimulator.Application.State;
using VpuSimulator.Application.Upload;
using VpuSimulator.Domain.Enums;
using VpuSimulator.Domain.FollowUp;
using VpuSimulator.Infrastructure.Frames;
using VpuSimulator.Infrastructure.Messaging;
using VpuSimulator.Infrastructure.Persistence;
using VpuSimulator.Infrastructure.Rules;
using VpuSimulator.Infrastructure.Storage;
using VpuSimulator.Rules;
using VpuSimulator.Rules.FollowUp;

namespace VpuSimulator.Api.Hosting;

public static class MessagingServiceCollectionExtensions
{
    // Đăng ký toàn bộ phần heartbeat/identity. Gọi 1 dòng trong Program.cs: builder.Services.AddVpuMessaging(builder.Configuration)
    public static IServiceCollection AddVpuMessaging(this IServiceCollection services, IConfiguration configuration, bool dryRun = false)
    {
        var options = configuration.GetStrict<MessagingOptions>("Messaging");
        // Scheduler / mô phỏng: gộp, kiểm tra, dừng ngay nếu sai (FR-CFG-2)
        var schedulerOptions = configuration.GetStrict<SchedulerOptions>("Scheduler");
        var simulationOptions = configuration.GetStrict<SimulationOptions>("Simulation");
        var profileOptions = configuration.GetStrict<Dictionary<string, ProfileOptions>>("Profiles");
        if (!SimulationSettings.TryResolve(schedulerOptions, simulationOptions, profileOptions, out var settings,
                out var settingsErrors))
        {
            throw new InvalidOperationException(
                "Cấu hình scheduler không hợp lệ:" + Environment.NewLine +
                string.Join(Environment.NewLine, settingsErrors));
        }

        if (!SimulationTuning.TryResolve(simulationOptions, out var tuning, out var tuningErrors))
        {
            throw new InvalidOperationException(
                "Cấu hình Simulation không hợp lệ:" + Environment.NewLine +
                string.Join(Environment.NewLine, tuningErrors));
        }

        services.AddSingleton(settings);
        services.AddSingleton(tuning);
        
        services.AddSingleton<ISimulatorMetrics, PrometheusSimulatorMetrics>();
        services.AddSingleton(sp => new ProfileCatalog(sp.GetRequiredService<SimulationSettings>()));
        services.AddSingleton(sp => new ProfileService(
            sp.GetRequiredService<ProfileCatalog>(),
            sp.GetRequiredService<IUnitRegistry>(),
            sp.GetRequiredService<LimitsSettings>()));
        
        var badProfiles = options.Identities
            .Where(i => !string.IsNullOrWhiteSpace(i.Profile) && !settings.Profiles.ContainsKey(i.Profile!))
            .Select(i => $"Messaging:Identities[{i.AppId}]:Profile = '{i.Profile}': profile không tồn tại. " +
                         $"Hiện có: {string.Join(", ", settings.Profiles.Keys)}.")
            .ToList();
        if (badProfiles.Count > 0)
        {
            throw new InvalidOperationException(
                "Cấu hình identity không hợp lệ:" + Environment.NewLine +
                string.Join(Environment.NewLine, badProfiles));
        }

        services.AddSingleton(options);

        // Frame (FR-FRM): chọn provider theo Frames:Provider, dừng ngay nếu cấu hình sai (FR-FRM-6)
        var framesOptions = configuration.GetStrict<FramesOptions>("Frames");
        if (!FramesSettings.TryResolve(framesOptions, out var framesSettings, out var framesErrors))
        {
            throw new InvalidOperationException(
                "Cấu hình Frames không hợp lệ:" + Environment.NewLine + string.Join(Environment.NewLine, framesErrors));
        }

        services.AddSingleton(framesSettings);
        services.AddSingleton(sp => new SwitchableFrameProvider(FrameProviderFactory.Create(
            framesSettings, sp.GetRequiredService<ILoggerFactory>().CreateLogger("VpuSimulator.Frames"))));
        services.AddSingleton<IFrameProvider>(sp => sp.GetRequiredService<SwitchableFrameProvider>());
        services.AddSingleton(sp => new FrameModeService(
            sp.GetRequiredService<SwitchableFrameProvider>(),
            framesSettings,
            sp.GetRequiredService<IObjectStorageBootstrap>(),
            sp.GetRequiredService<ILoggerFactory>().CreateLogger("VpuSimulator.Frames")));

        var storeOptions = configuration.GetStrict<ObjectStoreOptions>("ObjectStore");
        if (!ObjectStoreSettings.TryResolve(storeOptions, out var storeSettings, out var storeErrors))
        {
            throw new InvalidOperationException(
                "Cấu hình ObjectStore không hợp lệ:" + Environment.NewLine + string.Join(Environment.NewLine, storeErrors));
        }

        var uploadOptions = configuration.GetStrict<UploadOptions>("Upload");
        if (!UploadSettings.TryResolve(uploadOptions, out var uploadSettings, out var uploadErrors))
        {
            throw new InvalidOperationException(
                "Cấu hình Upload không hợp lệ:" + Environment.NewLine + string.Join(Environment.NewLine, uploadErrors));
        }

        var limitsOptions = configuration.GetStrict<LimitsOptions>("Limits");
        if (!LimitsSettings.TryResolve(limitsOptions, out var limitsSettings, out var limitsErrors))
        {
            throw new InvalidOperationException(
                "Cấu hình Limits không hợp lệ:" + Environment.NewLine + string.Join(Environment.NewLine, limitsErrors));
        }

        services.AddSingleton(limitsSettings);

        services.AddSingleton(storeSettings);
        services.AddSingleton(uploadSettings);
        services.AddSingleton(sp => new S3ObjectStorage(
            storeSettings, sp.GetRequiredService<ILoggerFactory>().CreateLogger("VpuSimulator.ObjectStore")));
        services.AddSingleton<IObjectStorage>(sp => sp.GetRequiredService<S3ObjectStorage>());
        services.AddSingleton<IObjectStorageBootstrap>(sp => sp.GetRequiredService<S3ObjectStorage>());
        services.AddSingleton<IUploadQueue>(sp =>
        {
            var logger = sp.GetRequiredService<ILoggerFactory>().CreateLogger("VpuSimulator.Upload");
            IUploadJobStore? jobStore = uploadSettings.Durable
                ? new FileUploadJobStore(
                    uploadSettings.StatePath ?? throw new InvalidOperationException("Upload:StatePath bắt buộc khi Upload:Durable = true."),
                    logger)
                : null;

            var queue = new UploadQueue(
                sp.GetRequiredService<IObjectStorage>(),
                uploadSettings,
                sp.GetRequiredService<ISimulatorMetrics>(),
                sp.GetRequiredService<TimeProvider>(),
                logger,
                store: jobStore);
            queue.Restore();
            return queue;
        });

        services.AddSingleton(TimeProvider.System);

        services.AddSingleton(new AppClock(TimeProvider.System.GetUtcNow())); // truyền instance: tạo ngay lúc khởi động

        if (dryRun)
        {
            services.AddSingleton<IMessageBrokerFactory>(sp => new DryRunBrokerFactory(
                options.Brokers.Keys,
                sp.GetRequiredService<ILoggerFactory>(),
                sp.GetService<RuntimeLogSettings>(),
                sp.GetRequiredService<ISimulatorMetrics>()));
        }
        else
        {
            services.AddSingleton<IMessageBrokerFactory>(sp => new RabbitMqBrokerFactory(
                options.Brokers,
                sp.GetRequiredService<TimeProvider>(),
                sp.GetRequiredService<ILoggerFactory>(),
                sp.GetService<RuntimeLogSettings>(),
                sp.GetRequiredService<ISimulatorMetrics>()));
        }

        // Kho lưu trữ correlation liên kết dữ liệu giữa các bài toán (#1 và #6)
        services.AddSingleton(new CorrelationOptions(tuning.CorrelationTtl, tuning.CorrelationMax));   // FR-COR-4
        // Một thể hiện duy nhất, hai cách nhìn: kho cho rule (ICorrelationStore) và bộ đọc số lượng cho metrics
        services.AddSingleton<InMemoryCorrelationStore>();
        services.AddSingleton<ICorrelationStore>(sp => sp.GetRequiredService<InMemoryCorrelationStore>());
        services.AddSingleton<ICorrelationStats>(sp => sp.GetRequiredService<InMemoryCorrelationStore>());

        // FR-EVL-6: DefaultFollowUpPolicy nhận FollowUpOptions đã đăng ký này qua tham số constructor
        services.AddSingleton(new FollowUpOptions(tuning.IllegalStopDeactivateChance, tuning.TrafficSignalDiscardChance));
        // Chính sách follow-up cho các rule có chu kỳ tiếp diễn (Illegal Stop, Traffic Signal Violation)
        services.AddSingleton<IFollowUpPolicy, DefaultFollowUpPolicy>();

        // Registry tra cứu định nghĩa rule (kết hợp Handler + Builder + EmittedGroup)
        services.AddSingleton<IRuleHandlerRegistry>(sp =>
            new RuleHandlerRegistry(RuleCatalog.Create(sp.GetRequiredService<IFollowUpPolicy>())));

        // Xử lý lệnh VMS: kho task trong bộ nhớ, bộ đếm, 5 handler, và dispatcher làm IInboundMessageHandler.
        services.AddSingleton<CommandStats>();

        // Scheduler: mỗi rule của mỗi task đang chạy là một emission unit. Sử dụng emitter thật.
        services.AddSingleton(sp =>
        {
            var sse = sp.GetService<SseEventBus>();
            return new UnitRegistry(
                SimulationSeed.Resolve(sp.GetRequiredService<SimulationSettings>().Seed),
                sp.GetRequiredService<SimulationSettings>().DefaultProfile,
                sp.GetRequiredService<SimulationSettings>().ArmDelay,
                sp.GetRequiredService<TimeProvider>(),
                UnitEmitter.CreateFactory(
                    sp.GetRequiredService<IRuleHandlerRegistry>(),
                    appId => sp.GetRequiredService<IdentityLifecycleService>().TryGetBroker(appId),
                    sp.GetRequiredService<ICorrelationStore>(),
                    sp.GetService<ILogger<UnitRunner>>(),
                    fixedValues: tuning.FixedValues,   // FR-GEN-5
                    onEmitted: key =>
                    {
                        // storm phát nhiều bản tin mỗi giây: chưa có client SSE nào nghe thì khỏi dựng object
                        if (sse is { HasSubscribers: true })
                        {
                            sse.Publish("emitted", new
                            {
                                type = "emitted",
                                app_id = key.AppId,
                                task = key.TaskId,
                                roi = key.RoiId,
                                rule = key.RuleName
                            });
                        }
                    },
                    metrics: sp.GetRequiredService<ISimulatorMetrics>(),
                    frames: sp.GetRequiredService<IFrameProvider>(),
                    fallbackImageKey: sp.GetRequiredService<FramesSettings>().Fallback.ObjectKey,
                    uploads: sp.GetRequiredService<IUploadQueue>()),
                fixedPeriodSeconds: view => DensityPeriod.Resolve(view, sp.GetRequiredService<IRuleHandlerRegistry>()),
                loggerFactory: sp.GetRequiredService<ILoggerFactory>(),
                sse: sse,
                metrics: sp.GetRequiredService<ISimulatorMetrics>());
        });
        services.AddSingleton<IUnitRegistry>(sp => sp.GetRequiredService<UnitRegistry>());

        services.AddSingleton<ITaskStore>(sp => new InMemoryTaskStore(
            sp.GetRequiredService<UnitRegistry>(),
            sp.GetRequiredService<LimitsSettings>()));

        services.AddSingleton<ICommandHandler>(sp => new AddTaskCommandHandler(
            sp.GetRequiredService<ITaskStore>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<CommandStats>(),
            isSupportedRule: IsSupportedRule(sp),
            logger: sp.GetService<ILogger<AddTaskCommandHandler>>()));

        services.AddSingleton<ICommandHandler, EndTaskCommandHandler>();

        services.AddSingleton<ICommandHandler, StopAllCommandHandler>();

        services.AddSingleton<ICommandHandler>(sp => new ControlTaskCommandHandler(
            sp.GetRequiredService<ITaskStore>(),
            sp.GetRequiredService<CommandStats>(),
            isSupportedRule: IsSupportedRule(sp),
            logger: sp.GetService<ILogger<ControlTaskCommandHandler>>()));

        services.AddSingleton<ICommandHandler>(sp => new UpdateTaskCommandHandler(
            sp.GetRequiredService<ITaskStore>(),
            sp.GetRequiredService<CommandStats>(),
            isSupportedRule: IsSupportedRule(sp),
            logger: sp.GetService<ILogger<UpdateTaskCommandHandler>>()));

        services.AddSingleton<IInboundMessageHandler, VmsCommandDispatcher>();

        services.AddSingleton(sp => new IdentityLifecycleService(
            sp.GetRequiredService<IMessageBrokerFactory>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<ILoggerFactory>(),
            heartbeatJitter: interval =>
                TimeSpan.FromMilliseconds(Random.Shared.NextDouble() *
                                          Math.Min(3000, interval.TotalMilliseconds * 0.1)),
            inboundHandler: sp.GetService<IInboundMessageHandler>(),
            taskStore: sp.GetService<ITaskStore>(),
            units: sp.GetService<IUnitRegistry>(),
            profileResolver: name => sp.GetRequiredService<ProfileCatalog>().Get(name),
            profileBinder: (name, bind) => sp.GetRequiredService<ProfileService>().TryUse(name, bind),
            correlationStore: sp.GetService<ICorrelationStore>(),
            sse: sp.GetService<SseEventBus>(),
            limits: sp.GetRequiredService<LimitsSettings>()));

        services.AddSingleton(sp => new ScenarioLoader(
            sp.GetRequiredService<IdentityLifecycleService>(),
            sp.GetRequiredService<ITaskStore>(),
            sp.GetRequiredService<TimeProvider>()));

        services.AddHostedService<IdentityHostedService>();
        services.AddSingleton<EpsMeter>();
        services.AddHostedService<EpsSamplerService>();

        return services;
    }

    // FR-CMD-11: một delegate duy nhất cho add-task, cntrl-task và update-task
    private static Func<string, int?, bool> IsSupportedRule(IServiceProvider sp) =>
        (name, aiFlowCode) =>
            sp.GetRequiredService<IRuleHandlerRegistry>().Resolve(name, ToAiFlowCode(aiFlowCode)) is not null;

    // Giống cách UnitEmitter ánh xạ: mã ngoài enum coi như vắng mặt, rơi về định nghĩa không ràng buộc
    private static AiFlowCode? ToAiFlowCode(int? code) =>
        code is { } c && Enum.IsDefined(typeof(AiFlowCode), c) ? (AiFlowCode)c : null;
}