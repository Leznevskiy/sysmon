using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;

namespace SysMon;

public partial class App : Application
{
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AttachConsole(int dwProcessId);

    private void OnStartup(object sender, StartupEventArgs e)
    {
        AppDomain.CurrentDomain.UnhandledException += (_, args) => LogError(args.ExceptionObject as Exception);
        DispatcherUnhandledException += (_, args) => { LogError(args.Exception); args.Handled = true; };

        if (e.Args.Any(a => a.Equals("--dump", StringComparison.OrdinalIgnoreCase)))
        {
            AttachConsole(-1); // чтобы вывод был виден, если запустили из консоли
            Dump.Run();
            Shutdown();
            return;
        }

        if (e.Args.Any(a => a.Equals("--genconfig", StringComparison.OrdinalIgnoreCase)))
        {
            AttachConsole(-1);
            Dump.GenerateConfig();
            Shutdown();
            return;
        }

        // диагностические проверки без окон: --selftest config|power|memory
        if (e.Args.Any(a => a.Equals("--selftest", StringComparison.OrdinalIgnoreCase)))
        {
            AttachConsole(-1);

            int index = Array.FindIndex(e.Args,
                a => a.Equals("--selftest", StringComparison.OrdinalIgnoreCase));
            string check = index + 1 < e.Args.Length ? e.Args[index + 1] : null;

            int code;
            try
            {
                code = SelfTest.Run(check);
            }
            catch (Exception ex)
            {
                LogError(ex);
                code = 1;
            }

            Environment.Exit(code);
            return;
        }

        // быстрый доступ к окну вентиляторов без виджета (удобно и для проверки)
        if (e.Args.Any(a => a.Equals("--curve", StringComparison.OrdinalIgnoreCase)))
        {
            AppConfig loaded = ConfigStore.TryLoad(ConfigStore.PathInAppDir);
            if (loaded == null)
            {
                MessageBox.Show("config.json ещё нет — запусти виджет один раз.", "SysMon",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                Shutdown();
                return;
            }

            AppConfig draft = ConfigStore.Clone(loaded);
            var editor = new FanWindow(draft, null);
            editor.ShowDialog();
            ConfigStore.Save(ConfigStore.PathInAppDir, draft);
            Shutdown();
            return;
        }

        // профили вентиляторов отдельным окном
        if (e.Args.Any(a => a.Equals("--profiles", StringComparison.OrdinalIgnoreCase)))
        {
            AppConfig loaded = ConfigStore.LoadSafe(ConfigStore.PathInAppDir, out string warn);
            if (warn != null) MessageBox.Show(warn, "SysMon", MessageBoxButton.OK, MessageBoxImage.Warning);

            if (loaded == null)
            {
                MessageBox.Show("config.json ещё нет — запусти виджет один раз.", "SysMon",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                Shutdown();
                return;
            }

            AppConfig draft = ConfigStore.Clone(loaded);
            var profilesWindow = new ProfilesWindow(draft);
            if (profilesWindow.ShowDialog() == true)
                ConfigStore.Save(ConfigStore.PathInAppDir, draft);

            Shutdown();
            return;
        }

        // настройки отдельным окном (тоже удобно для проверки)
        if (e.Args.Any(a => a.Equals("--settings", StringComparison.OrdinalIgnoreCase)))
        {
            AppConfig loaded = ConfigStore.LoadSafe(ConfigStore.PathInAppDir, out string warn);
            if (warn != null) MessageBox.Show(warn, "SysMon", MessageBoxButton.OK, MessageBoxImage.Warning);

            if (loaded == null)
            {
                MessageBox.Show("config.json ещё нет — запусти виджет один раз.", "SysMon",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                Shutdown();
                return;
            }

            AppConfig draft = ConfigStore.Clone(loaded);
            var settings = new SettingsWindow(draft);
            if (settings.ShowDialog() == true)
                ConfigStore.Save(ConfigStore.PathInAppDir, draft);

            Shutdown();
            return;
        }

        // только «Центр управления», виджет скрыт (диагностика)
        if (e.Args.Any(a => a.Equals("--center", StringComparison.OrdinalIgnoreCase)))
        {
            AppConfig loaded = ConfigStore.LoadSafe(ConfigStore.PathInAppDir, out string warnCenter);
            if (warnCenter != null) MessageBox.Show(warnCenter, "SysMon", MessageBoxButton.OK, MessageBoxImage.Warning);

            var host = new MainWindow(loaded, ConfigStore.PathInAppDir);
            host.Show();
            host.Hide();
            host.OpenCenter(quitWhenClosed: true);
            return;
        }

        AppConfig cfg = null;
        try
        {
            // null = файла нет или он нечитаем, виджет соберёт конфиг по датчикам машины
            cfg = ConfigStore.LoadSafe(ConfigStore.PathInAppDir, out string warning);

            if (!string.IsNullOrWhiteSpace(warning))
                MessageBox.Show(warning, "SysMon", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            MessageBox.Show("Не удалось прочитать config.json:\n" + ex.Message + "\n\nБудет использован конфиг по умолчанию.",
                "SysMon", MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        var window = new MainWindow(cfg, ConfigStore.PathInAppDir);
        window.Show();
    }

    /// <summary>Падения пишем рядом с exe: по этому файлу можно понять, что сломалось.</summary>
    private static void LogError(Exception ex)
    {
        if (ex == null) return;
        try
        {
            System.IO.File.AppendAllText(
                System.IO.Path.Combine(AppContext.BaseDirectory, "error.log"),
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {ex}\r\n\r\n");
        }
        catch { /* логировать некуда — не страшно */ }
    }
}
