using System;
using System.IO;
using System.Text;

namespace SysMon;

/// <summary>
/// Диагностические проверки без интерфейса: --selftest config|power|memory.
/// Возвращает 0 при успехе, 1 при провале. Результат пишется построчно и в
/// консоль, и в selftest-&lt;проверка&gt;.txt рядом с exe: так видно, на каком
/// шаге проверка зависла.
/// </summary>
public static class SelfTest
{
    private static StreamWriter _file;

    public static int Run(string check)
    {
        string name = (check ?? "").Trim().ToLowerInvariant();
        string path = Path.Combine(AppContext.BaseDirectory, $"selftest-{name}.txt");

        try
        {
            _file = new StreamWriter(path, false, new UTF8Encoding(false)) { AutoFlush = true };
        }
        catch
        {
            _file = null;
        }

        int code = 1;
        try
        {
            code = name switch
            {
                "config" => Config(),
                "power" => Power(),
                "memory" => Memory(),
                "monitoring" => Monitoring(),
                _ => Unknown(check),
            };

            Emit(code == 0 ? "PASS" : "FAIL");
        }
        finally
        {
            _file?.Dispose();
            _file = null;
        }

        return code;
    }

    private static void Emit(string line)
    {
        try { _file?.WriteLine(line); } catch { /* не критично */ }

        try { Console.WriteLine(line); } catch { /* нет консоли — не страшно */ }
    }

    private static int Unknown(string check)
    {
        Emit("неизвестная проверка: " + (check ?? "(пусто)"));
        Emit("доступно: config, power, memory, monitoring");
        return 1;
    }

    /// <summary>Новые секции конфига: сохранение, чтение, миграция версии 1, мусор.</summary>
    private static int Config()
    {
        bool ok = true;
        string temp = Path.Combine(Path.GetTempPath(), "sysmon-selftest-config.json");

        try
        {
            var cfg = new AppConfig();
            cfg.Monitoring.Mode = "auto";
            cfg.Power.MinState = 5;
            cfg.Center.Width = 900;

            if (!ConfigStore.Save(temp, cfg))
            {
                Emit("config: не сохранился");
                return 1;
            }

            AppConfig loaded = ConfigStore.LoadSafe(temp, out string warning);
            if (loaded == null)
            {
                Emit("config: не прочитался: " + warning);
                return 1;
            }

            ok &= Report("Mode сохранился", loaded.Monitoring.Mode == "auto");
            ok &= Report("MinState сохранился", loaded.Power.MinState == 5);
            ok &= Report("Width сохранился", Math.Abs(loaded.Center.Width - 900) < 0.01);

            // файл версии 1: новых секций нет
            File.WriteAllText(temp,
                "{\"SchemaVersion\":1,\"RefreshMs\":1000,\"Groups\":[]}",
                new UTF8Encoding(false));

            AppConfig old = ConfigStore.LoadSafe(temp, out string warn2);
            if (old == null)
            {
                Emit("config: версия 1 не прочиталась: " + warn2);
                return 1;
            }

            ok &= Report("SchemaVersion поднят", old.SchemaVersion >= 2);
            ok &= Report("v1 помечен на миграцию", old.NeedsMigration);
            ok &= Report("Mode по умолчанию", old.Monitoring.Mode == "auto");
            ok &= Report("WidgetWhilePaused по умолчанию", old.Monitoring.WidgetWhilePaused == "freeze");

            // мусор в Mode должен стать auto
            File.WriteAllText(temp,
                "{\"SchemaVersion\":2,\"Monitoring\":{\"Mode\":\"мусор\"}}",
                new UTF8Encoding(false));

            AppConfig junk = ConfigStore.LoadSafe(temp, out _);
            if (junk == null)
            {
                Emit("config: мусорный Mode не прочитался");
                return 1;
            }

            ok &= Report("Mode мусор → auto", junk.Monitoring.Mode == "auto");

            // CopyInto не заменяет объект и переносит новые секции
            var target = new AppConfig();
            var source = new AppConfig();
            source.Monitoring.Mode = "manual";
            source.Power.GameSchemeGuid = "test-guid";
            source.Center.LastTab = 2;

            ConfigStore.CopyInto(target, source);
            ok &= Report("CopyInto переносит секции",
                target.Monitoring.Mode == "manual" &&
                target.Power.GameSchemeGuid == "test-guid" &&
                target.Center.LastTab == 2);
        }
        catch (Exception ex)
        {
            Emit("config: исключение " + ex.Message);
            return 1;
        }
        finally
        {
            try { File.Delete(temp); } catch { /* не критично */ }
        }

        return ok ? 0 : 1;
    }

    private static int Power()
    {
        var list = PowerPlans.List();
        Emit("power: схем " + list.Count);

        foreach (PowerScheme scheme in list)
            Emit($"  {(scheme.Active ? "*" : " ")} {scheme.Name} [{scheme.Guid}]");

        if (list.Count == 0)
        {
            Emit("power: список пуст");
            return 1;
        }

        Guid? active = PowerPlans.Active();
        if (active == null)
        {
            Emit("power: активная схема не найдена");
            return 1;
        }

        if (!PowerPlans.ReadSettings(active.Value, out PowerSettings settings))
        {
            Emit("power: настройки активной схемы не читаются");
            return 1;
        }

        Emit($"  активная: min={settings.MinState} max={settings.MaxState} boost={settings.BoostMode}");

        // запись/чтение параметров: меняем min и сразу возвращаем
        int probeMin = settings.MinState < settings.MaxState ? settings.MinState + 1 : settings.MinState;
        var probe = new PowerSettings(probeMin, settings.MaxState, settings.BoostMode);
        if (!PowerPlans.WriteSettings(active.Value, probe))
        {
            Emit("power: запись параметров не удалась");
            return 1;
        }

        bool readBack = PowerPlans.ReadSettings(active.Value, out PowerSettings after) &&
                        after.MinState == probeMin;
        bool restored = PowerPlans.WriteSettings(active.Value, settings);

        Emit("  запись/чтение min: " + (readBack ? "ok" : "FAIL") + (restored ? "" : ", вернуть не удалось"));
        return readBack && restored ? 0 : 1;
    }

    private static int Memory()
    {
        Emit("memory: читаю цифры…");
        MemoryStats stats = MemoryCleaner.Read();
        Emit($"memory: всего {Mb(stats.TotalBytes)} МБ, свободно {Mb(stats.AvailableBytes)} МБ");
        Emit($"  standby: normal {Mb(stats.StandbyNormalBytes)}, reserve {Mb(stats.StandbyReserveBytes)}, core {Mb(stats.StandbyCoreBytes)}; modified {Mb(stats.ModifiedBytes)}");

        if (stats.TotalBytes <= 0)
        {
            Emit("memory: общий объём ОЗУ не прочитан");
            return 1;
        }

        Emit("memory: очищаю standby…");
        bool ok = MemoryCleaner.Run(MemoryCommand.PurgeStandbyList, out string error, Emit);
        Emit("  очистка вернула: " + (ok ? "ok" : (error ?? "false без текста")));

        MemoryStats after = MemoryCleaner.Read();
        Emit($"  после очистки: свободно {Mb(after.AvailableBytes)} МБ, standby {Mb(after.StandbyNormalBytes)} МБ");

        if (!ok)
        {
            if (string.IsNullOrWhiteSpace(error))
            {
                Emit("memory: очистка не выполнена без текста ошибки");
                return 1;
            }

            Emit("  очистка не выполнена: " + error);
        }

        return 0;
    }

    private static int Monitoring()
    {
        bool ok = true;

        var cfg = new AppConfig();
        cfg.Monitoring.Mode = "auto";

        var controller = new MonitoringController(() => cfg, () => false, _ => { });

        controller.EnterCenter();
        ok &= Report("auto: вход в Центр → пауза", controller.Level == PauseLevel.Soft);
        controller.LeaveCenter();
        ok &= Report("auto: выход → работа", controller.Level == PauseLevel.None);

        controller.StopNow(out string warn);
        ok &= Report("остановка → Stopped", controller.Level == PauseLevel.Stopped);
        ok &= Report("без кривых нет предупреждения", warn == null);
        controller.StartNow();
        ok &= Report("запуск → работа", controller.Level == PauseLevel.None);

        cfg.Monitoring.Mode = "always";
        controller.EnterCenter();
        ok &= Report("always: Центр не ставит паузу", controller.Level == PauseLevel.None);

        cfg.Monitoring.Mode = "manual";
        controller.EnterCenter();
        ok &= Report("manual: Центр не ставит паузу", controller.Level == PauseLevel.None);

        cfg.Monitoring.Mode = "auto";
        cfg.Monitoring.StopInTray = true;
        controller.TrayChanged(true);
        ok &= Report("трей: полная остановка", controller.Level == PauseLevel.Stopped);
        controller.TrayChanged(false);
        ok &= Report("возврат из трея: работа", controller.Level == PauseLevel.None);

        var withCurve = new MonitoringController(() => cfg, () => true, _ => { });
        withCurve.TrayChanged(true);
        ok &= Report("трей с активной кривой: не останавливается", withCurve.Level == PauseLevel.None);
        withCurve.StopNow(out string warn2);
        ok &= Report("остановка с кривой даёт предупреждение", !string.IsNullOrEmpty(warn2));

        controller.ManualToggle();
        controller.TrayChanged(false);
        ok &= Report("ручная пауза не снимается показом виджета", controller.Level == PauseLevel.Soft);
        controller.StartNow();

        cfg.Monitoring.Mode = "auto";
        controller.EnterCenter();
        controller.TrayChanged(false);
        ok &= Report("авто-пауза снимается показом виджета", controller.Level == PauseLevel.None);

        return ok ? 0 : 1;
    }

    private static string Mb(long bytes) => (bytes / 1024.0 / 1024.0).ToString("0");

    private static bool Report(string name, bool passed)
    {
        Emit((passed ? "  ok   " : "  FAIL ") + name);
        return passed;
    }
}
