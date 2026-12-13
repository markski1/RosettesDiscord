using Discord;
using Discord.Interactions;
using Discord.WebSocket;
using Rosettes.Managers;
using Rosettes.Modules.Commands.Alarms;
using Rosettes.Modules.Minigame.Farming;
using Rosettes.Modules.Engine;
using Rosettes.Modules.Engine.Guild;
using Rosettes.Modules.Minigame.Pets;

namespace Rosettes.Core;

public class RosettesMain : BackgroundService
{
    private readonly DiscordSocketClient _client;

    public RosettesMain()
    {
        InteractionServiceConfig interactionConfig = new()
        {
            DefaultRunMode = RunMode.Async,
            LogLevel = Settings.LogSeverity
        };
        DiscordSocketConfig clientConfig = new()
        {
            AlwaysDownloadUsers = true,
            LargeThreshold = 250,
            MaxWaitBetweenGuildAvailablesBeforeReady = 10000,
            GatewayIntents = GatewayIntents.AllUnprivileged | GatewayIntents.GuildMembers | GatewayIntents.MessageContent,
            LogLevel = Settings.LogSeverity
        };

        _client = new DiscordSocketClient(clientConfig);
        
        InteractionService commands = new(_client, interactionConfig);
        ServiceCollection collection = [];

        collection.AddSingleton(_client);
        collection.AddSingleton(commands);
        collection.AddSingleton<InteractionManager>();

        ServiceManager.SetProvider(collection);
    }

    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        await UserEngine.LoadAllUsersFromDatabase();
        await AutoRolesEngine.SyncWithDatabase();

        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task OnReady()
        {
            ready.TrySetResult();
            return Task.CompletedTask;
        }

        _client.Log += message =>
        {
            Console.WriteLine($"{DateTime.Now} | {message}");
            return Task.CompletedTask;
        };
        _client.Ready += OnReady;
        try
        {
            await _client.LoginAsync(TokenType.Bot, Settings.Token);
            await _client.StartAsync();
            await ready.Task.WaitAsync(TimeSpan.FromMinutes(2), cancellationToken);
        }
        finally
        {
            _client.Ready -= OnReady;
        }

        await GuildEngine.LoadAllGuildsFromDatabase();
        await AlarmManager.LoadAllAlarmsFromDatabase();
        await _client.SetActivityAsync(new Game("Homph", type: ActivityType.Playing, flags: ActivityProperties.Join, details: "mew wew"));
        await _client.SetStatusAsync(UserStatus.Online);

        Global.HttpClient.DefaultRequestHeaders.Add("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64; rv:132.0) Gecko/20100101 Firefox/132.0");
        EventManager.Setup();
        await ServiceManager.GetService<InteractionManager>().SetupAsync();
        TelemetryEngine.Setup();
        await base.StartAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using PeriodicTimer timer = new(TimeSpan.FromMinutes(20));
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                await UserEngine.SyncWithDatabase();
                await GuildEngine.SyncWithDatabase();
                PetEngine.TimedThings();
                await PetEngine.SyncWithDatabase();
                LanguageEngine.TrimConversations();
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        finally
        {
            await FarmEngine.DrainActionsAsync();
            await Task.WhenAll(UserEngine.SyncWithDatabase(), PetEngine.SyncWithDatabase(), _client.StopAsync());
        }
    }
}
