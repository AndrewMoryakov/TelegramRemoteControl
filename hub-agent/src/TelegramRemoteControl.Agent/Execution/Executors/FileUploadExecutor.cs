using TelegramRemoteControl.Agent.Helpers;
using TelegramRemoteControl.Shared.Protocol;

namespace TelegramRemoteControl.Agent.Execution.Executors;

public class FileUploadExecutor : ICommandExecutor
{
    private readonly AgentSettings _settings;
    private readonly string? _rootPath;

    public FileUploadExecutor(AgentSettings settings)
    {
        _settings = settings;
        _rootPath = string.IsNullOrWhiteSpace(settings.FileRootPath) ? null : settings.FileRootPath;
    }

    public async Task<AgentResponse> ExecuteAsync(AgentCommand command, CancellationToken ct = default)
    {
        if (command.Data == null || command.Data.Length == 0)
            return Error(command, "Нет данных файла");

        var maxUpload = _settings.FileMaxDownloadBytes > 0
            ? _settings.FileMaxDownloadBytes
            : 45L * 1024 * 1024;

        if (command.Data.LongLength > maxUpload)
            return Error(command, "Файл слишком большой для загрузки");

        var filename = command.Parameters?.GetValueOrDefault("filename") ?? "upload.bin";

        // Sanitize filename
        filename = Path.GetFileName(filename);
        if (string.IsNullOrWhiteSpace(filename))
            filename = "upload.bin";

        // Determine destination folder
        string destDir;
        if (!string.IsNullOrWhiteSpace(command.Arguments))
        {
            destDir = command.Arguments.Trim();
        }
        else
        {
            destDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                "Downloads");
        }

        // Validate the destination directory against the sandbox root.
        destDir = PathValidator.Normalize(destDir, _rootPath);
        if (destDir == null)
            return Error(command, "Недопустимый путь");

        try
        {
            // Ensure unique filename and re-validate the final destination path so the
            // resulting file cannot escape the sandbox root either.
            var destPath = PathValidator.Normalize(Path.Combine(destDir, filename), _rootPath);
            if (destPath == null)
                return Error(command, "Недопустимый путь");

            if (File.Exists(destPath))
            {
                var nameNoExt = Path.GetFileNameWithoutExtension(filename);
                var ext = Path.GetExtension(filename);
                var i = 1;
                while (File.Exists(destPath))
                {
                    var candidate = PathValidator.Normalize(
                        Path.Combine(destDir, $"{nameNoExt}_{i}{ext}"), _rootPath);
                    if (candidate == null)
                        return Error(command, "Недопустимый путь");
                    destPath = candidate;
                    i++;
                }
            }

            Directory.CreateDirectory(destDir);

            await File.WriteAllBytesAsync(destPath, command.Data, ct);

            return new AgentResponse
            {
                RequestId = command.RequestId,
                Type = ResponseType.Text,
                Success = true,
                Text = $"✅ Файл сохранён:\n`{destPath}`"
            };
        }
        catch (Exception ex)
        {
            return Error(command, $"Ошибка сохранения файла: {ex.Message}");
        }
    }

    private static AgentResponse Error(AgentCommand command, string message) => new()
    {
        RequestId = command.RequestId,
        Type = ResponseType.Error,
        Success = false,
        ErrorMessage = message
    };
}
