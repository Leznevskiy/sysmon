using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;

namespace SysMon;

/// <summary>
/// Профили обдува: сохранение текущих кривых под именем, применение и удаление.
/// Файлы лежат в папке profiles рядом с программой.
/// </summary>
public partial class ProfilesWindow : Window
{
    private readonly AppConfig _cfg;
    private List<FanProfile> _profiles = new();

    public ProfilesWindow(AppConfig cfg)
    {
        InitializeComponent();
        _cfg = cfg;
        Reload();
    }

    private void Reload()
    {
        _profiles = FanProfileStore.LoadAll();
        ProfileList.Items.Clear();

        foreach (FanProfile profile in _profiles)
        {
            string label = profile.Name + $"  ({profile.Fans.Count} канал(ов))";
            ProfileList.Items.Add(label);
        }

        if (_profiles.Count > 0)
            ProfileList.SelectedIndex = 0;
        else
            NameBox.Text = "спокойный";
    }

    private void ProfileList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        int index = ProfileList.SelectedIndex;
        if (index < 0 || index >= _profiles.Count) return;

        NameBox.Text = _profiles[index].Name;
    }

    private void Apply_Click(object sender, RoutedEventArgs e)
    {
        int index = ProfileList.SelectedIndex;
        if (index < 0 || index >= _profiles.Count)
        {
            MessageBox.Show("Сначала выбери профиль.", "SysMon",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        int applied = FanProfileStore.Apply(_cfg, _profiles[index]);

        if (applied == 0)
        {
            MessageBox.Show("В этом профиле нет каналов, которые есть на этой машине.", "SysMon",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        DialogResult = true;
    }

    private void SaveCurrent_Click(object sender, RoutedEventArgs e)
    {
        string name = NameBox.Text?.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            MessageBox.Show("Введи имя профиля.", "SysMon",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        FanProfile profile = FanProfileStore.Capture(_cfg, name);

        if (profile.Fans.Count == 0)
        {
            MessageBox.Show("Нет управляемых каналов с кривыми — сохранять нечего.", "SysMon",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (!FanProfileStore.Save(profile))
        {
            MessageBox.Show("Не удалось записать файл профиля.", "SysMon",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        Reload();

        int index = _profiles.FindIndex(p => p.Name.Equals(name, StringComparison.CurrentCultureIgnoreCase));
        if (index >= 0) ProfileList.SelectedIndex = index;
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        int index = ProfileList.SelectedIndex;
        if (index < 0 || index >= _profiles.Count) return;

        var answer = MessageBox.Show($"Удалить профиль «{_profiles[index].Name}»?", "SysMon",
            MessageBoxButton.YesNo, MessageBoxImage.Question);

        if (answer != MessageBoxResult.Yes) return;

        FanProfileStore.Delete(_profiles[index].Name);
        Reload();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
