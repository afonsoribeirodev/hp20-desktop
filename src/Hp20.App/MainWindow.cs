using System.Text;
using Gtk;
using Hp20.Core;
using static Hp20.App.Text;

namespace Hp20.App;

internal sealed class MainWindow : Window
{
    private static readonly string[] PresetNames = ["T1", "T2", "T3", "T4"];
    private static readonly string[] RepairNames = ["Debond", "Delam", "LAM", "Reballing"];
    private static readonly string[] StageNames =
    [
        T("Preheat", "Pré-aquecimento"), T("Soak", "Estabilização"), T("Reflow", "Refusão"), T("Cooling", "Arrefecimento"),
    ];

    private readonly IBluetooth _bluetooth;
    private readonly string _settingsPath;
    private readonly AppSettings _saved;
    private readonly History _history = new();
    private readonly TargetAlarm _alarm = new();
    private readonly Dictionary<string, DiscoveredDevice> _devices = [];

    private Hp20Client? _client;
    private CancellationTokenSource? _scan;
    private Status? _status;
    private bool _connecting;
    // Connect without asking when the last HP20 shows up: at start and after losing it, not after a manual disconnect.
    private bool _autoConnect = true;

    private readonly ComboBoxText _deviceList = new() { Hexpand = true };
    private readonly Button _scanButton = new(T("Scan", "Procurar"));
    private readonly Button _connectButton = new(T("Connect", "Ligar"));
    private readonly Label _message = new() { Xalign = 0, Ellipsize = Pango.EllipsizeMode.End };

    private readonly Label _temperature = new() { Xalign = 0.5f };
    private readonly Label _target = Value(), _power = Value(), _timer = Value(), _mode = Value(),
        _supply = Value(), _fan = Value(), _platform = Value();
    private readonly Button[] _presetButtons = [.. PresetNames.Select(n => new Button(n))];
    private readonly SpinButton _targetSpin = Spin(Limits.Temperature(false));
    private readonly Button _targetButton = new(T("Set", "Aplicar"));
    private readonly Chart _chart;
    private readonly InfoBar _alert = new() { ShowCloseButton = true, NoShowAll = true };
    private readonly Label _alertText = new() { Xalign = 0, Wrap = true };
    private readonly CheckButton _soundCheck = new(T("Warn at target", "Avisar no alvo")) { Active = true };

    private readonly Label[] _presetLabels = [.. PresetNames.Select(n => new Label(n) { Xalign = 0 })];
    private readonly SpinButton[] _presetSpins = [.. PresetNames.Select(_ => Spin(Limits.Temperature(false)))];
    private readonly Button[] _presetWrite = [.. PresetNames.Select(_ => new Button(T("Write", "Gravar")))];
    private readonly SpinButton[] _reflowTemperature = [.. StageNames.Select((_, i) => Spin(Limits.ReflowTemperature(i, false)))];
    private readonly SpinButton[] _reflowSeconds = [.. StageNames.Select((_, i) => Spin(Limits.ReflowSeconds(i)))];
    private readonly Label[] _units = [.. Enumerable.Range(0, 9).Select(_ => new Label("°C"))];
    private readonly ComboBoxText _profileList = ComboBoxText.NewWithEntry();
    private readonly Entry _name = new() { MaxLength = Limits.NameLength, WidthChars = 10 };
    private readonly Label _version = new("-") { Xalign = 0, Selectable = true };
    private readonly Widget _settings;

    public MainWindow(IBluetooth bluetooth, string settingsPath) : base("HP20 Desktop")
    {
        _bluetooth = bluetooth;
        _settingsPath = settingsPath;
        _saved = AppSettings.Load(settingsPath);
        _chart = new Chart(_history);
        SetDefaultSize(900, 560);
        DeleteEvent += async (_, e) =>
        {
            e.RetVal = true;
            Hide();
            _scan?.Cancel();
            await DisconnectAsync("");
            Application.Quit();
        };

        _settings = BuildSettings();
        var tabs = new Notebook();
        tabs.AppendPage(BuildMonitor(), new Label("Monitor"));
        tabs.AppendPage(_settings, new Label(T("Settings", "Definições")));

        var root = new Box(Orientation.Vertical, 8) { BorderWidth = 8 };
        root.PackStart(BuildConnection(), false, false, 0);
        root.PackStart(_alert, false, false, 0);
        root.PackStart(tabs, true, true, 0);
        root.PackStart(_message, false, false, 0);
        Add(root);

        _alertText.Show();
        ((Box)_alert.ContentArea).PackStart(_alertText, true, true, 0);
        _alert.Respond += (_, _) => HideAlert();
        // The fourth preset only exists in repair mode, so it stays hidden until then.
        foreach (var widget in FourthPreset)
            widget.NoShowAll = true;

        ShowStatus(null);
        UpdateConnection();
        _ = ScanAsync();
    }

    // ---- Layout ----

    private Box BuildConnection()
    {
        var row = new Box(Orientation.Horizontal, 6);
        row.PackStart(new Label(T("Device:", "Dispositivo:")), false, false, 0);
        row.PackStart(_deviceList, true, true, 0);
        row.PackStart(_scanButton, false, false, 0);
        row.PackStart(_connectButton, false, false, 0);
        _deviceList.Changed += (_, _) => UpdateConnection();
        _scanButton.Clicked += (_, _) =>
        {
            if (_scan != null) _scan.Cancel();
            else _ = ScanAsync();
        };
        _connectButton.Clicked += async (_, _) =>
        {
            _autoConnect = false;
            if (_client != null) await DisconnectAsync(T("Disconnected.", "Ligação terminada."));
            else await ConnectAsync();
        };
        return row;
    }

    private Box BuildMonitor()
    {
        var readings = new Grid { RowSpacing = 4, ColumnSpacing = 16, BorderWidth = 8 };
        readings.Attach(_temperature, 0, 0, 2, 1);
        _temperature.Hexpand = true;
        (string, Label)[] rows =
        [
            (T("Target", "Alvo"), _target), (T("Heating power", "Potência"), _power), (T("Time", "Tempo"), _timer),
            (T("Mode", "Modo"), _mode), (T("Supply", "Fonte"), _supply),
            (T("Fan", "Ventoinha"), _fan), (T("Plate", "Placa"), _platform),
        ];
        for (var i = 0; i < rows.Length; i++)
        {
            readings.Attach(new Label(rows[i].Item1) { Xalign = 0 }, 0, i + 1, 1, 1);
            readings.Attach(rows[i].Item2, 1, i + 1, 1, 1);
        }

        var presets = new Grid { RowSpacing = 6, ColumnSpacing = 6, BorderWidth = 8, ColumnHomogeneous = true };
        for (var i = 0; i < 4; i++)
        {
            var index = i;
            _presetButtons[i].Clicked += async (_, _) => await SelectPresetAsync(index);
            presets.Attach(_presetButtons[i], i % 3, i / 3, i < 3 ? 1 : 3, 1);
        }

        var target = new Box(Orientation.Horizontal, 6) { BorderWidth = 8 };
        target.PackStart(_targetSpin, true, true, 0);
        target.PackStart(_units[8], false, false, 0);
        target.PackStart(_targetButton, false, false, 0);
        _targetButton.Clicked += async (_, _) => await SendAsync(async (client, status) =>
        {
            await client.SetTargetAsync(_targetSpin.ValueAsInt, status.Fahrenheit);
            return T("Target sent.", "Alvo enviado.");
        });

        var side = new Box(Orientation.Vertical, 8);
        side.PackStart(Framed(T("Readings", "Leituras"), readings), false, false, 0);
        side.PackStart(Framed(T("Presets", "Predefinições"), presets), false, false, 0);
        side.PackStart(Framed(T("Current target", "Alvo atual"), target), false, false, 0);
        side.PackStart(new Label(T("To turn the heater off, use the HP20 itself.",
            "Para desligar o aquecimento, usa o próprio HP20.")) { Xalign = 0, Wrap = true, MaxWidthChars = 30 }, false, false, 0);

        var showPower = new CheckButton(T("Show power", "Mostrar potência")) { Active = true };
        showPower.Toggled += (_, _) => { _chart.ShowPower = showPower.Active; _chart.QueueDraw(); };

        var window = new ComboBoxText();
        foreach (var (seconds, label) in new[] { (60, "1 min"), (300, "5 min"), (900, "15 min"), (0, T("All", "Tudo")) })
            window.Append(seconds.ToString(), label);
        window.ActiveId = _chart.VisibleSeconds.ToString();
        window.Changed += (_, _) => { _chart.VisibleSeconds = int.Parse(window.ActiveId); _chart.QueueDraw(); };

        var clear = new Button(T("Clear", "Limpar"));
        clear.Clicked += (_, _) => { _history.Clear(); _chart.QueueDraw(); };
        var export = new Button(T("Export CSV…", "Exportar CSV…"));
        export.Clicked += (_, _) => ExportCsv();

        var tools = new Box(Orientation.Horizontal, 6);
        foreach (var w in new Widget[] { window, showPower, _soundCheck })
            tools.PackStart(w, false, false, 0);
        foreach (var w in new Widget[] { export, clear })
            tools.PackEnd(w, false, false, 0);

        var graph = new Box(Orientation.Vertical, 6);
        graph.PackStart(_chart, true, true, 0);
        graph.PackStart(tools, false, false, 0);

        var page = new Box(Orientation.Horizontal, 12) { BorderWidth = 8 };
        page.PackStart(side, false, false, 0);
        page.PackStart(graph, true, true, 0);
        return page;
    }

    private Widget BuildSettings()
    {
        var presets = NewTable();
        for (var i = 0; i < 4; i++)
        {
            var index = i;
            presets.Attach(_presetLabels[i], 0, i, 1, 1);
            presets.Attach(_presetSpins[i], 1, i, 1, 1);
            presets.Attach(_units[i], 2, i, 1, 1);
            presets.Attach(_presetWrite[i], 3, i, 1, 1);
            _presetWrite[i].Clicked += async (_, _) => await WritePresetAsync(index);
        }

        var reflow = NewTable();
        reflow.Attach(new Label(T("Temperature", "Temperatura")), 1, 0, 2, 1);
        reflow.Attach(new Label(T("Time", "Tempo")), 3, 0, 2, 1);
        for (var i = 0; i < 4; i++)
        {
            reflow.Attach(new Label(StageNames[i]) { Xalign = 0 }, 0, i + 1, 1, 1);
            reflow.Attach(_reflowTemperature[i], 1, i + 1, 1, 1);
            reflow.Attach(_units[i + 4], 2, i + 1, 1, 1);
            reflow.Attach(_reflowSeconds[i], 3, i + 1, 1, 1);
            reflow.Attach(new Label("s"), 4, i + 1, 1, 1);
        }
        var read = new Button(T("Read", "Ler"));
        var write = new Button(T("Write", "Gravar"));
        read.Clicked += async (_, _) => await SendAsync(async (client, status) =>
            await LoadReflowAsync(client, status) ?? T("Reflow profile read.", "Perfil de refusão lido."));
        write.Clicked += async (_, _) => await WriteReflowAsync();
        var buttons = new Box(Orientation.Horizontal, 6) { Halign = Align.End };
        buttons.PackStart(read, false, false, 0);
        buttons.PackStart(write, false, false, 0);
        reflow.Attach(buttons, 0, 5, 5, 1);
        reflow.Attach(BuildProfiles(), 0, 6, 5, 1);

        var device = NewTable();
        var rename = new Button(T("Write", "Gravar"));
        rename.Clicked += async (_, _) => await SendAsync(async (client, _) =>
        {
            await client.SetNameAsync(_name.Text);
            return T("Name written.", "Nome gravado.");
        });
        device.Attach(new Label(T("Bluetooth name", "Nome Bluetooth")) { Xalign = 0 }, 0, 0, 1, 1);
        device.Attach(_name, 1, 0, 1, 1);
        device.Attach(rename, 2, 0, 1, 1);
        device.Attach(new Label(T("Version", "Versão")) { Xalign = 0 }, 0, 1, 1, 1);
        device.Attach(_version, 1, 1, 2, 1);

        var left = new Box(Orientation.Vertical, 8);
        left.PackStart(Framed(T("Preset temperatures", "Temperaturas predefinidas"), presets), false, false, 0);
        left.PackStart(Framed(T("Device", "Dispositivo"), device), false, false, 0);
        var page = new Box(Orientation.Horizontal, 12) { BorderWidth = 8 };
        page.PackStart(left, false, false, 0);
        var right = new Box(Orientation.Vertical, 0);
        right.PackStart(Framed(T("Reflow profile", "Perfil de refusão"), reflow), false, false, 0);
        page.PackStart(right, false, false, 0);
        return page;
    }

    private Box BuildProfiles()
    {
        var save = new Button(T("Save", "Guardar"));
        var delete = new Button(T("Delete", "Apagar"));
        _profileList.Changed += (_, _) =>
        {
            // Typing a new name also raises this event, but then nothing is selected.
            if (_profileList.Active >= 0 && _status is { } status &&
                _saved.Profiles.TryGetValue(_profileList.ActiveText, out var profile))
            {
                FillReflow(profile.In(status.Fahrenheit), status.Fahrenheit);
                _message.Text = T("Profile loaded. Press Write to send it to the HP20.",
                    "Perfil carregado. Carrega em Gravar para o enviar para o HP20.");
            }
        };
        save.Clicked += (_, _) =>
        {
            var name = _profileList.Entry.Text.Trim();
            if (name.Length == 0 || _status is not { } status)
            {
                _message.Text = T("Type a name for the profile first.", "Escreve primeiro um nome para o perfil.");
                return;
            }
            if (_saved.Profiles.ContainsKey(name) && !Confirm(T($"Replace the profile \"{name}\"?", $"Substituir o perfil \"{name}\"?")))
                return;
            _saved.Profiles[name] = new SavedProfile(status.Fahrenheit, [.. ReflowFromTable().Stages]);
            SaveSettings(T("Profile saved on this computer.", "Perfil guardado neste computador."));
            RefreshProfiles(name);
        };
        delete.Clicked += (_, _) =>
        {
            var name = _profileList.Entry.Text.Trim();
            if (!_saved.Profiles.ContainsKey(name) || !Confirm(T($"Delete the profile \"{name}\"?", $"Apagar o perfil \"{name}\"?")))
                return;
            _saved.Profiles.Remove(name);
            SaveSettings(T("Profile deleted.", "Perfil apagado."));
            RefreshProfiles("");
        };
        RefreshProfiles("");

        var row = new Box(Orientation.Horizontal, 6);
        row.PackStart(new Label(T("On this PC:", "Neste PC:")), false, false, 0);
        row.PackStart(_profileList, true, true, 0);
        row.PackStart(save, false, false, 0);
        row.PackStart(delete, false, false, 0);
        return row;
    }

    private void RefreshProfiles(string name)
    {
        _profileList.RemoveAll();
        foreach (var known in _saved.Profiles.Keys)
            _profileList.AppendText(known);
        _profileList.Entry.Text = name;
    }

    private void SaveSettings(string done)
    {
        try
        {
            _saved.Save(_settingsPath);
            if (done.Length > 0)
                _message.Text = done;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _message.Text = T("Could not save the settings: ", "Não consegui guardar as definições: ") + e.Message;
        }
    }

    private Widget[] FourthPreset => [_presetButtons[3], _presetLabels[3], _presetSpins[3], _units[3], _presetWrite[3]];

    private static Grid NewTable() => new() { RowSpacing = 6, ColumnSpacing = 8, BorderWidth = 8 };

    private static Gtk.Frame Framed(string title, Widget child)
    {
        var frame = new Gtk.Frame(title);
        frame.Add(child);
        return frame;
    }

    private static Label Value() => new("-") { Xalign = 1, WidthChars = 14 };

    private static SpinButton Spin(Core.Range range) => new(range.Min, range.Max, 1) { Numeric = true };

    // ---- Connection ----

    private async Task ScanAsync()
    {
        using var scan = _scan = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        _devices.Clear();
        _deviceList.RemoveAll();
        _message.Text = T("Scanning…", "A procurar…");
        UpdateConnection();
        try
        {
            await _bluetooth.ScanAsync(d => Application.Invoke((_, _) => AddDevice(d)), scan.Token);
            if (_client == null && !_connecting)
                _message.Text = _devices.Count > 0
                    ? T("Choose the HP20 and press Connect.", "Escolhe o HP20 e carrega em Ligar.")
                    : T("Nothing found. Turn Bluetooth on in the HP20 and close the phone app.",
                        "Não encontrei nada. Liga o Bluetooth no HP20 e fecha a app do telemóvel.");
        }
        catch (Exception e)
        {
            _message.Text = e.Message;
        }
        finally
        {
            _scan = null;
            UpdateConnection();
        }
    }

    private void AddDevice(DiscoveredDevice device)
    {
        if (!_devices.TryAdd(device.Id, device))
            return;
        _deviceList.Append(device.Id, device.Rssi is { } rssi ? $"{device.Name}  ({rssi} dBm)" : device.Name);
        var looksRight = device.Name.Contains("HP20", StringComparison.OrdinalIgnoreCase);
        if (_deviceList.Active < 0 || looksRight &&
            !_devices[_deviceList.ActiveId].Name.Contains("HP20", StringComparison.OrdinalIgnoreCase))
            _deviceList.ActiveId = device.Id;
        if (_autoConnect && device.Id == _saved.LastDevice && _client == null && !_connecting)
        {
            _autoConnect = false;
            _deviceList.ActiveId = device.Id;
            _ = ConnectAsync();
        }
    }

    private async Task ConnectAsync()
    {
        if (_deviceList.ActiveId is not { } id || !_devices.TryGetValue(id, out var device))
            return;
        _connecting = true;
        _scan?.Cancel();
        UpdateConnection();
        _message.Text = T("Connecting to ", "A ligar a ") + device.Name + "…";
        Hp20Client? client = null;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            client = new Hp20Client(await _bluetooth.ConnectAsync(device, timeout.Token));
            await client.IdentifyAsync();
            var opened = client;
            client.Disconnected += () => Application.Invoke(async (_, _) =>
            {
                if (_client != opened)
                    return;
                AlertLost();
                await DisconnectAsync(T("Connection lost.", "Perdeu-se a ligação."));
                _autoConnect = true;
                _ = ScanAsync();
            });
            _client = client;
            HideAlert();
            _saved.LastDevice = device.Id;
            SaveSettings("");
            _message.Text = T("Connected to ", "Ligado a ") + device.Name + ".";
            _ = PollAsync(client);
        }
        catch (Exception e)
        {
            if (client != null)
                await client.DisposeAsync();
            _message.Text = T("Could not connect: ", "Não consegui ligar: ") + Describe(e);
        }
        finally
        {
            _connecting = false;
            UpdateConnection();
        }
    }

    private async Task DisconnectAsync(string message)
    {
        if (_client is not { } client)
            return;
        _client = null;
        ShowStatus(null);
        UpdateConnection();
        _message.Text = message;
        try { await client.DisposeAsync(); }
        catch (Exception e) { Console.Error.WriteLine(e); }
    }

    private void UpdateConnection()
    {
        var idle = _client == null && !_connecting;
        _scanButton.Label = _scan != null ? T("Stop", "Parar") : T("Scan", "Procurar");
        _scanButton.Sensitive = idle;
        _deviceList.Sensitive = idle;
        _connectButton.Label = _client != null ? T("Disconnect", "Terminar ligação") : T("Connect", "Ligar");
        _connectButton.Sensitive = _client != null || idle && _deviceList.Active >= 0;
    }

    // ---- Polling ----

    private async Task PollAsync(Hp20Client client)
    {
        var failures = 0;
        var infoLoaded = false;
        while (_client == client)
        {
            try
            {
                var status = await client.GetStatusAsync();
                if (_client != client)
                    return;
                if (failures >= 3)
                {
                    HideAlert();
                    _message.Text = T("The HP20 is replying again.", "O HP20 voltou a responder.");
                }
                failures = 0;

                var previous = _status;
                ShowStatus(status);
                if (previous == null || previous.Fahrenheit != status.Fahrenheit || previous.Mode != status.Mode)
                    await LoadPresetsAsync(client, status);
                if (previous == null || previous.Fahrenheit != status.Fahrenheit)
                    if (await LoadReflowAsync(client, status) is { } warning)
                        _message.Text = warning;
                if (!infoLoaded)
                {
                    _name.Text = await client.GetNameAsync();
                    var v = await client.GetVersionAsync();
                    _version.Text = $"App {DeviceVersion.Format(v.App)}, boot {DeviceVersion.Format(v.Boot)}, HW {DeviceVersion.Format(v.Hardware)}";
                    infoLoaded = true;
                }
            }
            catch (Exception e) when (_client == client)
            {
                Console.Error.WriteLine(e.Message);
                // Never leave an old temperature on screen as if it were current.
                if (++failures == 3)
                {
                    AlertLost();
                    ShowStatus(null);
                    _message.Text = T("The HP20 is not replying: ", "O HP20 não responde: ") + Describe(e);
                }
            }
            catch (Exception)
            {
                return;
            }
            await Task.Delay(500);
        }
    }

    private void ShowStatus(Status? s)
    {
        var targetChanged = s?.TargetTemperature != _status?.TargetTemperature;
        _status = s;
        _temperature.Markup = $"<span size='32000' weight='bold'>{(s == null ? "--" : $"{s.Temperature} {s.Unit}")}</span>";
        _target.Text = s is { HasTarget: true } ? $"{s.TargetTemperature} {s.Unit}" : "-";
        _power.Text = s == null ? "-" : $"{s.HeatingPower} W";
        _timer.Text = s?.Timer ?? "-";
        _supply.Text = s == null ? "-" : $"{s.SupplyPower} W, {s.InputVoltage:0.0} V";
        _fan.Text = s == null ? "-" : s.FanOn ? T("On", "Ligada") : T("Off", "Desligada");
        _platform.Text = s == null ? "-" : s.PlatformFault ? T("FAULT", "FALHA") : "OK";
        _mode.Text = s?.Mode switch
        {
            null => "-",
            Mode.Home => T("Home", "Início"),
            Mode.Reflow => T("Reflow: ", "Refusão: ") + new[] { "PH", "SK", "RF", "CL" }[s.Stage],
            Mode.ConstantTemperature => T("Constant ", "Constante ") + PresetNames[s.Stage],
            Mode.Settings => T("Settings", "Definições"),
            Mode.Repair => T("Repair: ", "Reparação: ") + RepairNames[s.Stage],
            _ => "?",
        };

        foreach (var widget in FourthPreset)
            widget.Visible = s?.Mode == Mode.Repair;
        var names = s?.Mode == Mode.Repair ? RepairNames : PresetNames;
        for (var i = 0; i < 4; i++)
        {
            _presetLabels[i].Text = names[i];
            _presetButtons[i].Sensitive = s != null;
        }
        _targetSpin.Sensitive = _targetButton.Sensitive = s is { HasPresets: true };
        _settings.Sensitive = s != null;
        // Follow changes made elsewhere, but not while the user is typing a new value.
        if (s is { HasPresets: true } && targetChanged && !_targetSpin.HasFocus)
            _targetSpin.Value = s.TargetTemperature;

        if (s == null)
        {
            _alarm.Reset();
            foreach (var button in _presetButtons)
                button.Label = PresetNames[Array.IndexOf(_presetButtons, button)];
            return;
        }
        _history.Add(new Sample(DateTime.Now, s.Temperature, s.HasTarget ? s.TargetTemperature : null, s.HeatingPower, s.Unit));
        _chart.QueueDraw();
        if (_alarm.Update(s) && _soundCheck.Active)
            Alert(MessageType.Info, T($"Target reached: {s.TargetTemperature} {s.Unit}.", $"Chegou à temperatura: {s.TargetTemperature} {s.Unit}."), 2);
    }

    // ---- Alerts ----

    /// <summary>Losing sight of a plate that is still heating is worth more than a line at the bottom.</summary>
    private void AlertLost()
    {
        if (_status is { HasTarget: true } s)
            Alert(MessageType.Warning, T(
                $"Contact lost while heating to {s.TargetTemperature} {s.Unit}. The plate may still be on: go and check it.",
                $"Perdi o contacto com a placa a aquecer para {s.TargetTemperature} {s.Unit}. Pode continuar ligada: vai lá ver."), 5);
    }

    private void Alert(MessageType type, string text, int beeps)
    {
        _alert.MessageType = type;
        _alertText.Text = text;
        _alert.Show();
        // Flashes in the taskbar when the window is in the background.
        UrgencyHint = !IsActive;
        Display.Beep();
        GLib.Timeout.Add(400, () =>
        {
            if (--beeps <= 0)
                return false;
            Display.Beep();
            return true;
        });
    }

    private void HideAlert()
    {
        _alert.Hide();
        UrgencyHint = false;
    }

    private async Task LoadPresetsAsync(Hp20Client client, Status status)
    {
        var temperatures = await client.GetPresetsAsync();
        foreach (var unit in _units)
            unit.Text = status.Unit;
        var range = Limits.Temperature(status.Fahrenheit);
        var names = status.Mode == Mode.Repair ? RepairNames : PresetNames;
        for (var i = 0; i < 4; i++)
        {
            _presetButtons[i].Label = i < 3 || status.Mode == Mode.Repair
                ? $"{names[i]}\n{temperatures[i]} {status.Unit}" : names[i];
            if (_presetButtons[i].Child is Label label)
                label.Justify = Justification.Center;
            _presetSpins[i].SetRange(range.Min, range.Max);
            _presetSpins[i].Value = temperatures[i];
        }
        _targetSpin.SetRange(range.Min, range.Max);
        if (status.HasPresets)
            _targetSpin.Value = status.TargetTemperature;
    }

    /// <summary>Fills in the reflow table. Returns a warning if the device holds values the table cannot show.</summary>
    private async Task<string?> LoadReflowAsync(Hp20Client client, Status status)
    {
        return FillReflow(await client.GetReflowAsync(), status.Fahrenheit)
            ? T("The reflow profile in the HP20 has values outside the limits; the nearest ones are shown.",
                "O perfil de refusão do HP20 tem valores fora dos limites; aparecem os mais próximos.")
            : null;
    }

    /// <summary>Returns whether some value had to be moved into the allowed range.</summary>
    private bool FillReflow(ReflowProfile profile, bool fahrenheit)
    {
        var outside = false;
        for (var i = 0; i < 4; i++)
        {
            var (temperature, seconds) = profile.Stages[i];
            var range = Limits.ReflowTemperature(i, fahrenheit);
            outside |= !range.Contains(temperature) || !Limits.ReflowSeconds(i).Contains(seconds);
            _reflowTemperature[i].SetRange(range.Min, range.Max);
            _reflowTemperature[i].Value = temperature;
            _reflowSeconds[i].Value = seconds;
        }
        return outside;
    }

    private ReflowProfile ReflowFromTable() => ReflowProfile.FromStages([.. Enumerable.Range(0, 4)
        .Select(i => new ReflowStage(_reflowTemperature[i].ValueAsInt, _reflowSeconds[i].ValueAsInt))]);

    // ---- Commands ----

    private async Task SendAsync(Func<Hp20Client, Status, Task<string>> action)
    {
        if (_client is not { } client || _status is not { } status)
            return;
        try
        {
            _message.Text = await action(client, status);
        }
        catch (Exception e)
        {
            _message.Text = T("Failed: ", "Falhou: ") + Describe(e);
        }
    }

    private async Task SelectPresetAsync(int index)
    {
        if (_status is { HasPresets: false } && !Confirm(T(
                "The HP20 is not on a heating screen. Selecting a preset may start heating. Continue?",
                "O HP20 não está num ecrã de aquecimento. Escolher uma predefinição pode ligar o aquecimento. Continuar?")))
            return;
        await SendAsync(async (client, _) =>
        {
            await client.SelectPresetAsync(index);
            return T("Preset selected.", "Predefinição escolhida.");
        });
    }

    private Task WritePresetAsync(int index) => SendAsync(async (client, status) =>
    {
        var value = _presetSpins[index].ValueAsInt;
        await client.SetPresetAsync(index, value, status.Fahrenheit);
        var stored = (await client.GetPresetsAsync())[index];
        await LoadPresetsAsync(client, status);
        return stored == value
            ? T("Temperature written and confirmed.", "Temperatura gravada e confirmada.")
            : T($"The HP20 kept {stored} {status.Unit}.", $"O HP20 ficou com {stored} {status.Unit}.");
    });

    private Task WriteReflowAsync() => SendAsync(async (client, status) =>
    {
        var profile = ReflowFromTable();
        await client.SetReflowAsync(profile, status.Fahrenheit);
        var stored = await client.GetReflowAsync();
        return stored == profile
            ? T("Reflow profile written and confirmed.", "Perfil de refusão gravado e confirmado.")
            : T("The HP20 did not keep the whole profile. Press Read to see it.",
                "O HP20 não guardou o perfil todo. Carrega em Ler para ver.");
    });

    private void ExportCsv()
    {
        if (_history.Samples.Count == 0)
        {
            _message.Text = T("There is nothing to export yet.", "Ainda não há nada para exportar.");
            return;
        }
        // Take the data now: the chart keeps recording while the dialog is open.
        var csv = _history.ToCsv();
        using var dialog = new FileChooserDialog(T("Export CSV", "Exportar CSV"), this, FileChooserAction.Save,
            T("Cancel", "Cancelar"), ResponseType.Cancel, T("Save", "Guardar"), ResponseType.Accept)
        {
            CurrentName = $"hp20-{DateTime.Now:yyyyMMdd-HHmmss}.csv",
            DoOverwriteConfirmation = true,
        };
        if (dialog.Run() == (int)ResponseType.Accept)
        {
            try
            {
                File.WriteAllText(dialog.Filename, csv, new UTF8Encoding(true));
                _message.Text = T("Saved to ", "Guardado em ") + dialog.Filename;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                _message.Text = T("Could not save: ", "Não consegui guardar: ") + e.Message;
            }
        }
        dialog.Destroy();
    }

    private bool Confirm(string question)
    {
        using var dialog = new MessageDialog(this, DialogFlags.Modal, MessageType.Warning, ButtonsType.OkCancel, false, "{0}", question);
        var answer = dialog.Run();
        dialog.Destroy();
        return answer == (int)ResponseType.Ok;
    }

    private static string Describe(Exception e) => e is TimeoutException or OperationCanceledException
        ? T("no reply in time.", "não respondeu a tempo.") : e.Message;
}
