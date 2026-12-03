using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LibreHardwareMonitor.Hardware;

namespace SysMon;

/// <summary>Один датчик: метаданные + последнее значение.</summary>
public sealed class SensorInfo
{
    public string Id { get; init; } = "";
    public string Hardware { get; init; } = "";
    public string Name { get; init; } = "";
    public SensorType Type { get; init; }
    public string Unit { get; init; } = "";
    /// <summary>Последнее прочитанное значение. null — датчик не отдал число.</summary>
    public float? Value { get; set; }

    /// <summary>Можно ли управлять этим каналом (вентилятор).</summary>
    public bool CanControl { get; set; }

    /// <summary>Сейчас канал в ручном (программном) режиме.</summary>
    public bool SoftwareControl { get; set; }

    public override string ToString() =>
        $"{Id}\t{Type}\t{Name}\t{(Value.HasValue ? Value.Value.ToString("0.###") : "-")}\t{Hardware}";
}

/// <summary>
/// Обёртка над LibreHardwareMonitor. Всё чтение идёт в одном фоновом потоке,
/// UI только забирает готовый снимок — поэтому внутри можно не бояться гонок.
/// </summary>
public sealed class SensorService : IDisposable
{
    private readonly object _sync = new();
    private readonly Dictionary<string, SensorInfo> _infos = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ISensor> _live = new(StringComparer.OrdinalIgnoreCase);

    private Computer _computer;
    private Thread _worker;
    private volatile bool _stop;
    private volatile string _status = "запуск…";

    public int RefreshMs { get; set; } = 1000;

    /// <summary>Открыт ли драйвер (нет прав администратора — не откроется).</summary>
    public bool DriverOk { get; private set; }
    public string Status { get { lock (_sync) return _status; } }

    public void Start()
    {
        if (_worker != null) return;
        _worker = new Thread(Loop) { IsBackground = true, Name = "sensors" };
        _worker.Start();
    }

    private void Loop()
    {
        try
        {
            _computer = new Computer
            {
                IsCpuEnabled = true,
                IsGpuEnabled = true,
                IsMemoryEnabled = true,
                IsMotherboardEnabled = true,
                IsStorageEnabled = false, // диски читаем сами, см. DiskSensors.cs
                IsControllerEnabled = false, // T-Balancer/Aquacomputer — на десктопе обычно не нужны
                IsBatteryEnabled = false,
                IsPsuEnabled = false,
                IsNetworkEnabled = false,
            };
            _computer.Open();
            DriverOk = true;
        }
        catch (Exception ex)
        {
            DriverOk = false;
            SetStatus("ошибка драйвера: " + ex.Message);
            LogError(ex);
        }

        var visitor = new UpdateVisitor();

        while (!_stop)
        {
            try
            {
                if (_computer != null)
                {
                    _computer.Accept(visitor);
                    Collect(_computer);
                    if (DriverOk) SetStatus(null);
                }
            }
            catch (Exception ex)
            {
                SetStatus("ошибка чтения: " + ex.Message);
            }

            // память читается без драйвера — обновляем её в любом случае
            try { SystemValues.Update(); } catch { /* останутся прошлые значения */ }
            try { DiskSensors.Update(); } catch { /* диск мог отвалиться */ }
            try { GpuVoltage.Update(); } catch { /* нет NVIDIA или драйвера */ }

            Thread.Sleep(Math.Max(200, RefreshMs));
        }
    }

    private void SetStatus(string s)
    {
        lock (_sync) _status = s;
    }

    private static void LogError(Exception ex)
    {
        try
        {
            System.IO.File.AppendAllText(
                System.IO.Path.Combine(AppContext.BaseDirectory, "error.log"),
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {ex}\r\n\r\n");
        }
        catch { }
    }

    private void Collect(Computer computer)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Walk(IHardware hw)
        {
            foreach (ISensor s in hw.Sensors)
            {
                string id = s.Identifier.ToString() ?? "";
                if (id.Length == 0) continue;
                seen.Add(id);
                lock (_sync)
                {
                    _live[id] = s;

                    if (_infos.TryGetValue(id, out var info))
                    {
                        info.Value = s.Value;
                        info.CanControl = s.Control != null;
                        info.SoftwareControl = s.Control?.ControlMode == ControlMode.Software;
                    }
                    else
                    {
                        _infos[id] = new SensorInfo
                        {
                            Id = id,
                            Hardware = hw.Name,
                            Name = s.Name,
                            Type = s.SensorType,
                            Unit = UnitFor(s.SensorType),
                            Value = s.Value,
                            CanControl = s.Control != null,
                            SoftwareControl = s.Control?.ControlMode == ControlMode.Software,
                        };
                    }
                }
            }
            foreach (IHardware sub in hw.SubHardware) Walk(sub);
        }

        foreach (IHardware hw in computer.Hardware) Walk(hw);

        // Датчик, который пропал (например, отключили диск), помечаем как отсутствующий.
        lock (_sync)
        {
            foreach (var kv in _infos)
                if (!seen.Contains(kv.Key)) kv.Value.Value = null;
        }
    }

    private static string UnitFor(SensorType t) => t switch
    {
        SensorType.Temperature => "°C",
        SensorType.Load or SensorType.Control or SensorType.Level => "%",
        SensorType.Clock => "МГц",
        SensorType.Power => "Вт",
        SensorType.Voltage => "В",
        SensorType.Data => "ГБ",
        SensorType.SmallData => "МБ",
        SensorType.Throughput => "МБ/с",
        SensorType.Fan => "об/мин",
        SensorType.Frequency => "Гц",
        _ => ""
    };

    /// <summary>Снимок всех датчиков (включая псевдодатчики системы).</summary>
    public IReadOnlyList<SensorInfo> Snapshot()
    {
        lock (_sync)
        {
            var list = _infos.Values.ToList();
            list.AddRange(SystemValues.Sensors());
            list.AddRange(DiskSensors.Sensors());
            if (GpuVoltage.Available) list.Add(GpuVoltage.Sensor());
            return list;
        }
    }

    public SensorInfo Find(string id)
    {
        lock (_sync)
        {
            if (_infos.TryGetValue(id, out var info)) return info;
        }
        return SystemValues.Sensors().Concat(DiskSensors.Sensors())
            .Concat(GpuVoltage.Available ? new[] { GpuVoltage.Sensor() } : Array.Empty<SensorInfo>())
            .FirstOrDefault(s => s.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
    }

    public void Dispose()
    {
        Shutdown();
    }

    /// <summary>
    /// Полная остановка: поток, драйвер и вентиляторы возвращаются BIOS.
    /// После этого экземпляр больше не используется — MainWindow создаёт новый.
    /// </summary>
    public void Shutdown()
    {
        _stop = true;

        try { _worker?.Join(2000); } catch { /* поток мог уже завершиться */ }

        ResetAllControls();

        lock (_sync)
        {
            _live.Clear();
            _infos.Clear();
        }

        try { _computer?.Close(); } catch { /* драйвер мог не открыться */ }

        DiskPerformance.Dispose();

        _worker = null;
        _computer = null;
        DriverOk = false;
    }

    // ── управление вентиляторами ───────────────────────────────────────────

    /// <summary>Есть ли у датчика аппаратный канал управления.</summary>
    public bool CanControl(string id)
    {
        lock (_sync)
            return _live.TryGetValue(id, out ISensor sensor) && sensor.Control != null;
    }

    /// <summary>Перевести канал в ручной режим и задать процент (0…100).</summary>
    public bool SetControl(string id, float percent)
    {
        lock (_sync)
        {
            if (!_live.TryGetValue(id, out ISensor sensor) || sensor.Control == null) return false;

            try
            {
                IControl control = sensor.Control;
                float value = Math.Clamp(percent, control.MinSoftwareValue, control.MaxSoftwareValue);
                control.SetSoftware(value);
                return true;
            }
            catch
            {
                return false;
            }
        }
    }

    /// <summary>Вернуть канал под управление BIOS.</summary>
    public bool ResetControl(string id)
    {
        lock (_sync)
        {
            if (!_live.TryGetValue(id, out ISensor sensor) || sensor.Control == null) return false;

            try
            {
                sensor.Control.SetDefault();
                return true;
            }
            catch
            {
                return false;
            }
        }
    }

    /// <summary>Перед выходом вернуть все вентиляторы BIOS, иначе они останутся на ручном проценте.</summary>
    public void ResetAllControls()
    {
        lock (_sync)
        {
            foreach (ISensor sensor in _live.Values)
            {
                try
                {
                    if (sensor.Control != null && sensor.Control.ControlMode == ControlMode.Software)
                        sensor.Control.SetDefault();
                }
                catch { /* канал мог исчезнуть */ }
            }
        }
    }

    private sealed class UpdateVisitor : IVisitor
    {
        public void VisitComputer(IComputer computer) => computer.Traverse(this);

        public void VisitHardware(IHardware hardware)
        {
            hardware.Update();
            foreach (IHardware sub in hardware.SubHardware) sub.Accept(this);
        }

        public void VisitSensor(ISensor sensor) { }
        public void VisitParameter(IParameter parameter) { }
    }
}
