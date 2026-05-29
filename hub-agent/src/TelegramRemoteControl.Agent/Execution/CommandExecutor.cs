using Microsoft.Extensions.Options;
using TelegramRemoteControl.Agent;
using TelegramRemoteControl.Agent.Execution.Executors;
using TelegramRemoteControl.Shared.Protocol;

namespace TelegramRemoteControl.Agent.Execution;

public class CommandExecutor
{
    private readonly Dictionary<CommandType, ICommandExecutor> _executors;
    private readonly ILogger<CommandExecutor> _logger;

    public CommandExecutor(ILogger<CommandExecutor> logger, IOptions<AgentSettings> settings, IOptions<AiSettings> aiSettings, IHostEnvironment environment)
    {
        _logger = logger;
        var agentSettings = settings.Value;
        var ai = aiSettings.Value;
        var settingsPath = Path.Combine(environment.ContentRootPath, "appsettings.json");
        _executors = new Dictionary<CommandType, ICommandExecutor>
        {
            [CommandType.Status] = new StatusExecutor(),
            [CommandType.Processes] = new ProcessesExecutor(),
            [CommandType.Drives] = new DrivesExecutor(),
            [CommandType.Ip] = new IpExecutor(),
            [CommandType.Monitor] = new MonitorExecutor(),
            [CommandType.Uptime] = new UptimeExecutor(),
            [CommandType.Cmd] = new CmdExecutor(agentSettings),
            [CommandType.PowerShell] = new PowerShellExecutor(agentSettings),
            [CommandType.Screenshot] = new ScreenshotExecutor(),
            [CommandType.WindowsList] = new WindowsListExecutor(),
            [CommandType.WindowAction] = new WindowActionExecutor(),
            [CommandType.WindowScreenshot] = new WindowScreenshotExecutor(),
            [CommandType.Kill] = new KillExecutor(),
            [CommandType.Services] = new ServicesExecutor(),
            [CommandType.ServiceAction] = new ServiceActionExecutor(),
            [CommandType.FileList] = new FileListExecutor(agentSettings),
            [CommandType.FileDownload] = new FileDownloadExecutor(agentSettings),
            [CommandType.FilePreview] = new FilePreviewExecutor(agentSettings),
            [CommandType.Lock] = new LockExecutor(),
            [CommandType.Shutdown] = new ShutdownExecutor(),
            [CommandType.Restart] = new RestartExecutor(),
            [CommandType.Sleep] = new SleepExecutor(),
            [CommandType.Hibernate] = new HibernateExecutor(),
            [CommandType.AiChat]       = new AiChatDispatcher(ai),
            [CommandType.AgentConfig]  = new AgentConfigExecutor(ai, settingsPath),
            [CommandType.ClipboardGet] = new ClipboardGetExecutor(),
            [CommandType.ClipboardSet] = new ClipboardSetExecutor(),
            [CommandType.FileUpload]   = new FileUploadExecutor(agentSettings),
            [CommandType.ScreenRecord] = new ScreenRecordExecutor(),
            [CommandType.Media]        = new MediaExecutor(),
        };
    }

    public async Task<AgentResponse> ExecuteAsync(AgentCommand command, CancellationToken ct = default)
    {
        if (!_executors.TryGetValue(command.Type, out var executor))
        {
            _logger.LogWarning("Unknown command type: {CommandType}", command.Type);
            return new AgentResponse
            {
                RequestId = command.RequestId,
                Type = ResponseType.Error,
                Success = false,
                ErrorMessage = $"Неизвестная команда: {command.Type}"
            };
        }

        try
        {
            _logger.LogInformation("Executing command: {CommandType}, RequestId={RequestId}", command.Type, command.RequestId);
            return await executor.ExecuteAsync(command, ct);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error executing command {CommandType}", command.Type);
            return new AgentResponse
            {
                RequestId = command.RequestId,
                Type = ResponseType.Error,
                Success = false,
                ErrorMessage = $"Ошибка выполнения: {ex.Message}"
            };
        }
    }
}
