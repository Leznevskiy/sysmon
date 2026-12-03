using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using LibreHardwareMonitor.Hardware;
using Microsoft.Win32.SafeHandles;

namespace SysMon;

/// <summary>
/// Температуры дисков читаются напрямую через DeviceIoControl.
/// Штатный путь библиотеки идёт через WMI и на части машин не находит диски вовсе,
/// поэтому здесь свой перечислитель (WMI — только чтобы узнать список PhysicalDrive).
/// </summary>
public static class DiskSensors
{
    private const uint IoctlStorageQueryProperty = 0x002D1400;

    private const int StorageDeviceTemperatureProperty = 52;
    private const int StorageDeviceProtocolSpecificProperty = 50;
    private const int StorageAdapterProtocolSpecificProperty = 49;
    private const int PropertyStandardQuery = 0;

    private const int ProtocolTypeNvme = 3;
    private const int NvmeDataTypeLogPage = 2;
    private const int NvmeHealthLogPage = 0x02;

    private static readonly object _sync = new();
    private static List<DiskInfo> _disks = new();
    private static bool _enumerated;

    public static void Update()
    {
        // скорости читаются через Performance Counters (см. DiskPerformance.cs);
        // для отсутствующего в счётчиках диска значения останутся пустыми
        Dictionary<int, (float? Read, float? Write)> speeds = DiskPerformance.Read();

        lock (_sync)
        {
            if (!_enumerated)
            {
                _disks = Enumerate();
                _enumerated = true;
            }

            foreach (DiskInfo disk in _disks)
            {
                ReadDiskData(disk.DevicePath, disk);

                if (speeds.TryGetValue(disk.Index, out (float? Read, float? Write) speed))
                {
                    disk.ReadMb = speed.Read;
                    disk.WriteMb = speed.Write;
                }
                else
                {
                    disk.ReadMb = null;
                    disk.WriteMb = null;
                }

                disk.TempSensor.Value = disk.TemperatureC;
                disk.ReadSensor.Value = disk.ReadMb;
                disk.WriteSensor.Value = disk.WriteMb;

                if (disk.HealthSensors != null)
                {
                    disk.HealthSensors[0].Value = disk.Wear;
                    disk.HealthSensors[1].Value = disk.Spare;
                    disk.HealthSensors[2].Value = disk.MediaErrors.HasValue ? disk.MediaErrors.Value : null;
                    disk.HealthSensors[3].Value = disk.Hours.HasValue ? disk.Hours.Value : null;
                    disk.HealthSensors[4].Value = disk.WrittenTb.HasValue ? (float)disk.WrittenTb.Value : null;
                }
            }
        }
    }

    public static IReadOnlyList<SensorInfo> Sensors()
    {
        lock (_sync)
        {
            var list = new List<SensorInfo>(_disks.Count * 8);
            foreach (DiskInfo disk in _disks)
            {
                list.Add(disk.TempSensor);
                list.Add(disk.ReadSensor);
                list.Add(disk.WriteSensor);

                if (disk.HealthSensors != null)
                    list.AddRange(disk.HealthSensors);
            }
            return list;
        }
    }

    public static int Count
    {
        get { lock (_sync) return _disks.Count; }
    }

    private static List<DiskInfo> Enumerate()
    {
        var result = new List<DiskInfo>();
        try
        {
            using var searcher = new System.Management.ManagementObjectSearcher(
                "SELECT DeviceID, Model, Index, MediaType FROM Win32_DiskDrive");

            foreach (System.Management.ManagementBaseObject drive in searcher.Get())
            {
                string deviceId = drive["DeviceID"] as string;
                if (string.IsNullOrEmpty(deviceId)) continue;

                string mediaType = drive["MediaType"] as string ?? "";
                if (mediaType.Contains("Removable", StringComparison.OrdinalIgnoreCase)) continue;

                int index = drive["Index"] != null ? Convert.ToInt32(drive["Index"]) : result.Count;
                string model = (drive["Model"] as string ?? "диск").Trim();

                result.Add(new DiskInfo
                {
                    DevicePath = deviceId,
                    Model = model,
                    Index = index,
                    TempSensor = new SensorInfo
                    {
                        Id = $"disk/{index}/temperature",
                        Hardware = model,
                        Name = "Температура",
                        Type = SensorType.Temperature,
                        Unit = "°C",
                    },
                    ReadSensor = new SensorInfo
                    {
                        Id = $"disk/{index}/read",
                        Hardware = model,
                        Name = "Чтение",
                        Type = SensorType.Throughput,
                        Unit = "МБ/с",
                    },
                    WriteSensor = new SensorInfo
                    {
                        Id = $"disk/{index}/write",
                        Hardware = model,
                        Name = "Запись",
                        Type = SensorType.Throughput,
                        Unit = "МБ/с",
                    },
                });
            }
        }
        catch (Exception ex)
        {
            try
            {
                System.IO.File.AppendAllText(
                    System.IO.Path.Combine(AppContext.BaseDirectory, "error.log"),
                    $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] disk-enum: {ex.GetType().Name}: {ex.Message}\r\n");
            }
            catch { }
        }

        return result;
    }

    private static void ReadDiskData(string devicePath, DiskInfo disk)
    {
        using SafeHandle handle = OpenDevice(devicePath);
        if (handle.IsInvalid) return;

        float? temperature = ReadTemperatureProperty(handle);

        byte[] log = ReadNvmeHealthLog(handle);
        if (log != null)
        {
            if (!temperature.HasValue)
            {
                int kelvin = BitConverter.ToUInt16(log, 1);
                float celsius = kelvin - 273.15f;
                if (celsius is > -20 and < 150) temperature = celsius;
            }

            disk.Wear = log[5];
            disk.Spare = log[3];
            disk.MediaErrors = ReadU128(log, 160);
            disk.Hours = ReadU128(log, 128);
            disk.WrittenTb = ReadU128(log, 48) * 512000.0 / 1e12;

            EnsureHealthSensors(disk);
        }

        if (temperature is > -20 and < 150) disk.TemperatureC = temperature;
    }

    /// <summary>Сенсоры здоровья создаём один раз и только если диск реально отдал SMART-лог.</summary>
    private static void EnsureHealthSensors(DiskInfo disk)
    {
        if (disk.HealthSensors != null) return;

        disk.HealthSensors = new List<SensorInfo>
        {
            new() { Id = $"disk/{disk.Index}/wear", Hardware = disk.Model, Name = "Износ", Type = SensorType.Load, Unit = "%" },
            new() { Id = $"disk/{disk.Index}/spare", Hardware = disk.Model, Name = "Резерв", Type = SensorType.Load, Unit = "%" },
            new() { Id = $"disk/{disk.Index}/errors", Hardware = disk.Model, Name = "Ошибки", Type = SensorType.Data, Unit = "" },
            new() { Id = $"disk/{disk.Index}/hours", Hardware = disk.Model, Name = "Наработка", Type = SensorType.Data, Unit = " ч" },
            new() { Id = $"disk/{disk.Index}/written", Hardware = disk.Model, Name = "Записано", Type = SensorType.Data, Unit = " ТБ" },
        };
    }

    /// <summary>Права на PhysicalDrive зависят от системы: пробуем по убыванию.</summary>
    private static SafeHandle OpenDevice(string devicePath)
    {
        uint[] accessModes = { GenericRead, FileReadAttributes, 0 };

        foreach (uint access in accessModes)
        {
            SafeFileHandle handle = CreateFile(devicePath, access,
                FileShareRead | FileShareWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);

            if (!handle.IsInvalid)
            {
                return handle;
            }

            int error = Marshal.GetLastWin32Error();
            handle.Dispose();
        }

        return new SafeFileHandle(IntPtr.Zero, true);
    }

    /// <summary>Штатный IOCTL Windows: StorageDeviceTemperatureProperty.</summary>
    private static float? ReadTemperatureProperty(SafeHandle handle)
    {
        byte[] query = new byte[12];
        WriteInt(query, 0, StorageDeviceTemperatureProperty);
        WriteInt(query, 4, PropertyStandardQuery);

        byte[] output = new byte[512];
        bool ok = DeviceIoControl(handle, IoctlStorageQueryProperty, query, query.Length,
                             output, output.Length, out int returned, IntPtr.Zero);
        if (!ok) return null;

        if (returned < 16) return null;

        // Структура STORAGE_TEMPERATURE_DATA_DESCRIPTOR в разных сборках Windows
        // имеет разный размер заголовка, поэтому пробуем известные раскладки.
        int infoCount = BitConverter.ToUInt16(output, 12);
        if (infoCount is < 1 or > 64) return null;

        (int header, int stride)[] layouts = { (24, 16), (16, 12), (16, 16), (20, 16) };

        foreach ((int header, int stride) in layouts)
        {
            for (int i = 0; i < infoCount; i++)
            {
                int offset = header + i * stride;
                if (offset + 4 > returned) break;

                short value = BitConverter.ToInt16(output, offset + 2);
                if (value is > 0 and < 120) return value;
            }
        }

        return null;
    }

    /// <summary>NVMe: лог-страница SMART/Health (512 байт) или null, если диск её не отдаёт.</summary>
    private static byte[] ReadNvmeHealthLog(SafeHandle handle)
    {
        // рабочий вариант: заголовок запроса 8 байт (PropertyId + QueryType)
        byte[] log = TryNvmeQuery(handle, StorageDeviceProtocolSpecificProperty, 8, 40, 512, 1024);
        if (log != null) return log;

        // запасные раскладки на случай других сборок Windows
        log = TryNvmeQuery(handle, StorageDeviceProtocolSpecificProperty, 12, 40, 512, 1024);
        if (log != null) return log;

        log = TryNvmeQuery(handle, StorageAdapterProtocolSpecificProperty, 12, 40, 512, 1024);
        return log;
    }

    private static byte[] TryNvmeQuery(SafeHandle handle, int propertyId, int headerSize, int dataOffset, int dataLength, int outputSize)
    {
        const int protocolDataSize = 40;
        byte[] query = new byte[headerSize + protocolDataSize];

        WriteInt(query, 0, propertyId);
        WriteInt(query, 4, PropertyStandardQuery);

        int p = headerSize;
        WriteInt(query, p + 0, ProtocolTypeNvme);
        WriteInt(query, p + 4, NvmeDataTypeLogPage);
        WriteInt(query, p + 8, NvmeHealthLogPage);
        WriteInt(query, p + 12, 0);
        WriteInt(query, p + 16, dataOffset);
        WriteInt(query, p + 20, dataLength);

        byte[] output = new byte[outputSize];
        bool ok = DeviceIoControl(handle, IoctlStorageQueryProperty, query, query.Length,
                                  output, output.Length, out int returned, IntPtr.Zero);

        if (!ok || returned < headerSize + protocolDataSize) return null;

        // STORAGE_PROTOCOL_DATA_DESCRIPTOR: Version(4), Size(4), далее ProtocolSpecificData.
        // В ProtocolSpecificData смещение данных — 5-е поле (8+16), длина — 6-е (8+20).
        int returnedOffset = BitConverter.ToInt32(output, 8 + 16);
        int returnedLength = BitConverter.ToInt32(output, 8 + 20);

        // Смещение в ответе отсчитывается от начала ProtocolSpecificData (8-й байт дескриптора).
        int absoluteOffset = 8 + returnedOffset;

        if (absoluteOffset <= 0 || absoluteOffset + 512 > returned || returnedLength < 512) return null;

        var log = new byte[512];
        Array.Copy(output, absoluteOffset, log, 0, 512);
        return log;
    }

    /// <summary>128-битное little-endian значение из лога: берём младшие 64 бита.</summary>
    private static ulong ReadU128(byte[] data, int offset)
    {
        if (offset + 8 > data.Length) return 0;
        return BitConverter.ToUInt64(data, offset);
    }

    private static void WriteInt(byte[] buffer, int offset, int value) =>
        BitConverter.GetBytes(value).CopyTo(buffer, offset);

    private const uint FileShareRead = 0x1;
    private const uint FileShareWrite = 0x2;
    private const uint GenericRead = 0x80000000;
    private const uint FileReadAttributes = 0x80;
    private const uint OpenExisting = 3;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string fileName, uint desiredAccess,
        uint shareMode, IntPtr securityAttributes, uint creationDisposition,
        uint flagsAndAttributes, IntPtr templateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeHandle device, uint ioControlCode,
        byte[] inBuffer, int inBufferSize, byte[] outBuffer, int outBufferSize,
        out int bytesReturned, IntPtr overlapped);

    private sealed class DiskInfo
    {
        public string DevicePath;
        public string Model;
        public int Index;
        public SensorInfo TempSensor;
        public SensorInfo ReadSensor;
        public SensorInfo WriteSensor;
        public List<SensorInfo> HealthSensors;
        public float? TemperatureC;
        public float? ReadMb;
        public float? WriteMb;
        public float? Wear;
        public float? Spare;
        public ulong? MediaErrors;
        public ulong? Hours;
        public double? WrittenTb;
    }
}


