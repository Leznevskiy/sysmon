using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace SysMon;

/// <summary>Всё поведение виджета и список строк задаётся этим файлом. См. README.md.</summary>
public sealed class AppConfig
{
    /// <summary>Версия схемы: по ней можно аккуратно мигрировать старые файлы.</summary>
    public int SchemaVersion { get; set; } = 2;

    public int RefreshMs { get; set; } = 1000;

    /// <summary>Период опроса, когда виджет свёрнут в трей.</summary>
    public int TrayRefreshMs { get; set; } = 5000;

    /// <summary>Запускаться сразу в трее, без окна.</summary>
    public bool StartHidden { get; set; }

    public double Opacity { get; set; } = 0.96;
    public bool Topmost { get; set; } = true;
    public double Width { get; set; } = 262;

    /// <summary>Масштаб всего виджета (1 = обычный). Для больших мониторов.</summary>
    public double Scale { get; set; } = 1;
    /// <summary>-1 = встать в правый верхний угол основного экрана.</summary>
    public int LeftPx { get; set; } = -1;
    public int TopPx { get; set; } = -1;
    public List<GroupConfig> Groups { get; set; } = new();

    /// <summary>Файл был версии 1 и его надо перезаписать в версии 2.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool NeedsMigration { get; set; }

    /// <summary>Пауза опроса и поведение виджета, когда открыт Центр управления.</summary>
    public MonitoringConfig Monitoring { get; set; } = new();

    /// <summary>Схема питания и запомненные значения для возврата.</summary>
    public PowerConfig Power { get; set; } = new();

    /// <summary>Размер и последняя вкладка окна «Центр управления».</summary>
    public CenterConfig Center { get; set; } = new();
}

/// <summary>Режимы паузы мониторинга. Mode: auto | always | manual.</summary>
public sealed class MonitoringConfig
{
    /// <summary>auto — пауза при открытии Центра; always — мониторинг всегда включён; manual — только вручную.</summary>
    public string Mode { get; set; } = "auto";

    /// <summary>Полная остановка при уходе в трей (только если нет активных кривых).</summary>
    public bool StopInTray { get; set; }

    /// <summary>freeze — виджет остаётся с пометкой «пауза»; hide — виджет скрывается.</summary>
    public string WidgetWhilePaused { get; set; } = "freeze";
}

/// <summary>Схема питания и значения, которые надо вернуть кнопкой «Вернуть исходную».</summary>
public sealed class PowerConfig
{
    public string OriginalSchemeGuid { get; set; }
    public int? OriginalMinState { get; set; }
    public int? OriginalMaxState { get; set; }
    public int? OriginalBoostMode { get; set; }

    /// <summary>GUID созданной нами копии «Игровая (SysMon)».</summary>
    public string GameSchemeGuid { get; set; }

    public int MinState { get; set; } = 5;
    public int MaxState { get; set; } = 100;

    /// <summary>0 — выкл., 1 — вкл., 2 — агрессивный, 3 — эффективный, 4 — эффективный агрессивный.</summary>
    public int BoostMode { get; set; } = 1;

    /// <summary>Возвращать исходную схему при выходе из программы.</summary>
    public bool RestoreOnExit { get; set; }
}

/// <summary>Окно «Центр управления»: размер и последняя открытая вкладка.</summary>
public sealed class CenterConfig
{
    public double Width { get; set; } = 900;
    public double Height { get; set; } = 700;
    public int LastTab { get; set; }
}

public sealed class GroupConfig
{
    public string Title { get; set; } = "";
    public List<RowConfig> Rows { get; set; } = new();

    /// <summary>Группа свёрнута при запуске: строки не строятся, пока её не раскрыть.</summary>
    public bool Collapsed { get; set; }
}

/// <summary>Кривая вентилятора: при какой температуре какой процент.</summary>
public sealed class CurveConfig
{
    /// <summary>Включена ли кривая при запуске (кнопкой в виджете можно включить на сессию).</summary>
    public bool Enabled { get; set; }

    /// <summary>Источник температуры: cpu, gpu, gpu-mem или точный id датчика.</summary>
    public string Source { get; set; } = "cpu";

    public List<CurvePoint> Points { get; set; } = new();

    /// <summary>Мёртвая зона в градусах: мельче — не трогаем вентилятор.</summary>
    public double Hysteresis { get; set; } = 2;

    /// <summary>Максимальное изменение в процентах за один шаг (плавность).</summary>
    public double MaxStep { get; set; } = 10;
}

public sealed class CurvePoint
{
    public double Temp { get; set; }
    public double Percent { get; set; }
}

/// <summary>
/// Одна строка виджета. Датчик ищется либо по точному Id, либо по фильтрам
/// (Type / Name / Hardware / Index) — тогда работает и после обновления библиотеки.
/// </summary>
public sealed class RowConfig
{
    public string Label { get; set; } = "";

    /// <summary>Точный идентификатор датчика, напр. "/cpu/0/temperature/0".</summary>
    public string Id { get; set; }

    /// <summary>Тип датчика: Temperature, Load, Clock, Power, Voltage, Data, SmallData, Throughput, Fan, Control, Level.</summary>
    public string Type { get; set; }

    /// <summary>Подстрока имени датчика (регистр не важен).</summary>
    public string Name { get; set; }

    /// <summary>Подстрока имени железа, к которому относится датчик.</summary>
    public string Hardware { get; set; }

    /// <summary>Если под фильтр попало несколько датчиков — какой брать (0 = первый).</summary>
    public int Index { get; set; }

    /// <summary>Свести несколько найденных датчиков в одно число: avg, max или sum.</summary>
    public string Aggregate { get; set; }

    /// <summary>Несколько Id, которые склеиваются в одну строку: "21.4 / 32 ГБ".</summary>
    public string[] Combine { get; set; }
    public string Sep { get; set; } = " / ";

    /// <summary>Готовая строка без датчика (для того, что физически не читается).</summary>
    public string Text { get; set; }

    public string Unit { get; set; } = "";
    public double Scale { get; set; } = 1;
    public int Decimals { get; set; }

    /// <summary>Максимум полоски заполнения. null — без полоски.</summary>
    public double? Bar { get; set; }

    /// <summary>Id датчика, чьё значение служит максимумом полоски ("занято из всего").</summary>
    public string BarOf { get; set; }
    public double? Warn { get; set; }
    public double? Crit { get; set; }

    /// <summary>Строка скрыта, но остаётся в конфиге.</summary>
    public bool Hidden { get; set; }

    /// <summary>Строка управляет вентилятором: управление открывается в окне «Вентиляторы».</summary>
    public bool Control { get; set; }

    /// <summary>Нижняя граница процента для кривой (0 — без ограничения).</summary>
    public double MinPercent { get; set; } = 20;

    /// <summary>Последний ручной процент. null — канал под BIOS или кривой.</summary>
    public double? ManualPercent { get; set; }

    /// <summary>Кривая «температура → процент». Задаётся вручную; применяется фоново.</summary>
    public CurveConfig Curve { get; set; }

    /// <summary>Строка рисуется как график: история значения за GraphSeconds.</summary>
    public bool Graph { get; set; }

    /// <summary>Сколько секунд истории держать (по умолчанию 120).</summary>
    public int GraphSeconds { get; set; } = 120;

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsStatic => !string.IsNullOrWhiteSpace(Text);
    [System.Text.Json.Serialization.JsonIgnore]
    public bool HasLookup => !string.IsNullOrWhiteSpace(Id) || (Combine != null && Combine.Length > 0)
                             || !string.IsNullOrWhiteSpace(Type) || !string.IsNullOrWhiteSpace(Name);
}

public static class ConfigStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = true,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string PathInAppDir => Path.Combine(AppContext.BaseDirectory, "config.json");
    public static string BackupPathInAppDir => Path.Combine(AppContext.BaseDirectory, "config.bak.json");

    /// <summary>
    /// Читает конфиг с защитой: битый файл не затирается, пробуем резервную копию,
    /// значения подрезаются до разумных пределов. null — файла нет или он нечитаем
    /// (тогда вызывающий собирает конфиг заново).
    /// </summary>
    public static AppConfig LoadSafe(string path, out string warning)
    {
        warning = null;
        if (!File.Exists(path)) return null;

        try
        {
            AppConfig cfg = Deserialize(File.ReadAllText(path, Encoding.UTF8));
            if (cfg == null) throw new JsonException("пустой файл");
            Validate(cfg);
            return cfg;
        }
        catch (Exception ex)
        {
            string backup = Path.Combine(Path.GetDirectoryName(path) ?? ".", "config.bak.json");

            if (File.Exists(backup))
            {
                try
                {
                    AppConfig cfg = Deserialize(File.ReadAllText(backup, Encoding.UTF8));
                    if (cfg != null)
                    {
                        Validate(cfg);
                        Quarantine(path);
                        warning = "config.json был повреждён — восстановлен из резервной копии.\n" +
                                  "Битый файл сохранён рядом как config.broken-…json";
                        return cfg;
                    }
                }
                catch { /* копия тоже битая — идём дальше */ }
            }

            Quarantine(path);
            warning = "config.json не читается (" + ex.Message + ").\n" +
                      "Файл сохранён рядом как config.broken-…json, настройки собраны заново.";
            return null;
        }
    }

    /// <summary>Читает произвольный файл (для импорта); null — не читается.</summary>
    public static AppConfig TryLoadFile(string path)
    {
        try
        {
            AppConfig cfg = Deserialize(File.ReadAllText(path, Encoding.UTF8));
            if (cfg == null) return null;
            Validate(cfg);
            return cfg;
        }
        catch
        {
            return null;
        }
    }

    public static AppConfig TryLoad(string path) => TryLoadFile(path);

    public static AppConfig Load(string path)
    {
        AppConfig cfg = TryLoad(path);
        if (cfg != null) return cfg;

        var fresh = Defaults.BuildFrom(Array.Empty<SensorInfo>());
        Save(path, fresh);
        return fresh;
    }

    public static AppConfig Clone(AppConfig cfg)
    {
        string json = JsonSerializer.Serialize(cfg, Options);
        return JsonSerializer.Deserialize<AppConfig>(json, Options) ?? new AppConfig();
    }

    /// <summary>
    /// Копирует содержимое одного конфига в другой, не заменяя объект.
    /// Нужно, чтобы окна, держащие ссылку на живой AppConfig, не теряли правки.
    /// </summary>
    public static void CopyInto(AppConfig target, AppConfig source)
    {
        if (target == null || source == null) return;

        target.SchemaVersion = source.SchemaVersion;
        target.RefreshMs = source.RefreshMs;
        target.TrayRefreshMs = source.TrayRefreshMs;
        target.StartHidden = source.StartHidden;
        target.Opacity = source.Opacity;
        target.Topmost = source.Topmost;
        target.Width = source.Width;
        target.Scale = source.Scale;
        target.LeftPx = source.LeftPx;
        target.TopPx = source.TopPx;
        target.Groups = source.Groups;
        target.Monitoring = source.Monitoring;
        target.Power = source.Power;
        target.Center = source.Center;
    }

    /// <summary>
    /// Сохраняет атомарно: пишем во временный файл, старый уходит в резервную копию,
    /// затем замена. Если запись не удалась — возвращаем false, файл остаётся целым.
    /// </summary>
    public static bool Save(string path, AppConfig config)
    {
        try
        {
            string json = JsonSerializer.Serialize(config, Options);
            string dir = Path.GetDirectoryName(path) ?? ".";
            string temp = path + ".tmp";

            File.WriteAllText(temp, json, new UTF8Encoding(false));

            if (File.Exists(path))
            {
                string backup = Path.Combine(dir, "config.bak.json");
                try { File.Copy(path, backup, true); } catch { /* бэкап не критичен */ }

                try
                {
                    File.Replace(temp, path, null);
                }
                catch
                {
                    File.Copy(temp, path, true);
                    File.Delete(temp);
                }
            }
            else
            {
                File.Move(temp, path);
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Подрезает значения, чтобы правки руками не ломали запуск.</summary>
    private static void Validate(AppConfig cfg)
    {
        if (cfg.SchemaVersion < 2) cfg.NeedsMigration = true;
        cfg.SchemaVersion = Math.Max(2, cfg.SchemaVersion);
        cfg.RefreshMs = Math.Clamp(cfg.RefreshMs <= 0 ? 1000 : cfg.RefreshMs, 250, 5000);
        cfg.TrayRefreshMs = Math.Clamp(cfg.TrayRefreshMs <= 0 ? 5000 : cfg.TrayRefreshMs, 1000, 60000);
        cfg.Width = Math.Clamp(cfg.Width <= 0 ? 262 : cfg.Width, 180, 600);
        cfg.Scale = Math.Clamp(cfg.Scale <= 0 ? 1 : cfg.Scale, 0.6, 2.5);
        cfg.Opacity = Math.Clamp(cfg.Opacity <= 0 ? 0.96 : cfg.Opacity, 0.3, 1.0);

        cfg.Monitoring ??= new MonitoringConfig();
        cfg.Power ??= new PowerConfig();
        cfg.Center ??= new CenterConfig();

        string mode = (cfg.Monitoring.Mode ?? "").Trim().ToLowerInvariant();
        cfg.Monitoring.Mode = mode is "auto" or "always" or "manual" ? mode : "auto";

        string widget = (cfg.Monitoring.WidgetWhilePaused ?? "").Trim().ToLowerInvariant();
        cfg.Monitoring.WidgetWhilePaused = widget is "freeze" or "hide" ? widget : "freeze";

        cfg.Power.MinState = Math.Clamp(cfg.Power.MinState, 5, 100);
        cfg.Power.MaxState = Math.Clamp(cfg.Power.MaxState, 5, 100);
        if (cfg.Power.MinState > cfg.Power.MaxState) cfg.Power.MinState = cfg.Power.MaxState;
        cfg.Power.BoostMode = Math.Clamp(cfg.Power.BoostMode, 0, 4);

        if (cfg.Power.OriginalMinState.HasValue)
            cfg.Power.OriginalMinState = Math.Clamp(cfg.Power.OriginalMinState.Value, 0, 100);
        if (cfg.Power.OriginalMaxState.HasValue)
            cfg.Power.OriginalMaxState = Math.Clamp(cfg.Power.OriginalMaxState.Value, 0, 100);
        if (cfg.Power.OriginalBoostMode.HasValue)
            cfg.Power.OriginalBoostMode = Math.Clamp(cfg.Power.OriginalBoostMode.Value, 0, 4);

        cfg.Center.Width = Math.Clamp(cfg.Center.Width <= 0 ? 900 : cfg.Center.Width, 600, 1600);
        cfg.Center.Height = Math.Clamp(cfg.Center.Height <= 0 ? 700 : cfg.Center.Height, 500, 1200);
        cfg.Center.LastTab = Math.Clamp(cfg.Center.LastTab, 0, 2);

        cfg.Groups ??= new List<GroupConfig>();

        foreach (GroupConfig group in cfg.Groups)
        {
            if (group == null) continue;
            group.Rows ??= new List<RowConfig>();

            foreach (RowConfig row in group.Rows)
            {
                if (row == null) continue;
                row.Decimals = Math.Clamp(row.Decimals, 0, 3);
                if (row.Scale == 0) row.Scale = 1;
                row.GraphSeconds = Math.Clamp(row.GraphSeconds <= 0 ? 120 : row.GraphSeconds, 10, 3600);

                if (row.Curve != null)
                {
                    row.Curve.Hysteresis = Math.Clamp(row.Curve.Hysteresis <= 0 ? 2 : row.Curve.Hysteresis, 1, 20);
                    row.Curve.MaxStep = Math.Clamp(row.Curve.MaxStep <= 0 ? 10 : row.Curve.MaxStep, 1, 50);
                    row.Curve.Points ??= new List<CurvePoint>();

                    foreach (CurvePoint point in row.Curve.Points)
                    {
                        if (point == null) continue;
                        point.Temp = Math.Clamp(point.Temp, 0, 120);
                        point.Percent = Math.Clamp(point.Percent, 0, 100);
                    }

                    row.Curve.Points.RemoveAll(p => p == null);
                    row.Curve.Points = NormalizeCurve(row.Curve.Points, Math.Clamp(row.MinPercent, 0, 100));
                }

                row.MinPercent = Math.Clamp(row.MinPercent, 0, 100);
                if (row.ManualPercent.HasValue)
                    row.ManualPercent = Math.Clamp(row.ManualPercent.Value, 0, 100);
            }
        }
    }

    /// <summary>
    /// Приводит кривую в рабочее состояние: точки по возрастанию температуры, без дубликатов,
    /// проценты не ниже минимального. Мусор из ручной правки не должен ломать движок.
    /// </summary>
    public static List<CurvePoint> NormalizeCurve(IEnumerable<CurvePoint> points, double minPercent)
    {
        var clean = new List<CurvePoint>();

        foreach (CurvePoint point in (points ?? Enumerable.Empty<CurvePoint>())
                     .Where(p => p != null)
                     .OrderBy(p => p.Temp))
        {
            double temp = Math.Clamp(Math.Round(point.Temp), 0, 120);
            double percent = Math.Clamp(point.Percent, minPercent, 100);

            if (clean.Count > 0 && Math.Abs(temp - clean[^1].Temp) < 0.5)
            {
                // две точки на одной температуре — оставляем большую, чтобы не было скачка вниз
                clean[^1].Percent = Math.Max(clean[^1].Percent, percent);
                continue;
            }

            clean.Add(new CurvePoint { Temp = temp, Percent = percent });
        }

        return clean.Take(24).ToList();
    }

    private static AppConfig Deserialize(string json) =>
        JsonSerializer.Deserialize<AppConfig>(json, Options);

    /// <summary>Битый файл не удаляем, а отодвигаем рядом с отметкой времени.</summary>
    private static void Quarantine(string path)
    {
        try
        {
            string dir = Path.GetDirectoryName(path) ?? ".";
            string name = Path.GetFileNameWithoutExtension(path);
            string target = Path.Combine(dir, $"{name}.broken-{DateTime.Now:yyyyMMdd-HHmmss}.json");

            int suffix = 1;
            while (File.Exists(target))
                target = Path.Combine(dir, $"{name}.broken-{DateTime.Now:yyyyMMdd-HHmmss}-{suffix++}.json");

            File.Move(path, target);
        }
        catch { /* не смогли — не страшно */ }
    }
}
