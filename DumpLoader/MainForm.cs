using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.IO.Ports;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace KapibaraLRS;

internal sealed class MainForm : Form
{
    private const string ConfigPath = "appsettings.json";
    private AppConfig _config = new();

    private readonly ToolTip _toolTip = new()
    {
        AutoPopDelay = 12000,
        InitialDelay = 300,
        ReshowDelay = 150,
        ShowAlways = true
    };

    private readonly TabControl _tabs = new()
    {
        Dock = DockStyle.Fill,
        Padding = new Point(16, 8),
        DrawMode = TabDrawMode.OwnerDrawFixed,
        SizeMode = TabSizeMode.Fixed,
        ItemSize = new Size(210, 34)
    };

    // Dump tab
    private readonly ComboBox _comPortCombo = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly Button _refreshPortsButton = new() { Text = "Обновить" };
    private readonly TextBox _dumpFileTextBox = new();
    private readonly Button _dumpBrowseButton = new() { Text = "Обзор" };
    private readonly TextBox _idsFileTextBox = new();
    private readonly Button _idsBrowseButton = new() { Text = "Обзор" };

    private readonly ProgressBar _dumpProgressBar = new() { Minimum = 0, Maximum = 100 };
    private readonly Label _dumpProgressLabel = new() { Text = "Прогресс: 0% (0/0)" };
    private readonly Label _dumpStatusLabel = new() { Text = "Статус: ожидание" };
    private readonly Button _dumpStartButton = new() { Text = "Старт" };
    private readonly Button _dumpStopButton = new() { Text = "Стоп", Enabled = false };
    private readonly TextBox _dumpLogTextBox = new()
    {
        Multiline = true,
        ReadOnly = true,
        ScrollBars = ScrollBars.Vertical,
        WordWrap = false
    };

    // Firmware tab
    private readonly ComboBox _fwComCombo = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly Button _fwRefreshPortsButton = new() { Text = "Обновить" };
    private readonly TextBox _fwFileTextBox = new();
    private readonly Button _fwBrowseButton = new() { Text = "Обзор" };
    private readonly TextBox _stm32CliPathTextBox = new();
    private readonly Button _stm32CliBrowseButton = new() { Text = "Обзор" };

    private readonly Label _fwStatusLabel = new() { Text = "Статус прошивки: ожидание" };
    private readonly ProgressBar _fwProgressBar = new() { Minimum = 0, Maximum = 100, Value = 0 };

    private readonly Label _fwDumpProgressLabel = new() { Text = "Dump: 0% (0/0)" };
    private readonly ProgressBar _fwDumpProgressBar = new() { Minimum = 0, Maximum = 100, Value = 0 };

    private readonly Button _fwStartLoopButton = new() { Text = "Прошить + Залить dump" };
    private readonly Button _fwStopLoopButton = new() { Text = "Стоп", Enabled = false };

    private readonly TextBox _fwLogTextBox = new()
    {
        Multiline = true,
        ReadOnly = true,
        ScrollBars = ScrollBars.Vertical,
        WordWrap = false
    };

    // Settings tab (your speed settings)
    private readonly NumericUpDown _baudRate = new() { Minimum = 9600, Maximum = 921600, Increment = 100, Value = 115200 };
    private readonly NumericUpDown _reconnectDelayMs = new() { Minimum = 20, Maximum = 10000, Value = 250 };
    private readonly NumericUpDown _commandDelayMs = new() { Minimum = 0, Maximum = 1000, Value = 3 };
    private readonly NumericUpDown _handshakeDelayMs = new() { Minimum = 0, Maximum = 10000, Value = 900 };
    private readonly NumericUpDown _responseTimeoutMs = new() { Minimum = 100, Maximum = 30000, Value = 3500 };
    private readonly NumericUpDown _mcuIdTimeoutMs = new() { Minimum = 100, Maximum = 30000, Value = 2500 };
    private readonly NumericUpDown _saveCooldownMs = new() { Minimum = 0, Maximum = 30000, Value = 5000 };
    private readonly NumericUpDown _postSaveIgnoreMs = new() { Minimum = 0, Maximum = 30000, Value = 2500 };
    private readonly NumericUpDown _batchAckEveryN = new() { Minimum = 0, Maximum = 500, Value = 15 };
    private readonly NumericUpDown _requiredDisconnectMs = new() { Minimum = 100, Maximum = 30000, Value = 3000 };
    private readonly NumericUpDown _cliEnterAttempts = new() { Minimum = 1, Maximum = 20, Value = 6 };
    private readonly NumericUpDown _cliEnterRetryMs = new() { Minimum = 50, Maximum = 5000, Value = 250 };

    private readonly CheckBox _dtrEnable = new() { Text = "Включить DTR" };
    private readonly CheckBox _rtsEnable = new() { Text = "Включить RTS" };
    private readonly CheckBox _waitPromptEach = new() { Text = "Ждать prompt после каждой команды" };
    private readonly CheckBox _showCommandLog = new() { Text = "Показывать команды в логе" };
    private readonly CheckBox _useMcuGuard = new() { Text = "Защита по MCU ID", Checked = true };
    private readonly CheckBox _requireMcuId = new() { Text = "Требовать MCU ID для заливки", Checked = true };
    private readonly CheckBox _useExit = new() { Text = "Отправлять exit", Checked = true };
    private readonly CheckBox _enableSave = new() { Text = "Отправлять save", Checked = true };

    private readonly Button _saveSettingsButton = new() { Text = "Сохранить настройки" };

    private CancellationTokenSource? _dumpCts;
    private CancellationTokenSource? _fwCts;

    private readonly Timer _statusPulseTimer = new() { Interval = 120 };
    private int _pulsePhase;
    private string _dumpStatusKey = "idle";
    private string _fwStatusKey = "idle";

    public MainForm()
    {
        Text = "Kapibara Betaflight Dump Loader";
        Width = 1080;
        Height = 760;
        MinimumSize = new Size(980, 700);
        StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Segoe UI", 10F, FontStyle.Regular, GraphicsUnit.Point);

        BuildUi();
        ApplyModernTheme();
        HookEvents();
        SetupVisualEffects();

        _config = AppConfig.Load(ConfigPath);
        ApplyConfigToUi(_config);
        RefreshPorts(_config.ComPort);
    }

    private void BuildUi()
    {
        
        var tabDump = new TabPage("Загрузка");
        var tabFw = new TabPage("Прошивка + dump");
        var tabSettings = new TabPage("Настройки");
        _tabs.TabPages.Add(tabDump);
        _tabs.TabPages.Add(tabFw);
        _tabs.TabPages.Add(tabSettings);
        Controls.Add(_tabs);

        // ---------------- Dump tab ----------------
        var dumpRoot = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(14) };
        dumpRoot.RowStyles.Add(new RowStyle(SizeType.Absolute, 180));
        dumpRoot.RowStyles.Add(new RowStyle(SizeType.Absolute, 110));
        dumpRoot.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var connectionGroup = new GroupBox { Text = "Подключение и файлы", Dock = DockStyle.Fill, Padding = new Padding(12) };
        var mainLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 4 };
        mainLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 130));
        mainLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        mainLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 130));
        mainLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 130));
        mainLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        mainLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        mainLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        mainLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 60));

        _comPortCombo.Dock = DockStyle.Fill;
        _dumpFileTextBox.Dock = DockStyle.Fill;
        _idsFileTextBox.Dock = DockStyle.Fill;
        _refreshPortsButton.Dock = DockStyle.Fill;
        _dumpBrowseButton.Dock = DockStyle.Fill;
        _idsBrowseButton.Dock = DockStyle.Fill;
        _dumpStartButton.Dock = DockStyle.Fill;
        _dumpStopButton.Dock = DockStyle.Fill;

        mainLayout.Controls.Add(new Label { Text = "COM-порт", AutoSize = true }, 0, 0);
        mainLayout.Controls.Add(_comPortCombo, 1, 0);
        mainLayout.Controls.Add(_refreshPortsButton, 2, 0);

        mainLayout.Controls.Add(new Label { Text = "Файл dump", AutoSize = true }, 0, 1);
        mainLayout.Controls.Add(_dumpFileTextBox, 1, 1);
        mainLayout.Controls.Add(_dumpBrowseButton, 2, 1);

        mainLayout.Controls.Add(new Label { Text = "Файл MCU IDs", AutoSize = true }, 0, 2);
        mainLayout.Controls.Add(_idsFileTextBox, 1, 2);
        mainLayout.Controls.Add(_idsBrowseButton, 2, 2);

        mainLayout.Controls.Add(_dumpStartButton, 2, 3);
        mainLayout.Controls.Add(_dumpStopButton, 3, 3);

        connectionGroup.Controls.Add(mainLayout);

        var progressGroup = new GroupBox { Text = "Прогресс", Dock = DockStyle.Fill, Padding = new Padding(12) };
        var progressLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3 };
        progressLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
        progressLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
        progressLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));

        _dumpProgressBar.Dock = DockStyle.Fill;
        _dumpProgressLabel.Dock = DockStyle.Fill;
        _dumpStatusLabel.Dock = DockStyle.Fill;
        _dumpProgressLabel.Font = new Font(Font, FontStyle.Bold);
        _dumpStatusLabel.ForeColor = Color.DimGray;

        progressLayout.Controls.Add(_dumpProgressLabel, 0, 0);
        progressLayout.Controls.Add(_dumpProgressBar, 0, 1);
        progressLayout.Controls.Add(_dumpStatusLabel, 0, 2);
        progressGroup.Controls.Add(progressLayout);

        var logGroup = new GroupBox { Text = "Живой лог (dump)", Dock = DockStyle.Fill, Padding = new Padding(12) };
        _dumpLogTextBox.Dock = DockStyle.Fill;
        _dumpLogTextBox.BackColor = Color.FromArgb(20, 20, 20);
        _dumpLogTextBox.ForeColor = Color.Gainsboro;
        _dumpLogTextBox.Font = new Font("Consolas", 10F, FontStyle.Regular, GraphicsUnit.Point);
        logGroup.Controls.Add(_dumpLogTextBox);

        dumpRoot.Controls.Add(connectionGroup, 0, 0);
        dumpRoot.Controls.Add(progressGroup, 0, 1);
        dumpRoot.Controls.Add(logGroup, 0, 2);
        tabDump.Controls.Add(dumpRoot);

        // ---------------- Firmware tab ----------------
        var fwRoot = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(14) };
        fwRoot.RowStyles.Add(new RowStyle(SizeType.Absolute, 220));
        fwRoot.RowStyles.Add(new RowStyle(SizeType.Absolute, 140));
        fwRoot.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var fwGroup = new GroupBox { Text = "Прошивка полетного контроллера", Dock = DockStyle.Fill, Padding = new Padding(12) };
        var fwLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 4 };
        fwLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 200));
        fwLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        fwLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 130));
        fwLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 170));
        fwLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        fwLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        fwLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        fwLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 60));

        _fwComCombo.Dock = DockStyle.Fill;
        _fwFileTextBox.Dock = DockStyle.Fill;
        _stm32CliPathTextBox.Dock = DockStyle.Fill;
        _fwRefreshPortsButton.Dock = DockStyle.Fill;
        _fwBrowseButton.Dock = DockStyle.Fill;
        _stm32CliBrowseButton.Dock = DockStyle.Fill;
        _fwStartLoopButton.Dock = DockStyle.Fill;
        _fwStopLoopButton.Dock = DockStyle.Fill;

        _fwStartLoopButton.BackColor = Color.FromArgb(0, 140, 90);
        _fwStartLoopButton.ForeColor = Color.White;
        _fwStartLoopButton.FlatStyle = FlatStyle.Flat;
        _fwStartLoopButton.FlatAppearance.BorderSize = 0;

        fwLayout.Controls.Add(new Label { Text = "COM-порт для FC", AutoSize = true }, 0, 0);
        fwLayout.Controls.Add(_fwComCombo, 1, 0);
        fwLayout.Controls.Add(_fwRefreshPortsButton, 2, 0);

        fwLayout.Controls.Add(new Label { Text = "Файл прошивки (.hex/.bin)", AutoSize = true }, 0, 1);
        fwLayout.Controls.Add(_fwFileTextBox, 1, 1);
        fwLayout.Controls.Add(_fwBrowseButton, 2, 1);

        fwLayout.Controls.Add(new Label { Text = "STM32 CLI", AutoSize = true }, 0, 2);
        fwLayout.Controls.Add(_stm32CliPathTextBox, 1, 2);
        fwLayout.Controls.Add(_stm32CliBrowseButton, 2, 2);

        fwLayout.Controls.Add(_fwStartLoopButton, 2, 3);
        fwLayout.Controls.Add(_fwStopLoopButton, 3, 3);

        fwGroup.Controls.Add(fwLayout);

        var fwStatusGroup = new GroupBox { Text = "Статус", Dock = DockStyle.Fill, Padding = new Padding(12) };
        var fwStatusLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4 };
        fwStatusLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
        fwStatusLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
        fwStatusLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
        fwStatusLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));

        _fwStatusLabel.Dock = DockStyle.Fill;
        _fwStatusLabel.Font = new Font(Font, FontStyle.Bold);
        _fwProgressBar.Dock = DockStyle.Fill;
        _fwDumpProgressLabel.Dock = DockStyle.Fill;
        _fwDumpProgressBar.Dock = DockStyle.Fill;

        fwStatusLayout.Controls.Add(_fwStatusLabel, 0, 0);
        fwStatusLayout.Controls.Add(_fwProgressBar, 0, 1);
        fwStatusLayout.Controls.Add(_fwDumpProgressLabel, 0, 2);
        fwStatusLayout.Controls.Add(_fwDumpProgressBar, 0, 3);
        fwStatusGroup.Controls.Add(fwStatusLayout);

        var fwLogGroup = new GroupBox { Text = "Живой лог (прошивка + dump)", Dock = DockStyle.Fill, Padding = new Padding(12) };
        _fwLogTextBox.Dock = DockStyle.Fill;
        _fwLogTextBox.BackColor = Color.FromArgb(20, 20, 20);
        _fwLogTextBox.ForeColor = Color.Gainsboro;
        _fwLogTextBox.Font = new Font("Consolas", 10F, FontStyle.Regular, GraphicsUnit.Point);
        fwLogGroup.Controls.Add(_fwLogTextBox);

        fwRoot.Controls.Add(fwGroup, 0, 0);
        fwRoot.Controls.Add(fwStatusGroup, 0, 1);
        fwRoot.Controls.Add(fwLogGroup, 0, 2);
        tabFw.Controls.Add(fwRoot);

        // ---------------- Settings tab ----------------
        var settingsRoot = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Padding = new Padding(14) };
        settingsRoot.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 58));
        settingsRoot.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42));

        var timingGroup = new GroupBox { Text = "Тайминги", Dock = DockStyle.Fill, Padding = new Padding(12) };
        var timingScroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
        var timingPanel = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 3, RowCount = 0 };
        timingPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        timingPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 24));
        timingPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 180));

        AddNumberSettingRow(timingPanel, "BaudRate", "Скорость COM-порта для работы с Betaflight CLI.", _baudRate);
        AddNumberSettingRow(timingPanel, "ReconnectDelayMs", "Пауза опроса порта при ожидании подключения/отключения.", _reconnectDelayMs);
        AddNumberSettingRow(timingPanel, "CommandDelayMs", "Задержка между CLI-командами в быстром режиме.", _commandDelayMs);
        AddNumberSettingRow(timingPanel, "HandShakeDelayMs", "Пауза после открытия порта перед входом в CLI.", _handshakeDelayMs);
        AddNumberSettingRow(timingPanel, "ResponseTimeoutMs", "Макс. время ожидания ответа/промпта CLI.", _responseTimeoutMs);
        AddNumberSettingRow(timingPanel, "McuIdCommandTimeoutMs", "Таймаут ожидания ответа на команду mcu_id.", _mcuIdTimeoutMs);
        AddNumberSettingRow(timingPanel, "SaveCooldownMs", "Фиксированная пауза после команды save.", _saveCooldownMs);
        AddNumberSettingRow(timingPanel, "PostSaveIgnoreDisconnectMs", "Игнорировать короткие disconnect после reboot на save.", _postSaveIgnoreMs);
        AddNumberSettingRow(timingPanel, "BatchAckEveryNCommands", "Каждые N команд ждать подтверждение prompt.", _batchAckEveryN);
        AddNumberSettingRow(timingPanel, "RequiredDisconnectMs", "Сколько порт должен отсутствовать для фиксации unplug.", _requiredDisconnectMs);
        AddNumberSettingRow(timingPanel, "CliEnterAttempts", "Количество попыток входа в Betaflight CLI.", _cliEnterAttempts);
        AddNumberSettingRow(timingPanel, "CliEnterRetryDelayMs", "Пауза между попытками входа в CLI.", _cliEnterRetryMs);

        timingScroll.Controls.Add(timingPanel);
        timingGroup.Controls.Add(timingScroll);

        var behaviorGroup = new GroupBox { Text = "Поведение", Dock = DockStyle.Fill, Padding = new Padding(12) };
        var behaviorPanel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 10 };
        behaviorPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        behaviorPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 24));
        for (var i = 0; i < 9; i++) behaviorPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
        behaviorPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 50));

        AddBoolSettingRow(behaviorPanel, 0, _dtrEnable, "Устанавливать линию DTR при открытом порте.");
        AddBoolSettingRow(behaviorPanel, 1, _rtsEnable, "Устанавливать линию RTS при открытом порте.");
        AddBoolSettingRow(behaviorPanel, 2, _waitPromptEach, "Ждать prompt после каждой команды (медленнее, но надежнее).");
        AddBoolSettingRow(behaviorPanel, 3, _showCommandLog, "Показывать отправляемые команды в логе.");
        AddBoolSettingRow(behaviorPanel, 4, _useMcuGuard, "Не заливать повторно уже известные MCU ID.");
        AddBoolSettingRow(behaviorPanel, 5, _requireMcuId, "Блокировать заливку, если MCU ID не удалось прочитать.");
        AddBoolSettingRow(behaviorPanel, 6, _useExit, "Отправлять команду exit после загрузки дампа.");
        AddBoolSettingRow(behaviorPanel, 7, _enableSave, "Отправлять команду save после загрузки дампа.");

        _saveSettingsButton.Anchor = AnchorStyles.Left;
        behaviorPanel.Controls.Add(_saveSettingsButton, 0, 9);
        behaviorGroup.Controls.Add(behaviorPanel);

        settingsRoot.Controls.Add(timingGroup, 0, 0);
        settingsRoot.Controls.Add(behaviorGroup, 1, 0);
        tabSettings.Controls.Add(settingsRoot);

        _toolTip.SetToolTip(_stm32CliPathTextBox, @"Полный путь к STM32_Programmer_CLI.exe. Пример: C:\Program Files\STMicroelectronics\STM32Cube\STM32CubeProgrammer\bin\STM32_Programmer_CLI.exe");
    }

    private void AddNumberSettingRow(TableLayoutPanel parent, string title, string hint, NumericUpDown control)
    {
        var row = parent.RowCount++;
        parent.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));

        var label = new Label
        {
            Text = title,
            AutoSize = false,
            TextAlign = ContentAlignment.MiddleLeft,
            Dock = DockStyle.Fill,
            AutoEllipsis = true
        };

        control.Dock = DockStyle.Fill;
        var help = CreateHelpLabel(hint);

        parent.Controls.Add(label, 0, row);
        parent.Controls.Add(help, 1, row);
        parent.Controls.Add(control, 2, row);
    }

    private void AddBoolSettingRow(TableLayoutPanel parent, int row, CheckBox checkBox, string hint)
    {
        checkBox.AutoSize = true;
        checkBox.Anchor = AnchorStyles.Left;
        checkBox.Margin = new Padding(0, 6, 0, 0);

        var help = CreateHelpLabel(hint);

        parent.Controls.Add(checkBox, 0, row);
        parent.Controls.Add(help, 1, row);
    }

    private Label CreateHelpLabel(string hint)
    {
        var help = new Label
        {
            Text = "?",
            AutoSize = false,
            Width = 20,
            Height = 20,
            TextAlign = ContentAlignment.MiddleCenter,
            ForeColor = Color.White,
            BackColor = Color.FromArgb(33, 150, 243),
            Margin = new Padding(2, 7, 2, 0),
            Cursor = Cursors.Help
        };

        _toolTip.SetToolTip(help, hint);
        return help;
    }

    private void ApplyModernTheme()
    {
        BackColor = Color.FromArgb(14, 22, 38);
        foreach (Control control in Controls) ApplyThemeRecursive(control);
    }

    private void ApplyThemeRecursive(Control control)
    {
        if (control is TabPage tabPage)
        {
            tabPage.BackColor = Color.FromArgb(21, 32, 50);
            tabPage.ForeColor = Color.FromArgb(225, 234, 248);
        }

        if (control is GroupBox group)
        {
            group.ForeColor = Color.FromArgb(220, 229, 244);
            group.BackColor = Color.FromArgb(21, 32, 50);
        }

        if (control is Button button && button != _fwStartLoopButton)
        {
            button.FlatStyle = FlatStyle.Flat;
            button.FlatAppearance.BorderColor = Color.FromArgb(62, 86, 118);
            button.ForeColor = Color.FromArgb(230, 236, 247);
            button.BackColor = Color.FromArgb(33, 50, 77);
        }

        if (control is Label label)
            label.ForeColor = Color.FromArgb(215, 225, 240);

        if (control is Panel or TableLayoutPanel)
            control.BackColor = Color.FromArgb(21, 32, 50);

        if (control is CheckBox checkBox)
        {
            checkBox.ForeColor = Color.FromArgb(215, 225, 240);
            checkBox.BackColor = Color.FromArgb(21, 32, 50);
        }

        if (control is TextBox textBox && textBox != _dumpLogTextBox && textBox != _fwLogTextBox)
        {
            textBox.BackColor = Color.FromArgb(16, 26, 41);
            textBox.ForeColor = Color.FromArgb(224, 232, 245);
            textBox.BorderStyle = BorderStyle.FixedSingle;
        }

        if (control is ComboBox comboBox)
        {
            comboBox.BackColor = Color.FromArgb(16, 26, 41);
            comboBox.ForeColor = Color.FromArgb(224, 232, 245);
        }

        if (control is NumericUpDown num)
        {
            num.BackColor = Color.FromArgb(16, 26, 41);
            num.ForeColor = Color.FromArgb(224, 232, 245);
        }

        foreach (Control child in control.Controls) ApplyThemeRecursive(child);
    }

    private void SetupVisualEffects()
    {
        DoubleBuffered = true;
        _statusPulseTimer.Tick += (_, _) =>
        {
            _pulsePhase = (_pulsePhase + 1) % 40;
            ApplyStatusVisuals();
        };
        _statusPulseTimer.Start();

        FormClosing += (_, _) => _statusPulseTimer.Stop();
        Paint += (_, e) => DrawBackground(e.Graphics);
        _tabs.DrawItem += DrawTabHeader;

        SetDumpStatusVisual("ожидание");
        SetFirmwareStatusVisual("ожидание");
    }

    private void DrawBackground(Graphics g)
    {
        using var brush = new LinearGradientBrush(ClientRectangle,
            Color.FromArgb(14, 22, 38),
            Color.FromArgb(24, 36, 58),
            LinearGradientMode.ForwardDiagonal);
        g.FillRectangle(brush, ClientRectangle);
    }

    private void DrawTabHeader(object? sender, DrawItemEventArgs e)
    {
        var tab = _tabs.TabPages[e.Index];
        var selected = (e.State & DrawItemState.Selected) == DrawItemState.Selected;

        var back = selected ? Color.FromArgb(42, 66, 102) : Color.FromArgb(25, 39, 62);
        var border = selected ? Color.FromArgb(92, 145, 214) : Color.FromArgb(51, 73, 108);
        using var backBrush = new SolidBrush(back);
        using var borderPen = new Pen(border);
        using var textBrush = new SolidBrush(Color.FromArgb(228, 236, 248));

        var r = e.Bounds;
        r.Inflate(-2, -2);
        e.Graphics.FillRectangle(backBrush, r);
        e.Graphics.DrawRectangle(borderPen, r);

        var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        e.Graphics.DrawString(tab.Text, Font, textBrush, r, sf);
    }

    private void SetDumpStatusVisual(string status)
    {
        _dumpStatusLabel.Text = $"Статус: {status}";
        _dumpStatusKey = MapStatusToKey(status);
        ApplyStatusVisuals();
    }

    private void SetFirmwareStatusVisual(string status)
    {
        _fwStatusLabel.Text = $"Статус прошивки: {status}";
        _fwStatusKey = MapStatusToKey(status);
        ApplyStatusVisuals();
    }

    private void ApplyStatusVisuals()
    {
        _dumpStatusLabel.ForeColor = PulseColor(GetStatusBaseColor(_dumpStatusKey), _dumpStatusKey == "active");
        _fwStatusLabel.ForeColor = PulseColor(GetStatusBaseColor(_fwStatusKey), _fwStatusKey == "active");
        _fwStartLoopButton.BackColor = PulseColor(Color.FromArgb(0, 170, 110), _fwStatusKey == "active");
    }

    private Color PulseColor(Color baseColor, bool animated)
    {
        if (!animated) return baseColor;

        var shift = 22 - Math.Abs(20 - _pulsePhase);
        int Clamp(int v) => Math.Max(0, Math.Min(255, v));
        return Color.FromArgb(
            Clamp(baseColor.R + shift),
            Clamp(baseColor.G + shift),
            Clamp(baseColor.B + shift));
    }

    private static Color GetStatusBaseColor(string key) => key switch
    {
        "active" => Color.FromArgb(80, 200, 255),
        "success" => Color.FromArgb(122, 255, 175),
        "error" => Color.FromArgb(255, 134, 134),
        _ => Color.FromArgb(175, 188, 204)
    };

    private static string MapStatusToKey(string raw)
    {
        var s = raw?.Trim().ToLowerInvariant() ?? string.Empty;
        if (s.Contains("error") || s.Contains("ошиб")) return "error";
        if (s.Contains("done") || s.Contains("готов") || s.Contains("останов")) return "success";
        if (s.Contains("upload") || s.Contains("работ") || s.Contains("ожид") || s.Contains("прошив") || s.Contains("dump")) return "active";
        return "idle";
    }

    private void HookEvents()
    {
        _refreshPortsButton.Click += (_, _) => RefreshPorts(_comPortCombo.Text);
        _fwRefreshPortsButton.Click += (_, _) => RefreshPorts(_fwComCombo.Text, _fwComCombo);

        _dumpBrowseButton.Click += (_, _) => BrowseFile(_dumpFileTextBox, "Dump files|*.txt|All files|*.*");
        _idsBrowseButton.Click += (_, _) => BrowseFile(_idsFileTextBox, "Text files|*.txt|All files|*.*");
        _fwBrowseButton.Click += (_, _) => BrowseFile(_fwFileTextBox, "Firmware files|*.hex;*.bin|All files|*.*");
        _stm32CliBrowseButton.Click += (_, _) => BrowseFile(_stm32CliPathTextBox, "Executable|*.exe|All files|*.*");

        _saveSettingsButton.Click += (_, _) => SaveSettings();

        _dumpStartButton.Click += async (_, _) => await StartDumpLoopAsync();
        _dumpStopButton.Click += (_, _) => StopAll();

        _fwStartLoopButton.Click += async (_, _) => await StartFirmwareLoopAsync();
        _fwStopLoopButton.Click += (_, _) => StopAll();

        FormClosing += (_, _) => StopAll();
    }

    private async Task StartDumpLoopAsync()
    {
        try
        {
            StopAll();
            _config = ReadConfigFromUi();
            _config.Save(ConfigPath);

            var dumpCommands = await LoadDumpCommandsAsync(_config.DumpFile);

            _dumpStartButton.Enabled = false;
            _dumpStopButton.Enabled = true;
            SetDumpStatusVisual("работа");
            _dumpCts = new CancellationTokenSource();

            var service = new UploaderService(_config, dumpCommands);
            service.Log += AppendDumpLog;
            service.Progress += UpdateDumpProgress;
            service.Status += s => BeginInvoke(() => SetDumpStatusVisual(s));

            _ = Task.Run(async () =>
            {
                await service.RunAsync(_dumpCts.Token);
                BeginInvoke(() =>
                {
                    SetDumpStatusVisual("остановлено");
                    _dumpStartButton.Enabled = true;
                    _dumpStopButton.Enabled = false;
                });
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "Ошибка", MessageBoxButtons.OK, MessageBoxIcon.Error);
            _dumpStartButton.Enabled = true;
            _dumpStopButton.Enabled = false;
        }
    }

    private async Task StartFirmwareLoopAsync()
    {
        try
        {
            StopAll();
            _config = ReadConfigFromUi();
            _config.Save(ConfigPath);

            var dumpCommands = await LoadDumpCommandsAsync(_config.DumpFile);

            _fwStartLoopButton.Enabled = false;
            _fwStopLoopButton.Enabled = true;
            _fwCts = new CancellationTokenSource();

            var svc = new FirmwareAndDumpService(
                getConfig: () => ReadConfigFromUi(),
                getDumpCommands: () => dumpCommands,
                log: AppendFwLog,
                dumpProgress: UpdateFwDumpProgress,
                firmwareStatus: s => BeginInvoke(() => SetFirmwareStatusVisual(s)),
                firmwarePercent: p => BeginInvoke(() => _fwProgressBar.Value = Math.Clamp(p, 0, 100))
            );

            _ = Task.Run(async () =>
            {
                try { await svc.RunLoopAsync(_fwCts.Token); }
                catch (OperationCanceledException) { }
                catch (Exception ex)
                {
                    BeginInvoke(() => MessageBox.Show(ex.Message, "Ошибка режима 'Прошивка + dump'", MessageBoxButtons.OK, MessageBoxIcon.Error));
                }
                finally
                {
                    BeginInvoke(() =>
                    {
                        _fwStartLoopButton.Enabled = true;
                        _fwStopLoopButton.Enabled = false;
                        SetFirmwareStatusVisual("остановлено");
                        _fwProgressBar.Value = 0;
                    });
                }
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "Ошибка режима 'Прошивка + dump'", MessageBoxButtons.OK, MessageBoxIcon.Error);
            _fwStartLoopButton.Enabled = true;
            _fwStopLoopButton.Enabled = false;
        }
    }

    private void StopAll()
    {
        try { _dumpCts?.Cancel(); } catch { }
        try { _fwCts?.Cancel(); } catch { }
        _dumpCts?.Dispose();
        _fwCts?.Dispose();
        _dumpCts = null;
        _fwCts = null;
    }

    private async Task<IReadOnlyList<string>> LoadDumpCommandsAsync(string dumpFile)
    {
        var dumpPath = ResolvePath(dumpFile);
        if (!File.Exists(dumpPath))
            throw new FileNotFoundException($"Dump file not found: {dumpPath}");

        var list = (await File.ReadAllLinesAsync(dumpPath))
            .Select(line => line.Trim())
            .Where(line => !string.IsNullOrWhiteSpace(line) && !line.StartsWith('#'))
            .Where(line => !string.Equals(line, "exit", StringComparison.OrdinalIgnoreCase))
            .Where(line => !string.Equals(line, "save", StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (list.Count == 0)
            throw new InvalidOperationException("Dump file has no commands.");

        return list;
    }

    private void SaveSettings()
    {
        _config = ReadConfigFromUi();
        _config.Save(ConfigPath);
        AppendDumpLog("[INFO] Настройки сохранены.");
        AppendFwLog("[INFO] Настройки сохранены.");
    }

    private AppConfig ReadConfigFromUi() => new()
    {
        ComPort = _comPortCombo.Text,
        DumpFile = _dumpFileTextBox.Text,
        FlashedIdsFile = _idsFileTextBox.Text,

        FirmwareFile = _fwFileTextBox.Text,
        FirmwareComPort = _fwComCombo.Text,
        Stm32ProgrammerCliPath = _stm32CliPathTextBox.Text,

        BaudRate = (int)_baudRate.Value,
        ReconnectDelayMs = (int)_reconnectDelayMs.Value,
        CommandDelayMs = (int)_commandDelayMs.Value,
        HandShakeDelayMs = (int)_handshakeDelayMs.Value,
        ResponseTimeoutMs = (int)_responseTimeoutMs.Value,
        McuIdCommandTimeoutMs = (int)_mcuIdTimeoutMs.Value,
        SaveCooldownMs = (int)_saveCooldownMs.Value,
        PostSaveIgnoreDisconnectMs = (int)_postSaveIgnoreMs.Value,
        BatchAckEveryNCommands = (int)_batchAckEveryN.Value,
        RequiredDisconnectMs = (int)_requiredDisconnectMs.Value,
        CliEnterAttempts = (int)_cliEnterAttempts.Value,
        CliEnterRetryDelayMs = (int)_cliEnterRetryMs.Value,

        FirmwarePortDisappearTimeoutMs = _config.FirmwarePortDisappearTimeoutMs,
        FirmwarePortReturnTimeoutMs = _config.FirmwarePortReturnTimeoutMs,
        FirmwarePass1Connection = _config.FirmwarePass1Connection,
        FirmwarePass2Connection = _config.FirmwarePass2Connection,

        DtrEnable = _dtrEnable.Checked,
        RtsEnable = _rtsEnable.Checked,
        WaitForPromptEachCommand = _waitPromptEach.Checked,
        ShowCommandLog = _showCommandLog.Checked,
        UseMcuIdGuard = _useMcuGuard.Checked,
        RequireMcuIdForUpload = _requireMcuId.Checked,
        UseExitCommand = _useExit.Checked,
        EnableSaveCommand = _enableSave.Checked
    };

    private void ApplyConfigToUi(AppConfig cfg)
    {
        _dumpFileTextBox.Text = cfg.DumpFile;
        _idsFileTextBox.Text = cfg.FlashedIdsFile;

        _fwFileTextBox.Text = cfg.FirmwareFile;
        _stm32CliPathTextBox.Text = cfg.Stm32ProgrammerCliPath;

        _baudRate.Value = cfg.BaudRate;
        _reconnectDelayMs.Value = cfg.ReconnectDelayMs;
        _commandDelayMs.Value = cfg.CommandDelayMs;
        _handshakeDelayMs.Value = cfg.HandShakeDelayMs;
        _responseTimeoutMs.Value = cfg.ResponseTimeoutMs;
        _mcuIdTimeoutMs.Value = cfg.McuIdCommandTimeoutMs;
        _saveCooldownMs.Value = cfg.SaveCooldownMs;
        _postSaveIgnoreMs.Value = cfg.PostSaveIgnoreDisconnectMs;
        _batchAckEveryN.Value = cfg.BatchAckEveryNCommands;
        _requiredDisconnectMs.Value = cfg.RequiredDisconnectMs;
        _cliEnterAttempts.Value = cfg.CliEnterAttempts;
        _cliEnterRetryMs.Value = cfg.CliEnterRetryDelayMs;

        _dtrEnable.Checked = cfg.DtrEnable;
        _rtsEnable.Checked = cfg.RtsEnable;
        _waitPromptEach.Checked = cfg.WaitForPromptEachCommand;
        _showCommandLog.Checked = cfg.ShowCommandLog;
        _useMcuGuard.Checked = cfg.UseMcuIdGuard;
        _requireMcuId.Checked = cfg.RequireMcuIdForUpload;
        _useExit.Checked = cfg.UseExitCommand;
        _enableSave.Checked = cfg.EnableSaveCommand;

        _comPortCombo.Text = cfg.ComPort;
        _fwComCombo.Text = string.IsNullOrWhiteSpace(cfg.FirmwareComPort) ? cfg.ComPort : cfg.FirmwareComPort;
    }

    private void RefreshPorts(string? preferred)
    {
        RefreshPorts(preferred, _comPortCombo);
        var firmwarePreferred = string.IsNullOrWhiteSpace(_fwComCombo.Text) ? preferred : _fwComCombo.Text;
        RefreshPorts(firmwarePreferred, _fwComCombo);
    }

    private static void RefreshPorts(string? preferred, ComboBox target)
    {
        var ports = SerialPort.GetPortNames().OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray();
        target.Items.Clear();
        target.Items.AddRange(ports.Cast<object>().ToArray());

        if (!string.IsNullOrWhiteSpace(preferred) && ports.Contains(preferred, StringComparer.OrdinalIgnoreCase))
            target.SelectedItem = ports.First(p => p.Equals(preferred, StringComparison.OrdinalIgnoreCase));
        else if (ports.Length > 0)
            target.SelectedIndex = 0;
    }

    private static void BrowseFile(TextBox target, string filter)
    {
        using var dlg = new OpenFileDialog { Filter = filter, FileName = target.Text };
        if (dlg.ShowDialog() == DialogResult.OK)
            target.Text = dlg.FileName;
    }

    private void AppendDumpLog(string text)
    {
        if (InvokeRequired) { BeginInvoke(() => AppendDumpLog(text)); return; }
        _dumpLogTextBox.AppendText(text + Environment.NewLine);
    }

    private void AppendFwLog(string text)
    {
        if (InvokeRequired) { BeginInvoke(() => AppendFwLog(text)); return; }
        _fwLogTextBox.AppendText(text + Environment.NewLine);
    }

    private void UpdateDumpProgress(int done, int total)
    {
        if (InvokeRequired) { BeginInvoke(() => UpdateDumpProgress(done, total)); return; }
        var percent = total == 0 ? 0 : (int)Math.Round(done * 100.0 / total);
        percent = Math.Clamp(percent, 0, 100);
        _dumpProgressBar.Value = percent;
        _dumpProgressLabel.Text = $"Прогресс: {percent}% ({done}/{total})";
    }

    private void UpdateFwDumpProgress(int done, int total)
    {
        if (InvokeRequired) { BeginInvoke(() => UpdateFwDumpProgress(done, total)); return; }
        var percent = total == 0 ? 0 : (int)Math.Round(done * 100.0 / total);
        percent = Math.Clamp(percent, 0, 100);
        _fwDumpProgressBar.Value = percent;
        _fwDumpProgressLabel.Text = $"Dump: {percent}% ({done}/{total})";
    }

    private static string ResolvePath(string path) =>
        Path.IsPathRooted(path) ? path : Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, path));
}
