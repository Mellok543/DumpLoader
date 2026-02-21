using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO.Ports;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace KapibaraLRS;

internal sealed class FirmwareAndDumpService
{
    private readonly Func<AppConfig> _getConfig;
    private readonly Func<IReadOnlyList<string>> _getDumpCommands;

    private readonly Action<string> _log;
    private readonly Action<int, int> _dumpProgress;
    private readonly Action<string> _fwStatus;
    private readonly Action<int> _fwPercent;

    public FirmwareAndDumpService(
        Func<AppConfig> getConfig,
        Func<IReadOnlyList<string>> getDumpCommands,
        Action<string> log,
        Action<int, int> dumpProgress,
        Action<string> firmwareStatus,
        Action<int> firmwarePercent)
    {
        _getConfig = getConfig;
        _getDumpCommands = getDumpCommands;
        _log = log;
        _dumpProgress = dumpProgress;
        _fwStatus = firmwareStatus;
        _fwPercent = firmwarePercent;
    }

    public async Task RunLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            var cfg = _getConfig();

            ValidateNotComDevicePath(cfg.DumpFile, "DumpFile");
            ValidateNotComDevicePath(cfg.FlashedIdsFile, "FlashedIdsFile");

            var com = string.IsNullOrWhiteSpace(cfg.FirmwareComPort) ? cfg.ComPort : cfg.FirmwareComPort;

            _fwStatus("ожидание FC на COM");
            _fwPercent(0);
            await WaitForComPresentAsync(com, token);

            _log($"[INFO] FC найден на {com}. Старт AUTO-DFU -> прошивка -> dump");
            _fwStatus("вход в DFU (bl)");
            _fwPercent(10);
            await RebootToDfuViaBetaflightAsync(cfg with { ComPort = com }, token);

            _fwStatus("поиск DFU usbX");
            _fwPercent(25);

            var usb = await WaitForAnyUsbAsync(cfg.Stm32ProgrammerCliPath, cfg.FirmwarePortReturnTimeoutMs, token);
            _log($"[INFO] DFU обнаружен: {usb}");

            _fwStatus($"прошивка через {usb}");
            _fwPercent(45);

            await FlashDfuWithAutoUnprotectAsync(cfg, com, usb, token);

            _fwStatus("ожидание COM после прошивки");
            _fwPercent(85);
            await WaitForComPresentWithTimeoutAsync(com, cfg.FirmwarePortReturnTimeoutMs, token);

            _fwStatus("dump (one-shot)");
            _fwPercent(95);
            await RunDumpOnceAsync(cfg, com, token);

            _fwStatus("готово. отключите FC");
            _fwPercent(100);
            await WaitForComAbsentAsync(com, token);
        }
    }

    private async Task RunDumpOnceAsync(AppConfig cfg, string comPort, CancellationToken token)
    {
        var dumpCommands = _getDumpCommands();
        var dumpCfg = cfg with { ComPort = comPort };

        var service = new UploaderService(dumpCfg, dumpCommands);
        service.Log += _log;
        service.Progress += _dumpProgress;
        await service.RunOnceAsync(token);
    }

    private static void ValidateNotComDevicePath(string value, string name)
    {
        var v = (value ?? "").Trim();
        if (Regex.IsMatch(v, @"^COM\d+$", RegexOptions.IgnoreCase))
            throw new InvalidOperationException($"{name} похоже на имя порта ({v}), а должен быть путь к файлу.");
    }

    private async Task FlashDfuWithAutoUnprotectAsync(AppConfig cfg, string bfCom, string usbPort, CancellationToken token)
    {
        var (code1, log1) = await RunDfuFlashOnceAsync(cfg.Stm32ProgrammerCliPath, cfg.FirmwareFile, usbPort);
        if (code1 == 0) return;

        if (!IsRdpReadFail(log1))
            throw new InvalidOperationException($"Ошибка прошивки DFU ({usbPort}), код {code1}.");

        _log("[WARN] Обнаружена защита RDP/ошибка чтения. Выполняю Read Unprotect и повторяю прошивку...");
        await RunReadUnprotectSoftAsync(cfg.Stm32ProgrammerCliPath, usbPort);

        _log("[INFO] Повторяю перевод в DFU (bl) после ReadUnprotect...");
        await RebootToDfuViaBetaflightAsync(cfg with { ComPort = bfCom }, token);

        var newUsb = await WaitForAnyUsbAsync(cfg.Stm32ProgrammerCliPath, cfg.FirmwarePortReturnTimeoutMs, token);
        _log($"[INFO] DFU снова найден: {newUsb}");

        var (code2, _) = await RunDfuFlashOnceAsync(cfg.Stm32ProgrammerCliPath, cfg.FirmwareFile, newUsb);
        if (code2 == 0) return;

        throw new InvalidOperationException($"Прошивка после ReadUnprotect не удалась ({newUsb}), код {code2}.");
    }

    private static bool IsRdpReadFail(string text) =>
        text.Contains("Read Out Protection", StringComparison.OrdinalIgnoreCase) ||
        text.Contains("read Operation failed", StringComparison.OrdinalIgnoreCase) ||
        text.Contains("memory protection", StringComparison.OrdinalIgnoreCase) ||
        text.Contains("Target is held under reset", StringComparison.OrdinalIgnoreCase);

    private async Task RunReadUnprotectSoftAsync(string cli, string usb)
    {
        var args = $"-c port={usb} -rdu";
        _log($"[INFO] DFU ReadUnprotect: {cli} {args}");
        var (code, stdout, stderr) = await RunProcessAsync(cli, args);
        if (!string.IsNullOrWhiteSpace(stdout)) _log(stdout.Trim());
        if (!string.IsNullOrWhiteSpace(stderr)) _log(stderr.Trim());
        if (code != 0) _log("[WARN] ReadUnprotect вернул ошибку. Это бывает: устройство могло переподняться/выйти из DFU.");
    }

    private async Task<(int Code, string Combined)> RunDfuFlashOnceAsync(string cli, string firmwarePath, string usb)
    {
        // -g 0x08000000 = Run after programming (аналог галки "Run after programming")
        var args = $"-c port={usb} -e all -w \"{firmwarePath}\" -v -g 0x08000000";
        _log($"[INFO] DFU Flash: {cli} {args}");
        var (code, stdout, stderr) = await RunProcessAsync(cli, args);
        if (!string.IsNullOrWhiteSpace(stdout)) _log(stdout.Trim());
        if (!string.IsNullOrWhiteSpace(stderr)) _log(stderr.Trim());
        return (code, (stdout ?? "") + "\n" + (stderr ?? ""));
    }

    private static async Task<(int Code, string StdOut, string StdErr)> RunProcessAsync(string exe, string args)
    {
        var psi = new ProcessStartInfo
        {
            FileName = exe,
            Arguments = args,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = AppContext.BaseDirectory
        };

        using var p = new Process { StartInfo = psi };
        p.Start();
        var stdout = await p.StandardOutput.ReadToEndAsync();
        var stderr = await p.StandardError.ReadToEndAsync();
        await p.WaitForExitAsync();
        return (p.ExitCode, stdout, stderr);
    }

    private async Task RebootToDfuViaBetaflightAsync(AppConfig cfg, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(cfg.ComPort))
            throw new InvalidOperationException("COM-порт не выбран.");

        _log($"[INFO] Перевожу FC в DFU через Betaflight CLI (bl) на {cfg.ComPort}...");

        using var port = new SerialPort(cfg.ComPort, cfg.BaudRate)
        {
            ReadTimeout = 120,
            WriteTimeout = 1500,
            NewLine = "\r\n",
            DtrEnable = cfg.DtrEnable,
            RtsEnable = cfg.RtsEnable,
            Encoding = Encoding.ASCII
        };

        port.Open();
        port.DiscardInBuffer();
        port.DiscardOutBuffer();
        await Task.Delay(cfg.HandShakeDelayMs, token);

        // enter CLI best-effort
        for (var attempt = 1; attempt <= cfg.CliEnterAttempts; attempt++)
        {
            port.DiscardInBuffer();
            port.Write("\r\n");
            await Task.Delay(cfg.CliEnterRetryDelayMs, token);
            port.Write("#\r\n");
            await Task.Delay(cfg.CliEnterRetryDelayMs, token);
            port.Write("cli\r\n");

            var ready = await WaitForPortTextAnyAsync(port, cfg.ResponseTimeoutMs, token, "Entering CLI Mode", "commands, type", "# ", "#\r", "#\n");
            if (ready) break;
        }

        port.Write("bl\r\n");
        _log("[INFO] Отправлена команда: bl");
        await Task.Delay(250, token);
        try { port.Close(); } catch { }
    }

    private static async Task<bool> WaitForPortTextAnyAsync(SerialPort port, int timeoutMs, CancellationToken token, params string[] expected)
    {
        var sb = new StringBuilder();
        var started = DateTime.UtcNow;

        while ((DateTime.UtcNow - started).TotalMilliseconds < timeoutMs)
        {
            token.ThrowIfCancellationRequested();
            var chunk = port.ReadExisting();
            if (!string.IsNullOrEmpty(chunk))
            {
                sb.Append(chunk);
                var s = sb.ToString();
                if (expected.Any(e => s.Contains(e, StringComparison.OrdinalIgnoreCase)))
                    return true;
            }
            await Task.Delay(20, token);
        }
        return false;
    }

    private static async Task WaitForComPresentAsync(string com, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            if (SerialPort.GetPortNames().Any(p => p.Equals(com, StringComparison.OrdinalIgnoreCase)))
                return;
            await Task.Delay(200, token);
        }
    }

    private static async Task WaitForComPresentWithTimeoutAsync(string com, int timeoutMs, CancellationToken token)
    {
        var started = DateTime.UtcNow;
        while ((DateTime.UtcNow - started).TotalMilliseconds < timeoutMs)
        {
            token.ThrowIfCancellationRequested();
            if (SerialPort.GetPortNames().Any(p => p.Equals(com, StringComparison.OrdinalIgnoreCase)))
                return;
            await Task.Delay(200, token);
        }
        throw new TimeoutException($"Порт {com} не вернулся за {timeoutMs} мс.");
    }

    private static async Task WaitForComAbsentAsync(string com, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            if (!SerialPort.GetPortNames().Any(p => p.Equals(com, StringComparison.OrdinalIgnoreCase)))
                return;
            await Task.Delay(200, token);
        }
    }

    private static async Task<string> WaitForAnyUsbAsync(string cliPath, int timeoutMs, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(cliPath))
            throw new InvalidOperationException("Не указан путь к STM32_Programmer_CLI.exe");

        var started = DateTime.UtcNow;
        while ((DateTime.UtcNow - started).TotalMilliseconds < timeoutMs)
        {
            token.ThrowIfCancellationRequested();
            var ports = await ListStm32UsbPortsAsync(cliPath);
            if (ports.Count > 0) return ports[0];
            await Task.Delay(300, token);
        }
        throw new TimeoutException("DFU usbX не найден в таймаут.");
    }

    private static async Task<List<string>> ListStm32UsbPortsAsync(string cliPath)
    {
        var (code, stdout, stderr) = await RunProcessAsync(cliPath, "-l");
        _ = code;
        var text = (stdout ?? "") + "\n" + (stderr ?? "");
        return Regex.Matches(text, @"\busb\d+\b", RegexOptions.IgnoreCase)
            .Select(m => m.Value.ToLowerInvariant())
            .Distinct()
            .OrderBy(s => s) // usb1 first
            .ToList();
    }
}
