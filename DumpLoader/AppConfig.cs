using System;
using System.IO;
using System.Text.Json;

namespace KapibaraLRS;

internal sealed record AppConfig
{
    public string ComPort { get; init; } = "COM3";
    public int BaudRate { get; init; } = 115200;

    public string DumpFile { get; init; } = "dump.txt";
    public string FlashedIdsFile { get; init; } = "flashed_mcu_ids.txt";

    public string FirmwareFile { get; init; } = "";
    public string FirmwareComPort { get; init; } = "";
    public string Stm32ProgrammerCliPath { get; init; } = "";

    // kept for compatibility (editable if you want, but AUTO-DFU uses -l usb scan)
    public string FirmwarePass1Connection { get; init; } = "port={com} br=115200";
    public string FirmwarePass2Connection { get; init; } = "port=usb1;port=usb2;port=usb3";

    public int FirmwarePortDisappearTimeoutMs { get; init; } = 20000;
    public int FirmwarePortReturnTimeoutMs { get; init; } = 45000;

    public int ReconnectDelayMs { get; init; } = 250;
    public int CommandDelayMs { get; init; } = 3;
    public int HandShakeDelayMs { get; init; } = 900;
    public int ResponseTimeoutMs { get; init; } = 3500;
    public int McuIdCommandTimeoutMs { get; init; } = 2500;
    public int SaveCooldownMs { get; init; } = 5000;
    public int PostSaveIgnoreDisconnectMs { get; init; } = 2500;
    public int BatchAckEveryNCommands { get; init; } = 15;
    public int RequiredDisconnectMs { get; init; } = 3000;
    public int CliEnterAttempts { get; init; } = 6;
    public int CliEnterRetryDelayMs { get; init; } = 250;

    public bool DtrEnable { get; init; }
    public bool RtsEnable { get; init; }
    public bool WaitForPromptEachCommand { get; init; }
    public bool ShowCommandLog { get; init; }
    public bool UseMcuIdGuard { get; init; } = true;
    public bool RequireMcuIdForUpload { get; init; } = true;
    public bool UseExitCommand { get; init; } = true;
    public bool EnableSaveCommand { get; init; } = true;

    public static AppConfig Load(string path)
    {
        try
        {
            if (!File.Exists(path)) return new AppConfig();
            var raw = File.ReadAllText(path);
            return JsonSerializer.Deserialize<AppConfig>(raw, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                   ?? new AppConfig();
        }
        catch
        {
            return new AppConfig();
        }
    }

    public void Save(string path)
    {
        var raw = JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(path, raw + Environment.NewLine);
    }
}
