using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Ports;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace KapibaraLRS;

internal sealed class UploaderService
{
    private readonly AppConfig _config;
    private readonly IReadOnlyList<string> _commands;
    private readonly string _idsPath;
    private readonly HashSet<string> _flashedIds;

    public event Action<string>? Log;
    public event Action<int, int>? Progress;
    public event Action<string>? Status;

    public UploaderService(AppConfig config, IReadOnlyList<string> commands)
    {
        _config = config;
        _commands = commands;
        _idsPath = ResolveAndValidateIdsPath(_config.FlashedIdsFile);
        _flashedIds = LoadFlashedMcuIds(_idsPath);
    }

    public async Task RunAsync(CancellationToken token)
    {
        var cycle = 0;
        LogMessage($"Loaded {_flashedIds.Count} MCU IDs from {_idsPath}");

        while (!token.IsCancellationRequested)
        {
            cycle++;
            try
            {
                Status?.Invoke("waiting for FC");
                await WaitForPortPresentAsync(_config.ComPort, _config.ReconnectDelayMs, token);

                using var port = CreatePort(_config);
                LogMessage($"FC detected on {_config.ComPort}. Upload cycle #{cycle} started.");

                await OpenPortWithRetryAsync(port, token);

                await Task.Delay(_config.HandShakeDelayMs, token);

                if (!await EnterCliAsync(port, token))
                    throw new IOException("Betaflight CLI prompt not detected.");

                var mcuId = await TryReadMcuIdAsync(port, token);
                if (_config.UseMcuIdGuard)
                {
                    if (string.IsNullOrWhiteSpace(mcuId) && _config.RequireMcuIdForUpload)
                    {
                        LogMessage("MCU ID read failed. Upload blocked.");
                        if (port.IsOpen) port.Close();
                        await WaitForPhysicalDisconnectAsync(_config.ComPort, _config.RequiredDisconnectMs, _config.ReconnectDelayMs, token);
                        continue;
                    }

                    if (!string.IsNullOrWhiteSpace(mcuId) && _flashedIds.Contains(mcuId))
                    {
                        LogMessage($"MCU ID '{mcuId}' already flashed. Смените FC на другой.");
                        if (port.IsOpen) port.Close();
                        await WaitForDeviceChangeAfterDuplicateAsync(mcuId, token);
                        continue;
                    }

                    if (!string.IsNullOrWhiteSpace(mcuId) && _flashedIds.Add(mcuId))
                    {
                        await TryAppendMcuIdAsync(mcuId, token);
                    }
                }

                Status?.Invoke("uploading");
                await SendDumpWithProgressAsync(port, token);

                if (_config.EnableSaveCommand)
                {
                    SendLine(port, "save");
                    await Task.Delay(_config.SaveCooldownMs, token);
                }

                if (_config.UseExitCommand)
                    SendLine(port, "exit");

                if (port.IsOpen) port.Close();

                Status?.Invoke("waiting unplug");
                await WaitForRealDisconnectAfterUploadAsync(token);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                LogMessage($"Error: {ex.Message}");
                await Task.Delay(_config.ReconnectDelayMs, token);
            }
        }

        Status?.Invoke("stopped");
    }

    public async Task RunOnceAsync(CancellationToken token)
    {
        try
        {
            Status?.Invoke("waiting for FC");
            await WaitForPortPresentAsync(_config.ComPort, _config.ReconnectDelayMs, token);

            using var port = CreatePort(_config);
            LogMessage($"FC detected on {_config.ComPort}. One-shot upload started.");

            await OpenPortWithRetryAsync(port, token);
            await Task.Delay(_config.HandShakeDelayMs, token);

            if (!await EnterCliAsync(port, token))
                throw new IOException("Betaflight CLI prompt not detected.");

            var mcuId = await TryReadMcuIdAsync(port, token);
            if (_config.UseMcuIdGuard)
            {
                if (string.IsNullOrWhiteSpace(mcuId) && _config.RequireMcuIdForUpload)
                {
                    LogMessage("MCU ID read failed. Upload blocked.");
                    if (port.IsOpen) port.Close();
                    await WaitForPhysicalDisconnectAsync(_config.ComPort, _config.RequiredDisconnectMs, _config.ReconnectDelayMs, token);
                    return;
                }

                if (!string.IsNullOrWhiteSpace(mcuId) && _flashedIds.Contains(mcuId))
                {
                    LogMessage($"MCU ID '{mcuId}' already flashed. Смените FC на другой.");
                    if (port.IsOpen) port.Close();
                    await WaitForPhysicalDisconnectAsync(_config.ComPort, _config.RequiredDisconnectMs, _config.ReconnectDelayMs, token);
                    return;
                }

                if (!string.IsNullOrWhiteSpace(mcuId) && _flashedIds.Add(mcuId))
                {
                    await TryAppendMcuIdAsync(mcuId, token);
                }
            }

            Status?.Invoke("uploading");
            await SendDumpWithProgressAsync(port, token);

            if (_config.EnableSaveCommand)
            {
                SendLine(port, "save");
                await Task.Delay(_config.SaveCooldownMs, token);
            }

            if (_config.UseExitCommand)
                SendLine(port, "exit");

            if (port.IsOpen) port.Close();

            Status?.Invoke("waiting unplug");
            await WaitForRealDisconnectAfterUploadAsync(token);

            Status?.Invoke("done");
        }
        catch (OperationCanceledException) { }
    }

    private async Task SendDumpWithProgressAsync(SerialPort port, CancellationToken token)
    {
        Progress?.Invoke(0, _commands.Count);

        for (var i = 0; i < _commands.Count; i++)
        {
            var cmd = _commands[i];
            if (_config.ShowCommandLog)
                LogMessage($"> {cmd}");

            SendLine(port, cmd);

            if (_config.WaitForPromptEachCommand)
            {
                var ok = await WaitForAnyAsync(port, _config.ResponseTimeoutMs, token, "# ", "#\r", "#\n", "Unknown command", "error");
                if (!ok) throw new IOException($"Timeout waiting response for '{cmd}'");
            }
            else if (_config.BatchAckEveryNCommands > 0 && (i + 1) % _config.BatchAckEveryNCommands == 0)
            {
                var ok = await WaitForAnyAsync(port, _config.ResponseTimeoutMs, token, "# ", "#\r", "#\n", "Unknown command", "error");
                if (!ok) throw new IOException("Timeout waiting checkpoint prompt in fast mode.");
            }

            if (_config.CommandDelayMs > 0)
                await Task.Delay(_config.CommandDelayMs, token);

            Progress?.Invoke(i + 1, _commands.Count);
        }
    }

    private async Task<bool> EnterCliAsync(SerialPort port, CancellationToken token)
    {
        for (var attempt = 1; attempt <= _config.CliEnterAttempts; attempt++)
        {
            port.DiscardInBuffer();
            port.Write("\r\n");
            await Task.Delay(_config.CliEnterRetryDelayMs, token);
            SendLine(port, "#");
            await Task.Delay(_config.CliEnterRetryDelayMs, token);
            SendLine(port, "cli");

            var ready = await WaitForAnyAsync(port, _config.ResponseTimeoutMs, token, "Entering CLI Mode", "commands, type", "# ", "#\r", "#\n");
            if (ready) return true;
        }
        return false;
    }

    private async Task<string?> TryReadMcuIdAsync(SerialPort port, CancellationToken token)
    {
        SendLine(port, "mcu_id");
        var response = await ReadUntilPromptAsync(port, _config.McuIdCommandTimeoutMs, token);
        if (string.IsNullOrWhiteSpace(response)) return null;

        var line = response
            .Split(new[] { "\r\n", "\n", "\r" }, StringSplitOptions.RemoveEmptyEntries)
            .Select(s => s.Trim())
            .FirstOrDefault(s => s.Contains("mcu", StringComparison.OrdinalIgnoreCase)
                                 || s.Contains("uid", StringComparison.OrdinalIgnoreCase)
                                 || s.Contains("id", StringComparison.OrdinalIgnoreCase));

        if (!string.IsNullOrWhiteSpace(line))
        {
            var cleaned = Regex.Replace(line, @"[^0-9a-fA-F]", string.Empty);
            if (cleaned.Length >= 12) return cleaned.ToUpperInvariant();
        }

        var match = Regex.Matches(response, @"\b[0-9a-f]{8,}\b", RegexOptions.IgnoreCase)
            .Select(m => m.Value)
            .OrderByDescending(v => v.Length)
            .FirstOrDefault();

        return match?.ToUpperInvariant();
    }

    private async Task WaitForRealDisconnectAfterUploadAsync(CancellationToken token)
    {
        var stable = await WaitForPortStablePresentAsync(_config.ComPort, _config.PostSaveIgnoreDisconnectMs, _config.ReconnectDelayMs, token);
        if (!stable) throw new IOException($"Port {_config.ComPort} did not become stable after save/reboot.");
        await WaitForPhysicalDisconnectAsync(_config.ComPort, _config.RequiredDisconnectMs, _config.ReconnectDelayMs, token);
    }

    private async Task WaitForDeviceChangeAfterDuplicateAsync(string duplicateMcuId, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            if (!IsPortPresent(_config.ComPort))
            {
                await Task.Delay(_config.ReconnectDelayMs, token);
                return;
            }

            try
            {
                using var probePort = CreatePort(_config);
                await OpenPortWithRetryAsync(probePort, token);
                await Task.Delay(_config.HandShakeDelayMs, token);

                if (await EnterCliAsync(probePort, token))
                {
                    var current = await TryReadMcuIdAsync(probePort, token);
                    if (!string.IsNullOrWhiteSpace(current)
                        && !string.Equals(current, duplicateMcuId, StringComparison.OrdinalIgnoreCase))
                        return;
                }
            }
            catch
            {
                // keep waiting
            }

            await Task.Delay(_config.ReconnectDelayMs, token);
        }
    }

    private async Task OpenPortWithRetryAsync(SerialPort port, CancellationToken token)
    {
        Exception? lastError = null;
        var timeoutMs = Math.Max(2000, _config.ResponseTimeoutMs);
        var started = DateTime.UtcNow;

        while ((DateTime.UtcNow - started).TotalMilliseconds < timeoutMs)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                if (!port.IsOpen)
                    port.Open();

                port.DiscardInBuffer();
                port.DiscardOutBuffer();
                return;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                lastError = ex;
                await Task.Delay(_config.ReconnectDelayMs, token);
            }
        }

        throw new IOException($"Failed to open serial port {_config.ComPort} after {timeoutMs} ms.", lastError);
    }

    private static async Task WaitForPortPresentAsync(string portName, int pollMs, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            if (IsPortPresent(portName)) return;
            await Task.Delay(pollMs, token);
        }
    }

    private static async Task WaitForPhysicalDisconnectAsync(string portName, int requiredDisconnectMs, int pollDelayMs, CancellationToken token)
    {
        var disconnectedForMs = 0;
        while (!token.IsCancellationRequested)
        {
            if (!IsPortPresent(portName))
            {
                disconnectedForMs += pollDelayMs;
                if (disconnectedForMs >= requiredDisconnectMs) return;
            }
            else disconnectedForMs = 0;

            await Task.Delay(pollDelayMs, token);
        }
    }

    private static async Task<bool> WaitForPortStablePresentAsync(string portName, int stableDurationMs, int pollDelayMs, CancellationToken token)
    {
        var presentForMs = 0;
        while (!token.IsCancellationRequested)
        {
            if (IsPortPresent(portName))
            {
                presentForMs += pollDelayMs;
                if (presentForMs >= stableDurationMs) return true;
            }
            else presentForMs = 0;

            await Task.Delay(pollDelayMs, token);
        }
        return false;
    }

    private static async Task<bool> WaitForAnyAsync(SerialPort port, int timeoutMs, CancellationToken token, params string[] expected)
    {
        var buffer = new StringBuilder();
        var started = DateTime.UtcNow;

        while ((DateTime.UtcNow - started).TotalMilliseconds < timeoutMs)
        {
            token.ThrowIfCancellationRequested();
            var chunk = port.ReadExisting();
            if (!string.IsNullOrEmpty(chunk))
            {
                buffer.Append(chunk);
                var snapshot = buffer.ToString();
                if (expected.Any(marker => snapshot.Contains(marker, StringComparison.OrdinalIgnoreCase)))
                    return true;
            }
            await Task.Delay(20, token);
        }
        return false;
    }

    private static async Task<string> ReadUntilPromptAsync(SerialPort port, int timeoutMs, CancellationToken token)
    {
        var buffer = new StringBuilder();
        var started = DateTime.UtcNow;

        while ((DateTime.UtcNow - started).TotalMilliseconds < timeoutMs)
        {
            token.ThrowIfCancellationRequested();
            var chunk = port.ReadExisting();
            if (!string.IsNullOrEmpty(chunk))
            {
                buffer.Append(chunk);
                var snapshot = buffer.ToString();
                if (snapshot.Contains("# ", StringComparison.OrdinalIgnoreCase)
                    || snapshot.Contains("#\r", StringComparison.OrdinalIgnoreCase)
                    || snapshot.Contains("#\n", StringComparison.OrdinalIgnoreCase))
                    return snapshot;
            }
            await Task.Delay(20, token);
        }
        return buffer.ToString();
    }

    private static void SendLine(SerialPort port, string command) => port.Write(command + "\r\n");
    private void LogMessage(string msg) => Log?.Invoke($"[{DateTime.Now:HH:mm:ss}] {msg}");

    private static bool IsPortPresent(string portName) =>
        SerialPort.GetPortNames().Any(p => string.Equals(p, portName, StringComparison.OrdinalIgnoreCase));

    private static SerialPort CreatePort(AppConfig config) => new(config.ComPort, config.BaudRate)
    {
        ReadTimeout = 120,
        WriteTimeout = 1500,
        NewLine = "\r\n",
        DtrEnable = config.DtrEnable,
        RtsEnable = config.RtsEnable,
        Encoding = Encoding.ASCII
    };

    private static HashSet<string> LoadFlashedMcuIds(string path)
    {
        try
        {
            if (!File.Exists(path)) return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            return File.ReadAllLines(path)
                .Select(l => l.Trim())
                .Where(l => !string.IsNullOrWhiteSpace(l))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
        catch
        {
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }
    }

    private static async Task AppendMcuIdAsync(string path, string mcuId, CancellationToken token)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(dir) && !Directory.Exists(dir))
            Directory.CreateDirectory(dir);

        await File.AppendAllLinesAsync(path, new[] { mcuId }, token);
    }

    private async Task TryAppendMcuIdAsync(string mcuId, CancellationToken token)
    {
        try
        {
            await AppendMcuIdAsync(_idsPath, mcuId, token);
            LogMessage($"MCU ID '{mcuId}' added to file before upload.");
        }
        catch (Exception ex)
        {
            LogMessage($"[WARN] Failed to append MCU ID into '{_idsPath}': {ex.Message}. Upload will continue.");
        }
    }

    private static string ResolveAndValidateIdsPath(string path)
    {
        var normalized = (path ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(normalized) || IsComDeviceLikePath(normalized))
            return ResolvePath("flashed_mcu_ids.txt");

        return ResolvePath(normalized);
    }

    private static bool IsComDeviceLikePath(string value)
    {
        var candidate = value.Trim().Trim('"', '\'').Trim();
        candidate = candidate.TrimEnd('.', ':');

        const string windowsDevicePrefix = @"\\.\";
        if (candidate.StartsWith(windowsDevicePrefix, StringComparison.OrdinalIgnoreCase))
            candidate = candidate.Substring(windowsDevicePrefix.Length);

        if (!candidate.StartsWith("COM", StringComparison.OrdinalIgnoreCase))
            return false;

        var suffix = candidate.Substring(3);
        return suffix.Length > 0 && suffix.All(char.IsDigit);
    }

    private static string ResolvePath(string path) =>
        Path.IsPathRooted(path) ? path : Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, path));
}
