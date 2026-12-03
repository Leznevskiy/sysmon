using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace SysMon;

/// <summary>
/// «Центр управления»: вкладки «Вентиляторы», «Питание», «Память».
/// Живёт в том же процессе, что и виджет: получает живой конфиг и IFanHost,
/// а сохраняет конфиг только через виджет (requestSave), чтобы не было гонки.
/// </summary>
public partial class ControlCenterWindow : Window
{
    private readonly AppConfig _cfg;
    private readonly IFanHost _host;
    private readonly Action _requestSave;
    private readonly MonitoringController _monitoring;
    private FanView _fanView;
    private readonly DispatcherTimer _memTimer = new();
    private bool _powerSettingsOk;

    public ControlCenterWindow(AppConfig cfg, IFanHost host, Action requestSave, MonitoringController monitoring)
    {
        InitializeComponent();

        _cfg = cfg;
        _host = host;
        _requestSave = requestSave;
        _monitoring = monitoring;

        Width = Math.Clamp(cfg.Center.Width, 600, 1600);
        Height = Math.Clamp(cfg.Center.Height, 500, 1200);
        Tabs.SelectedIndex = Math.Clamp(cfg.Center.LastTab, 0, 2);

        RebuildFanView();

        RefreshSchemes();
        UpdateMonitoringState();

        if (_monitoring != null)
            _monitoring.Changed += OnMonitoringChanged;

        _memTimer.Interval = TimeSpan.FromSeconds(2);
        _memTimer.Tick += (_, __) => RefreshMemory();

        Closing += (_, __) =>
        {
            if (_monitoring != null)
                _monitoring.Changed -= OnMonitoringChanged;

            _memTimer.Stop();
            _fanView?.Shutdown();
            SaveState();
        };
    }

    public int SelectedTab
    {
        get => Tabs.SelectedIndex;
        set => Tabs.SelectedIndex = Math.Clamp(value, 0, 2);
    }

    /// <summary>Пересобирает вкладку вентиляторов после замены групп в конфиге.</summary>
    public void RebuildFanView()
    {
        _fanView?.Shutdown();
        FanHost.Child = null;

        _fanView = new FanView();
        _fanView.Init(_cfg, _host, showDone: false);
        FanHost.Child = _fanView;
    }

    private void OpenProfiles_Click(object sender, RoutedEventArgs e)
    {
        var window = new ProfilesWindow(_cfg) { Owner = this };
        if (window.ShowDialog() == true)
            _requestSave?.Invoke();
    }

    // ── питание ────────────────────────────────────────────────────────────

    private void RefreshSchemes_Click(object sender, RoutedEventArgs e) => RefreshSchemes();

    private void RefreshSchemes()
    {
        SchemeList.Items.Clear();

        var list = PowerPlans.List();
        PowerScheme active = list.FirstOrDefault(s => s.Active);

        foreach (PowerScheme scheme in list)
        {
            var item = new ListBoxItem
            {
                Content = (scheme.Active ? "● " : "○ ") + scheme.Name,
                Tag = scheme.Guid,
            };

            SchemeList.Items.Add(item);

            if (scheme.Active) SchemeList.SelectedItem = item;
        }

        ActiveSchemeText.Text = active != null
            ? "Активная сейчас: " + active.Name
            : "Активная схема не определена";

        if (string.IsNullOrWhiteSpace(_cfg.Power.OriginalSchemeGuid))
        {
            OriginalText.Text = "Исходная схема ещё не запомнена — запомнится при первом применении.";
        }
        else
        {
            Guid orig;
            string name = Guid.TryParse(_cfg.Power.OriginalSchemeGuid, out orig)
                ? list.FirstOrDefault(s => s.Guid == orig)?.Name
                : null;

            OriginalText.Text = name != null
                ? "Исходная схема: " + name
                : "Исходная схема не найдена (удалена вручную).";
        }

        if (SchemeList.SelectedItem == null && SchemeList.Items.Count > 0)
            SchemeList.SelectedIndex = 0;
    }

    private void SchemeList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (SchemeList.SelectedItem is not ListBoxItem item || item.Tag is not Guid guid) return;

        if (!PowerPlans.ReadSettings(guid, out PowerSettings settings))
        {
            _powerSettingsOk = false;
            MinStateBox.Text = "";
            MaxStateBox.Text = "";
            BoostBox.SelectedIndex = -1;
            PowerStatus.Text = "Параметры этой схемы не читаются.";
            return;
        }

        _powerSettingsOk = true;
        MinStateBox.Text = settings.MinState.ToString(CultureInfo.InvariantCulture);
        MaxStateBox.Text = settings.MaxState.ToString(CultureInfo.InvariantCulture);
        SelectBoost(settings.BoostMode);
    }

    private void ApplyPower_Click(object sender, RoutedEventArgs e)
    {
        if (SchemeList.SelectedItem is not ListBoxItem item || item.Tag is not Guid guid)
        {
            PowerStatus.Text = "Сначала выбери схему.";
            return;
        }

        if (!_powerSettingsOk)
        {
            PowerStatus.Text = "У этой схемы не прочитались параметры — обнови список.";
            return;
        }

        int min = ParseInt(MinStateBox.Text, 5, 5, 100);
        int max = ParseInt(MaxStateBox.Text, 100, 5, 100);
        if (min > max) min = max;

        int boost = SelectedBoost();

        MinStateBox.Text = min.ToString(CultureInfo.InvariantCulture);
        MaxStateBox.Text = max.ToString(CultureInfo.InvariantCulture);

        CaptureOriginal();

        _cfg.Power.MinState = min;
        _cfg.Power.MaxState = max;
        _cfg.Power.BoostMode = boost;

        if (!PowerPlans.WriteSettings(guid, new PowerSettings(min, max, boost)))
        {
            PowerStatus.Text = "Не удалось записать параметры схемы.";
            return;
        }

        if (!PowerPlans.SetActive(guid))
        {
            PowerStatus.Text = "Параметры записаны, но схема не активировалась.";
            return;
        }

        PowerStatus.Text = $"Применено: min {min} %, max {max} %, boost {boost}.";
        _requestSave?.Invoke();
        RefreshSchemes();
    }

    private void CreateGameScheme_Click(object sender, RoutedEventArgs e)
    {
        Guid source;
        if (SchemeList.SelectedItem is ListBoxItem item && item.Tag is Guid selected)
            source = selected;
        else if (PowerPlans.Active() is Guid active)
            source = active;
        else
        {
            PowerStatus.Text = "Нет ни выбранной, ни активной схемы.";
            return;
        }

        if (Guid.TryParse(_cfg.Power.GameSchemeGuid, out Guid existing) &&
            PowerPlans.List().Any(s => s.Guid == existing))
        {
            SelectScheme(existing);
            ApplyPower_Click(null, null);
            return;
        }

        if (!PowerPlans.Duplicate(source, out Guid created))
        {
            PowerStatus.Text = "Не удалось скопировать схему.";
            return;
        }

        PowerPlans.Rename(created, "Игровая (SysMon)");
        _cfg.Power.GameSchemeGuid = created.ToString();
        _requestSave?.Invoke();

        RefreshSchemes();
        SelectScheme(created);
        ApplyPower_Click(null, null);
    }

    private void RestoreOriginal_Click(object sender, RoutedEventArgs e)
    {
        if (!Guid.TryParse(_cfg.Power.OriginalSchemeGuid, out Guid original))
        {
            PowerStatus.Text = "Исходная схема не запоминалась — возвращать нечего.";
            return;
        }

        if (!PowerPlans.List().Any(s => s.Guid == original))
        {
            PowerStatus.Text = "Исходная схема не найдена: её удалили вручную.";
            return;
        }

        bool paramsOk = true;
        if (_cfg.Power.OriginalMinState.HasValue && _cfg.Power.OriginalMaxState.HasValue)
        {
            paramsOk = PowerPlans.WriteSettings(original, new PowerSettings(
                _cfg.Power.OriginalMinState.Value,
                _cfg.Power.OriginalMaxState.Value,
                _cfg.Power.OriginalBoostMode ?? 1));
        }

        if (!PowerPlans.SetActive(original))
        {
            PowerStatus.Text = "Не удалось активировать исходную схему.";
            return;
        }

        PowerStatus.Text = paramsOk
            ? "Вернул исходную схему и её параметры."
            : "Схема активирована, но параметры записать не удалось.";
        _requestSave?.Invoke();
        RefreshSchemes();
    }

    /// <summary>Запоминает активную схему и её значения до первого изменения.</summary>
    private void CaptureOriginal()
    {
        if (!string.IsNullOrWhiteSpace(_cfg.Power.OriginalSchemeGuid)) return;

        Guid? current = PowerPlans.Active();
        if (!current.HasValue) return;

        if (!PowerPlans.ReadSettings(current.Value, out PowerSettings settings)) return;

        _cfg.Power.OriginalSchemeGuid = current.Value.ToString();
        _cfg.Power.OriginalMinState = settings.MinState;
        _cfg.Power.OriginalMaxState = settings.MaxState;
        _cfg.Power.OriginalBoostMode = settings.BoostMode;
    }

    private void SelectScheme(Guid guid)
    {
        foreach (object obj in SchemeList.Items)
        {
            if (obj is ListBoxItem item && item.Tag is Guid candidate && candidate == guid)
            {
                SchemeList.SelectedItem = item;
                return;
            }
        }
    }

    private int SelectedBoost()
    {
        if (BoostBox.SelectedItem is ComboBoxItem item && item.Tag is string tag &&
            int.TryParse(tag, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value))
            return Math.Clamp(value, 0, 4);

        return 1;
    }

    private void SelectBoost(int value)
    {
        string tag = value.ToString(CultureInfo.InvariantCulture);

        foreach (object obj in BoostBox.Items)
        {
            if (obj is ComboBoxItem item && item.Tag is string candidate && candidate == tag)
            {
                BoostBox.SelectedItem = item;
                return;
            }
        }

        BoostBox.SelectedIndex = 1;
    }

    private static int ParseInt(string text, int fallback, int min, int max) =>
        int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value)
            ? Math.Clamp(value, min, max)
            : fallback;

    // ── мониторинг ─────────────────────────────────────────────────────────

    private void OnMonitoringChanged(PauseLevel level) => UpdateMonitoringState();

    private void UpdateMonitoringState(string note = null)
    {
        PauseLevel level = _monitoring?.Level ?? PauseLevel.None;

        MonitoringStatusText.Text = level switch
        {
            PauseLevel.Soft => "Мониторинг на паузе",
            PauseLevel.Stopped => "Мониторинг остановлен",
            _ => "Мониторинг работает",
        };

        if (!string.IsNullOrEmpty(note))
            MonitoringStatusText.Text += " · " + note;

        StopMonitoringButton.IsEnabled = level != PauseLevel.Stopped;
        StartMonitoringButton.IsEnabled = level != PauseLevel.None;
    }

    private void StopMonitoring_Click(object sender, RoutedEventArgs e)
    {
        if (_monitoring == null) return;

        _monitoring.StopNow(out string warning);
        UpdateMonitoringState(warning);
    }

    private void StartMonitoring_Click(object sender, RoutedEventArgs e)
    {
        if (_monitoring == null) return;

        _monitoring.StartNow();
        UpdateMonitoringState();
    }

    // ── память ─────────────────────────────────────────────────────────────

    private void Tabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (MemTotalText == null) return; // окно ещё строится

        if (Tabs.SelectedIndex == 2)
        {
            RefreshMemory();
            _memTimer.Start();
        }
        else
        {
            _memTimer.Stop();
        }
    }

    private void RefreshMemory()
    {
        MemoryStats stats = MemoryCleaner.Read();

        MemTotalText.Text = Mb(stats.TotalBytes) + " МБ";
        MemAvailableText.Text = Mb(stats.AvailableBytes) + " МБ";
        MemStandbyText.Text = Mb(stats.StandbyNormalBytes) + " МБ";
        MemReserveText.Text = Mb(stats.StandbyReserveBytes) + " МБ";
        MemCoreText.Text = Mb(stats.StandbyCoreBytes) + " МБ";
        MemModifiedText.Text = Mb(stats.ModifiedBytes) + " МБ";
    }

    private void PurgeStandby_Click(object sender, RoutedEventArgs e)
    {
        MemoryStats before = MemoryCleaner.Read();
        bool purgeOk = MemoryCleaner.Run(MemoryCommand.PurgeStandbyList, out string purgeError);

        bool trimOk = true;
        string trimError = null;

        if (purgeOk && TrimWorkingSetsBox.IsChecked == true)
            trimOk = MemoryCleaner.Run(MemoryCommand.EmptyWorkingSets, out trimError);

        MemoryStats after = MemoryCleaner.Read();

        string message;
        if (purgeOk)
        {
            message = $"Готово: свободно {Mb(before.AvailableBytes)} → {Mb(after.AvailableBytes)} МБ, " +
                      $"standby {Mb(before.StandbyNormalBytes)} → {Mb(after.StandbyNormalBytes)} МБ.";

            if (TrimWorkingSetsBox.IsChecked == true)
                message += trimOk ? " Рабочие наборы обрезаны." : " Рабочие наборы не обрезаны: " + trimError;
        }
        else
        {
            message = "Standby не очищен: " + purgeError;
        }

        MemoryStatus.Text = message;
        RefreshMemory();
    }

    private void FlushModified_Click(object sender, RoutedEventArgs e)
    {
        MemoryStats before = MemoryCleaner.Read();
        bool ok = MemoryCleaner.Run(MemoryCommand.FlushModifiedList, out string error);
        MemoryStats after = MemoryCleaner.Read();

        MemoryStatus.Text = ok
            ? $"Изменённые страницы сброшены: {Mb(before.ModifiedBytes)} → {Mb(after.ModifiedBytes)} МБ."
            : "Не выполнено: " + error;

        RefreshMemory();
    }

    private static string Mb(long bytes) => (bytes / 1024.0 / 1024.0).ToString("0");

    private void SaveState()
    {
        _cfg.Center.Width = Width;
        _cfg.Center.Height = Height;
        _cfg.Center.LastTab = Tabs.SelectedIndex;

        _requestSave?.Invoke();
    }
}
