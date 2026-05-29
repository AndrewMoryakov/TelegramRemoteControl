using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using TelegramRemoteControl.Shared.Protocol;

namespace TelegramRemoteControl.Agent.Execution.Executors;

public class AiChatExecutor : ICommandExecutor
{
    private readonly AiSettings _settings;

    public AiChatExecutor(AiSettings settings)
    {
        _settings = settings;
    }

    public async Task<AgentResponse> ExecuteAsync(AgentCommand command, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(command.Arguments))
        {
            return new AgentResponse
            {
                RequestId = command.RequestId,
                Type = ResponseType.Error,
                Success = false,
                ErrorMessage = "Укажите текст запроса"
            };
        }

        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(_settings.TimeoutSeconds));
            var linkedToken = timeoutCts.Token;

            using var process = new Process();
            // Launch the CLI executable directly (no cmd.exe shell). Each argument is
            // passed as a discrete ArgumentList entry so that no user-controlled value
            // (CliPath, Model, sessionId) is interpolated into a shell command string.
            var psi = new ProcessStartInfo
            {
                FileName = _settings.CliPath,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };

            psi.ArgumentList.Add("--print");
            psi.ArgumentList.Add("--output-format");
            psi.ArgumentList.Add("json");
            psi.ArgumentList.Add("--max-turns");
            psi.ArgumentList.Add(_settings.MaxTurns.ToString());
            if (!string.IsNullOrWhiteSpace(_settings.Model))
            {
                psi.ArgumentList.Add("--model");
                psi.ArgumentList.Add(_settings.Model);
            }

            // Resume session if sessionId provided
            string? sessionId = null;
            command.Parameters?.TryGetValue("sessionId", out sessionId);
            if (!string.IsNullOrEmpty(sessionId))
            {
                psi.ArgumentList.Add("--resume");
                psi.ArgumentList.Add(sessionId);
            }

            process.StartInfo = psi;

            process.Start();

            // Feed the prompt to the CLI via standard input (previously piped through
            // `cmd.exe /c type tempFile`). This keeps the data out of any shell string.
            await process.StandardInput.WriteAsync(command.Arguments.AsMemory(), linkedToken);
            process.StandardInput.Close();

            var stdoutTask = process.StandardOutput.ReadToEndAsync(linkedToken);
            var stderrTask = process.StandardError.ReadToEndAsync(linkedToken);

            await process.WaitForExitAsync(linkedToken);

            var stdout = await stdoutTask;
            var stderr = await stderrTask;

            if (process.ExitCode != 0 && string.IsNullOrWhiteSpace(stdout))
            {
                var errorText = !string.IsNullOrWhiteSpace(stderr) ? stderr : $"Claude CLI завершился с кодом {process.ExitCode}";
                return new AgentResponse
                {
                    RequestId = command.RequestId,
                    Type = ResponseType.Error,
                    Success = false,
                    ErrorMessage = errorText
                };
            }

            // Parse JSON output
            ClaudeCliResult? result = null;
            try
            {
                result = JsonSerializer.Deserialize<ClaudeCliResult>(stdout);
            }
            catch
            {
                // If JSON parsing fails, return raw output
                return new AgentResponse
                {
                    RequestId = command.RequestId,
                    Type = ResponseType.Text,
                    Success = true,
                    Text = stdout.Trim()
                };
            }

            if (result == null)
            {
                return new AgentResponse
                {
                    RequestId = command.RequestId,
                    Type = ResponseType.Text,
                    Success = true,
                    Text = stdout.Trim()
                };
            }

            if (result.IsError)
            {
                return new AgentResponse
                {
                    RequestId = command.RequestId,
                    Type = ResponseType.Error,
                    Success = false,
                    ErrorMessage = result.Result ?? "Claude вернул ошибку"
                };
            }

            return new AgentResponse
            {
                RequestId = command.RequestId,
                Type = ResponseType.Text,
                Success = true,
                Text = result.Result ?? "Нет ответа",
                JsonPayload = stdout.Trim()
            };
        }
        catch (Win32Exception)
        {
            return new AgentResponse
            {
                RequestId = command.RequestId,
                Type = ResponseType.Error,
                Success = false,
                ErrorMessage = "Claude CLI не найден. Убедитесь, что claude установлен и доступен в PATH."
            };
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new AgentResponse
            {
                RequestId = command.RequestId,
                Type = ResponseType.Error,
                Success = false,
                ErrorMessage = $"AI запрос отменен по таймауту ({_settings.TimeoutSeconds}с)"
            };
        }
    }
}
