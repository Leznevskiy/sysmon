using System;
using System.Collections.Generic;
using System.Linq;
using LibreHardwareMonitor.Hardware;

namespace SysMon;

/// <summary>
/// Конфиг по умолчанию собирается из того, что реально нашлось на машине:
/// при первом запуске приложение смотрит список датчиков и пишет config.json.
/// Дальше файл живёт своей жизнью — его правят руками или другой нейросетью.
/// </summary>
public static class Defaults
{
    public static AppConfig BuildFrom(IReadOnlyList<SensorInfo> sensors)
    {
        var cfg = new AppConfig { RefreshMs = 1000, Groups = new List<GroupConfig>() };
        var graphRows = new List<RowConfig>();

        var byHardware = sensors
            .Where(s => !string.IsNullOrEmpty(s.Hardware))
            .GroupBy(s => s.Hardware)
            .ToDictionary(g => g.Key, g => g.ToList());

        AddCpu(cfg, sensors, byHardware, graphRows);
        AddGpu(cfg, byHardware, graphRows);
        AddMemory(cfg);
        AddDisks(cfg, byHardware);
        AddDiskHealth(cfg, byHardware);
        AddFans(cfg, byHardware);
        AddHistory(cfg, graphRows);

        if (cfg.Groups.Count == 0 || cfg.Groups.All(g => g.Rows.Count == 0))
        {
            // совсем ничего не прочиталось — покажем хотя бы память и подсказку
            cfg.Groups.Clear();
            AddMemory(cfg);
            cfg.Groups.Add(new GroupConfig
            {
                Title = "Датчики",
                Rows = new List<RowConfig>
                {
                    new() { Label = "Проц / диски", Text = "нет доступа", Unit = "" },
                    new() { Label = "Запуск", Text = "от администратора" },
                },
            });
        }

        return cfg;
    }

    private static void AddCpu(AppConfig cfg, IReadOnlyList<SensorInfo> all, Dictionary<string, List<SensorInfo>> byHardware, List<RowConfig> graphRows)
    {
        SensorInfo total = all.FirstOrDefault(s => s.Type == SensorType.Load && s.Name == "CPU Total");
        if (total == null) return;

        List<SensorInfo> hs = byHardware.TryGetValue(total.Hardware, out var list) ? list : new List<SensorInfo>();

        var group = new GroupConfig { Title = "Процессор" };

        var temps = hs.Where(s => s.Type == SensorType.Temperature).ToList();
        SensorInfo temp = Pick(temps, "Tctl/Tdie")
                          ?? Pick(temps, "CPU Package")
                          ?? Pick(temps, "Core Max")
                          ?? Pick(temps, "Core Average")
                          ?? temps.FirstOrDefault();
        if (temp != null)
        {
            group.Rows.Add(new RowConfig { Label = "Температура", Id = temp.Id, Unit = "°", Decimals = 0, Warn = 80, Crit = 95 });
            graphRows.Add(new RowConfig { Label = "Температура CPU", Id = temp.Id, Unit = "°", Decimals = 0, Warn = 80, Crit = 95, Graph = true });
        }

        group.Rows.Add(new RowConfig { Label = "Загрузка", Id = total.Id, Unit = "%", Decimals = 0, Bar = 100 });
        graphRows.Add(new RowConfig { Label = "Загрузка CPU", Id = total.Id, Unit = "%", Decimals = 0, Bar = 100, Graph = true });

        if (hs.Any(s => s.Type == SensorType.Clock))
            group.Rows.Add(new RowConfig
            {
                Label = "Частота",
                Type = "Clock",
                Hardware = total.Hardware,
                Aggregate = "avg",
                Scale = 0.001,
                Decimals = 2,
                Unit = " ГГц",
            });

        SensorInfo power = hs.FirstOrDefault(s => s.Type == SensorType.Power && s.Name != null &&
                                                  s.Name.Contains("Package", StringComparison.OrdinalIgnoreCase));
        if (power != null)
            group.Rows.Add(new RowConfig { Label = "Потребление", Id = power.Id, Unit = " Вт", Decimals = 0 });

        cfg.Groups.Add(group);

        AddCpuDetail(cfg, byHardware, total.Hardware);
    }

    /// <summary>Подробности по процессору и плате: свёрнутая группа, строится по клику.</summary>
    private static void AddCpuDetail(AppConfig cfg, Dictionary<string, List<SensorInfo>> byHardware, string cpuHardware)
    {
        var rows = new List<RowConfig>();

        if (cpuHardware != null && byHardware.TryGetValue(cpuHardware, out List<SensorInfo> hs))
        {
            foreach (SensorInfo s in hs.Where(s => s.Type == SensorType.Temperature && s.Name != null &&
                                                   (s.Name.Contains("CCD", StringComparison.OrdinalIgnoreCase) ||
                                                    s.Name.Contains("Tdie", StringComparison.OrdinalIgnoreCase))))
                rows.Add(new RowConfig { Label = s.Name, Id = s.Id, Unit = "°", Decimals = 0, Warn = 85, Crit = 95 });

            foreach (SensorInfo s in hs.Where(s => s.Type == SensorType.Voltage && s.Name != null))
                rows.Add(new RowConfig { Label = s.Name, Id = s.Id, Unit = " В", Decimals = 3 });

            foreach (SensorInfo s in hs.Where(s => s.Type == SensorType.Clock && s.Name != null &&
                                                   s.Name.Contains("Core #", StringComparison.OrdinalIgnoreCase)))
                rows.Add(new RowConfig { Label = s.Name, Id = s.Id, Scale = 0.001, Decimals = 2, Unit = " ГГц" });

            foreach (SensorInfo s in hs.Where(s => s.Type == SensorType.Load && s.Name != null &&
                                                   s.Name.Contains("Core #", StringComparison.OrdinalIgnoreCase) &&
                                                   !s.Name.Contains("Thread", StringComparison.OrdinalIgnoreCase)))
                rows.Add(new RowConfig { Label = s.Name, Id = s.Id, Unit = "%", Decimals = 0, Bar = 100 });
        }

        // температуры платы (Super I/O): чипсет, VRM и т.п.
        foreach (var kv in byHardware)
        {
            if (kv.Key == cpuHardware) continue;

            bool isSuperIo = kv.Key.Contains("Nuvoton", StringComparison.OrdinalIgnoreCase) ||
                             kv.Key.Contains("ITE", StringComparison.OrdinalIgnoreCase) ||
                             kv.Key.Contains("Winbond", StringComparison.OrdinalIgnoreCase) ||
                             kv.Key.Contains("Fintek", StringComparison.OrdinalIgnoreCase);
            if (!isSuperIo) continue;

            foreach (SensorInfo s in kv.Value.Where(s => s.Type == SensorType.Temperature && s.Name != null))
                rows.Add(new RowConfig { Label = "Плата · " + s.Name, Id = s.Id, Unit = "°", Decimals = 0, Warn = 80, Crit = 95 });
        }

        if (rows.Count == 0) return;

        cfg.Groups.Add(new GroupConfig
        {
            Title = "Процессор подробно",
            Rows = rows.Take(18).ToList(),
            Collapsed = true,
        });
    }

    private static void AddGpu(AppConfig cfg, Dictionary<string, List<SensorInfo>> byHardware, List<RowConfig> graphRows)
    {
        // видеокартой считаем то железо, у которого есть датчик "GPU Core"
        KeyValuePair<string, List<SensorInfo>>? gpu = byHardware
            .Where(kv => kv.Value.Any(s => s.Type == SensorType.Temperature && s.Name == "GPU Core"))
            .OrderByDescending(kv => kv.Key.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(kv => kv.Key.Contains("Radeon", StringComparison.OrdinalIgnoreCase))
            .Cast<KeyValuePair<string, List<SensorInfo>>?>()
            .FirstOrDefault();

        if (gpu == null) return;
        List<SensorInfo> hs = gpu.Value.Value;

        var group = new GroupConfig { Title = "Видеокарта" };

        group.Rows.Add(new RowConfig { Label = "Ядро", Id = ByName(hs, SensorType.Temperature, "GPU Core"), Unit = "°", Decimals = 0, Warn = 78, Crit = 88 });

        string coreTemp = ByName(hs, SensorType.Temperature, "GPU Core");
        if (coreTemp != null)
            graphRows.Add(new RowConfig { Label = "Температура GPU", Id = coreTemp, Unit = "°", Decimals = 0, Warn = 78, Crit = 88, Graph = true });

        string junction = ByName(hs, SensorType.Temperature, "GPU Memory Junction");
        if (junction != null)
        {
            group.Rows.Add(new RowConfig { Label = "Память GDDR6X", Id = junction, Unit = "°", Decimals = 0, Warn = 90, Crit = 100 });
            graphRows.Add(new RowConfig { Label = "Память GPU", Id = junction, Unit = "°", Decimals = 0, Warn = 90, Crit = 100, Graph = true });
        }

        string hotspot = ByName(hs, SensorType.Temperature, "GPU Hot Spot");
        if (hotspot != null)
            group.Rows.Add(new RowConfig { Label = "Hotspot", Id = hotspot, Unit = "°", Decimals = 0, Warn = 90, Crit = 100 });

        string power = ByName(hs, SensorType.Power, "GPU Power");
        if (power != null)
        {
            group.Rows.Add(new RowConfig { Label = "Потребление", Id = power, Unit = " Вт", Decimals = 0 });
            graphRows.Add(new RowConfig { Label = "Потребление GPU", Id = power, Unit = " Вт", Decimals = 0, Graph = true });
        }

        string voltage = ByName(hs, SensorType.Voltage, "GPU Core Voltage");
        if (voltage != null)
            group.Rows.Add(new RowConfig { Label = "Напряжение", Id = voltage, Unit = " В", Decimals = 3 });
        else if (GpuVoltage.Available)
            group.Rows.Add(new RowConfig { Label = "Напряжение", Id = GpuVoltage.SensorId, Unit = " В", Decimals = 3 });

        string coreClock = ByName(hs, SensorType.Clock, "GPU Core");
        if (coreClock != null)
            group.Rows.Add(new RowConfig { Label = "Частота", Id = coreClock, Unit = " МГц", Decimals = 0 });

        string vramUsed = ByName(hs, SensorType.SmallData, "GPU Memory Used");
        string vramTotal = ByName(hs, SensorType.SmallData, "GPU Memory Total");
        if (vramUsed != null && vramTotal != null)
            group.Rows.Add(new RowConfig
            {
                Label = "VRAM",
                Combine = new[] { vramUsed, vramTotal },
                Scale = 0.001,
                Decimals = 1,
                Unit = " ГБ",
                BarOf = vramTotal,
            });

        string fan = ByName(hs, SensorType.Control, "GPU Fan") ?? ByName(hs, SensorType.Control, "Fan");
        if (fan != null)
            group.Rows.Add(new RowConfig { Label = "Вентилятор", Id = fan, Unit = "%", Decimals = 0 });

        cfg.Groups.Add(group);
    }

    private static void AddHistory(AppConfig cfg, List<RowConfig> graphRows)
    {
        if (graphRows.Count == 0) return;

        cfg.Groups.Add(new GroupConfig
        {
            Title = "История",
            Rows = graphRows,
            Collapsed = true, // сбор идёт только пока группа раскрыта
        });
    }

    private static void AddMemory(AppConfig cfg)
    {
        cfg.Groups.Add(new GroupConfig
        {
            Title = "Память",
            Rows = new List<RowConfig>
            {
                new()
                {
                    Label = "Занято",
                    Combine = new[] { "system/ram/used", "system/ram/total" },
                    Decimals = 1,
                    Unit = " ГБ",
                    BarOf = "system/ram/total",
                },
                new() { Label = "Частота", Id = "system/ram/speed", Unit = " МГц", Decimals = 0 },
            },
        });
    }

    private static void AddDisks(AppConfig cfg, Dictionary<string, List<SensorInfo>> byHardware)
    {
        var disks = byHardware
            .Where(kv => kv.Value.Any(s => s.Id.StartsWith("disk/", StringComparison.OrdinalIgnoreCase)))
            .ToList();

        if (disks.Count == 0) return;

        var group = new GroupConfig { Title = "Диски" };
        foreach (var disk in disks)
        {
            SensorInfo temp = disk.Value.FirstOrDefault(s =>
                s.Id.EndsWith("/temperature", StringComparison.OrdinalIgnoreCase));
            SensorInfo read = disk.Value.FirstOrDefault(s =>
                s.Id.EndsWith("/read", StringComparison.OrdinalIgnoreCase));
            SensorInfo write = disk.Value.FirstOrDefault(s =>
                s.Id.EndsWith("/write", StringComparison.OrdinalIgnoreCase));

            if (temp == null && read == null && write == null) continue;

            string name = Shorten(disk.Key);

            if (temp != null)
                group.Rows.Add(new RowConfig
                {
                    Label = name,
                    Id = temp.Id,
                    Unit = "°",
                    Decimals = 0,
                    Warn = 60,
                    Crit = 75,
                });

            if (read != null && write != null)
            {
                group.Rows.Add(new RowConfig
                {
                    Label = "↳ (чтение / запись)",
                    Combine = new[] { read.Id, write.Id },
                    Sep = " / ",
                    Unit = " МБ/с",
                    Decimals = 1,
                });
            }
            else if (read != null)
            {
                group.Rows.Add(new RowConfig
                {
                    Label = "↳ (чтение)",
                    Id = read.Id,
                    Unit = " МБ/с",
                    Decimals = 1,
                });
            }
            else if (write != null)
            {
                group.Rows.Add(new RowConfig
                {
                    Label = "↳ (запись)",
                    Id = write.Id,
                    Unit = " МБ/с",
                    Decimals = 1,
                });
            }
        }

        if (group.Rows.Count > 0) cfg.Groups.Add(group);
    }

    /// <summary>Здоровье NVMe: износ, ошибки, наработка — свёрнутая группа.</summary>
    private static void AddDiskHealth(AppConfig cfg, Dictionary<string, List<SensorInfo>> byHardware)
    {
        var rows = new List<RowConfig>();

        foreach (var kv in byHardware)
        {
            SensorInfo wear = kv.Value.FirstOrDefault(s => s.Id.EndsWith("/wear", StringComparison.OrdinalIgnoreCase));
            SensorInfo spare = kv.Value.FirstOrDefault(s => s.Id.EndsWith("/spare", StringComparison.OrdinalIgnoreCase));
            SensorInfo errors = kv.Value.FirstOrDefault(s => s.Id.EndsWith("/errors", StringComparison.OrdinalIgnoreCase));
            SensorInfo hours = kv.Value.FirstOrDefault(s => s.Id.EndsWith("/hours", StringComparison.OrdinalIgnoreCase));
            SensorInfo written = kv.Value.FirstOrDefault(s => s.Id.EndsWith("/written", StringComparison.OrdinalIgnoreCase));

            if (wear == null && errors == null && hours == null) continue;

            string name = kv.Key;
            if (name.Length > 14) name = name.Substring(0, 13) + "…";

            if (wear != null)
                rows.Add(new RowConfig { Label = name + " · износ", Id = wear.Id, Unit = "%", Decimals = 0, Warn = 80, Crit = 95 });

            if (spare != null)
                rows.Add(new RowConfig { Label = name + " · резерв", Id = spare.Id, Unit = "%", Decimals = 0 });

            if (errors != null)
                rows.Add(new RowConfig { Label = name + " · ошибки", Id = errors.Id, Decimals = 0, Warn = 1, Crit = 10 });

            if (hours != null)
                rows.Add(new RowConfig { Label = name + " · наработка", Id = hours.Id, Unit = " ч", Decimals = 0 });

            if (written != null)
                rows.Add(new RowConfig { Label = name + " · записано", Id = written.Id, Unit = " ТБ", Decimals = 1 });
        }

        if (rows.Count == 0) return;

        cfg.Groups.Add(new GroupConfig
        {
            Title = "Здоровье дисков",
            Rows = rows.Take(16).ToList(),
            Collapsed = true,
        });
    }

    private static void AddFans(AppConfig cfg, Dictionary<string, List<SensorInfo>> byHardware)
    {
        var rows = new List<RowConfig>();

        foreach (var kv in byHardware)
        {
            // управляемые каналы: ползунок вместо цифры
            foreach (SensorInfo s in kv.Value.Where(s => s.Type == SensorType.Control && s.CanControl).Take(6))
                rows.Add(new RowConfig
                {
                    Label = s.Name,
                    Id = s.Id,
                    Unit = "%",
                    Decimals = 0,
                    Control = true,
                    // готовая кривая: включается в config.json ("Enabled": true) или кнопкой «кривая»
                    Curve = new CurveConfig
                    {
                        Enabled = false,
                        Source = "cpu",
                        Points = new List<CurvePoint>
                        {
                            new() { Temp = 40, Percent = 30 },
                            new() { Temp = 55, Percent = 45 },
                            new() { Temp = 70, Percent = 70 },
                            new() { Temp = 80, Percent = 100 },
                        },
                    },
                });

            foreach (SensorInfo s in kv.Value.Where(s => s.Type == SensorType.Fan).Take(4))
                rows.Add(new RowConfig { Label = s.Name, Id = s.Id, Unit = " об/мин", Decimals = 0, Warn = 2200, Crit = 2800 });
        }

        if (rows.Count > 0)
            cfg.Groups.Add(new GroupConfig
            {
                Title = "Вентиляторы",
                Rows = rows.Take(10).ToList(),
                Collapsed = true, // по умолчанию свёрнуто: строки строятся только при раскрытии
            });
    }

    // ── мелкие помощники ───────────────────────────────────────────────────

    private static SensorInfo Pick(IEnumerable<SensorInfo> list, string namePart) =>
        list.FirstOrDefault(s => s.Name != null && s.Name.Contains(namePart, StringComparison.OrdinalIgnoreCase));

    private static string ByName(IEnumerable<SensorInfo> list, SensorType type, string namePart) =>
        list.FirstOrDefault(s => s.Type == type && s.Name != null &&
                                 s.Name.Equals(namePart, StringComparison.OrdinalIgnoreCase))?.Id
        ?? list.FirstOrDefault(s => s.Type == type && s.Name != null &&
                                    s.Name.Contains(namePart, StringComparison.OrdinalIgnoreCase))?.Id;

    private static string Shorten(string hardware)
    {
        if (string.IsNullOrEmpty(hardware)) return "диск";
        return hardware.Length <= 22 ? hardware : hardware.Substring(0, 21) + "…";
    }
}
