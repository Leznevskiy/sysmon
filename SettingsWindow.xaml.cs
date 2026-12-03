using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;

namespace SysMon;

/// <summary>
/// Окно настроек: правит тот же config.json, что и всё остальное приложение.
/// Сохранение атомарное, с резервной копией (см. ConfigStore.Save).
/// </summary>
public partial class SettingsWindow : Window
{
    private readonly AppConfig _cfg;
    private bool _resetPosition;
    private bool _sync;

    public SettingsWindow(AppConfig cfg)
    {
        InitializeComponent();
        _cfg = cfg;

        Bind(RefreshSlider, RefreshBox);
        Bind(TrayRefreshSlider, TrayRefreshBox);
        Bind(ScaleSlider, ScaleBox);
        Bind(WidthSlider, WidthBox);
        Bind(OpacitySlider, OpacityBox);

        LoadFields();
    }

    /// <summary>Ползунок и поле ввода связаны в обе стороны.</summary>
    private void Bind(Slider slider, TextBox box)
    {
        slider.ValueChanged += (_, e) =>
        {
            if (_sync) return;
            _sync = true;
            box.Text = Math.Round(e.NewValue).ToString("0", CultureInfo.InvariantCulture);
            _sync = false;
        };

        box.TextChanged += (_, __) =>
        {
            if (_sync) return;
            if (!double.TryParse(box.Text?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double value))
                return;

            _sync = true;
            slider.Value = Math.Clamp(value, slider.Minimum, slider.Maximum);
            _sync = false;
        };
    }

    private void LoadFields()
    {
        _sync = true;
        RefreshBox.Text = _cfg.RefreshMs.ToString(CultureInfo.InvariantCulture);
        TrayRefreshBox.Text = _cfg.TrayRefreshMs.ToString(CultureInfo.InvariantCulture);
        ScaleBox.Text = (_cfg.Scale * 100).ToString("0", CultureInfo.InvariantCulture);
        WidthBox.Text = _cfg.Width.ToString("0", CultureInfo.InvariantCulture);
        OpacityBox.Text = (_cfg.Opacity * 100).ToString("0", CultureInfo.InvariantCulture);
        _sync = false;

        RefreshSlider.Value = Math.Clamp(_cfg.RefreshMs, RefreshSlider.Minimum, RefreshSlider.Maximum);
        TrayRefreshSlider.Value = Math.Clamp(_cfg.TrayRefreshMs, TrayRefreshSlider.Minimum, TrayRefreshSlider.Maximum);
        ScaleSlider.Value = Math.Clamp(_cfg.Scale * 100, ScaleSlider.Minimum, ScaleSlider.Maximum);
        WidthSlider.Value = Math.Clamp(_cfg.Width, WidthSlider.Minimum, WidthSlider.Maximum);
        OpacitySlider.Value = Math.Clamp(_cfg.Opacity * 100, OpacitySlider.Minimum, OpacitySlider.Maximum);

        TopmostBox.IsChecked = _cfg.Topmost;
        StartHiddenBox.IsChecked = _cfg.StartHidden;

        SelectTag(MonitoringModeBox, _cfg.Monitoring.Mode);
        SelectTag(WidgetWhilePausedBox, _cfg.Monitoring.WidgetWhilePaused);
        StopInTrayBox.IsChecked = _cfg.Monitoring.StopInTray;

        _resetPosition = false;
    }

    private void ResetPosition_Click(object sender, RoutedEventArgs e)
    {
        _resetPosition = true;
        MessageBox.Show("Позиция сброшена: после сохранения окно встанет в правый верхний угол.",
            "SysMon", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Сохранить конфиг",
            FileName = "sysmon-config.json",
            Filter = "JSON (*.json)|*.json|Все файлы (*.*)|*.*",
        };

        if (dialog.ShowDialog(this) != true) return;

        if (ConfigStore.Save(dialog.FileName, _cfg))
            MessageBox.Show("Конфиг сохранён:\n" + dialog.FileName, "SysMon", MessageBoxButton.OK, MessageBoxImage.Information);
        else
            MessageBox.Show("Не удалось записать файл.", "SysMon", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private void Import_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Открыть конфиг",
            Filter = "JSON (*.json)|*.json|Все файлы (*.*)|*.*",
        };

        if (dialog.ShowDialog(this) != true) return;

        AppConfig imported = ConfigStore.TryLoadFile(dialog.FileName);
        if (imported == null)
        {
            MessageBox.Show("Файл не читается или это не конфиг SysMon.", "SysMon",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        _cfg.Groups = imported.Groups;
        _cfg.RefreshMs = imported.RefreshMs;
        _cfg.TrayRefreshMs = imported.TrayRefreshMs;
        _cfg.Scale = imported.Scale;
        _cfg.Width = imported.Width;
        _cfg.Opacity = imported.Opacity;
        _cfg.Topmost = imported.Topmost;
        _cfg.StartHidden = imported.StartHidden;
        _cfg.Monitoring = imported.Monitoring;
        _cfg.Power = imported.Power;
        _cfg.Center = imported.Center;

        LoadFields();
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (!TryParseInt(RefreshBox.Text, out int refresh) || refresh < 250 || refresh > 5000)
        {
            MessageBox.Show("Обновление: целое число от 250 до 5000 мс.", "SysMon",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (!TryParseInt(TrayRefreshBox.Text, out int trayRefresh) || trayRefresh < 1000 || trayRefresh > 60000)
        {
            MessageBox.Show("Опрос в трее: целое число от 1000 до 60000 мс.", "SysMon",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (!TryParseDouble(ScaleBox.Text, out double scalePercent) || scalePercent < 60 || scalePercent > 250)
        {
            MessageBox.Show("Масштаб: от 60 до 250 %.", "SysMon",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (!TryParseDouble(WidthBox.Text, out double width) || width < 180 || width > 600)
        {
            MessageBox.Show("Ширина: от 180 до 600 px.", "SysMon",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (!TryParseDouble(OpacityBox.Text, out double opacityPercent) || opacityPercent < 30 || opacityPercent > 100)
        {
            MessageBox.Show("Прозрачность: от 30 до 100 %.", "SysMon",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        _cfg.RefreshMs = refresh;
        _cfg.TrayRefreshMs = trayRefresh;
        _cfg.Scale = scalePercent / 100.0;
        _cfg.Width = width;
        _cfg.Opacity = opacityPercent / 100.0;
        _cfg.Topmost = TopmostBox.IsChecked == true;
        _cfg.StartHidden = StartHiddenBox.IsChecked == true;

        _cfg.Monitoring.Mode = SelectedTag(MonitoringModeBox, "auto");
        _cfg.Monitoring.WidgetWhilePaused = SelectedTag(WidgetWhilePausedBox, "freeze");
        _cfg.Monitoring.StopInTray = StopInTrayBox.IsChecked == true;

        if (_resetPosition)
        {
            _cfg.LeftPx = -1;
            _cfg.TopPx = -1;
        }

        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    private static bool TryParseInt(string text, out int value) =>
        int.TryParse(text?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value);

    private static void SelectTag(ComboBox box, string tag)
    {
        foreach (object obj in box.Items)
        {
            if (obj is ComboBoxItem item && item.Tag is string candidate && candidate == tag)
            {
                box.SelectedItem = item;
                return;
            }
        }

        box.SelectedIndex = 0;
    }

    private static string SelectedTag(ComboBox box, string fallback) =>
        box.SelectedItem is ComboBoxItem item && item.Tag is string tag ? tag : fallback;

    private static bool TryParseDouble(string text, out double value) =>
        double.TryParse(text?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value);
}
