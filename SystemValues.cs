using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace SysMon;

/// <summary>
/// Значения, которых нет в LibreHardwareMonitor: занятая память, её общая величина,
/// частота из SPD (через WMI), время работы. Отдаются как обычные датчики с id "system/...".
/// </summary>
public static class SystemValues
{
    private const double Gb = 1024.0 * 1024.0 * 1024.0;

    private static double _usedGb, _totalGb, _availGb;
    private static int _percent;
    private static int _memorySpeedMhz;
    private static bool _speedRead;
    private static readonly object _sync = new();

    public static void Update()
    {
        lock (_sync)
        {
            try
            {
                var st = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
                if (GlobalMemoryStatusEx(ref st))
                {
                    _totalGb = st.ullTotalPhys / Gb;
                    _availGb = st.ullAvailPhys / Gb;
                    _usedGb = _totalGb - _availGb;
                    _percent = (int)st.dwMemoryLoad;
                }
            }
            catch { /* значения останутся прежними */ }

            if (!_speedRead)
            {
                _speedRead = true;
                _memorySpeedMhz = ReadMemorySpeed();
            }
        }
    }

    /// <summary>
    /// Настроенная в BIOS частота памяти из SMBIOS (структура Memory Device, тип 17).
    /// Меняется только перезагрузкой; читается без WMI и без администратора.
    /// </summary>
    private static int ReadMemorySpeed()
    {
        try
        {
            const uint provider = 0x52534D42; // 'RSMB' — сырые данные SMBIOS
            uint size = GetSystemFirmwareTable(provider, 0, null, 0);
            if (size == 0 || size > 1_000_000) return 0;

            var buffer = new byte[size];
            if (GetSystemFirmwareTable(provider, 0, buffer, size) != size) return 0;

            int best = 0;
            int offset = 8; // заголовок RawSMBIOSData

            while (offset + 4 <= buffer.Length)
            {
                byte type = buffer[offset];
                byte length = buffer[offset + 1];

                if (type == 127 || length < 4 || offset + length > buffer.Length) break;

                if (type == 17) // Memory Device
                {
                    int speed = length > 0x16 ? BitConverter.ToUInt16(buffer, offset + 0x15) : 0;
                    int configured = length > 0x21 ? BitConverter.ToUInt16(buffer, offset + 0x20) : 0;
                    int value = configured > 0 ? configured : speed;
                    if (value > best && value != 0xFFFF) best = value;
                }

                // пропускаем строки структуры до двойного нуля
                int p = offset + length;
                while (p + 1 < buffer.Length && !(buffer[p] == 0 && buffer[p + 1] == 0)) p++;
                offset = p + 2;
            }

            return best;
        }
        catch
        {
            return 0; // SMBIOS может быть недоступен в виртуалке — просто не будет строки частоты
        }
    }

    private static readonly List<SensorInfo> _cache = new();
    private static bool _speedAdded;

    public static IReadOnlyList<SensorInfo> Sensors()
    {
        lock (_sync)
        {
            if (_totalGb <= 0) return Array.Empty<SensorInfo>();

            if (_cache.Count == 0)
            {
                _cache.Add(new SensorInfo { Id = "system/ram/used", Hardware = "Память", Name = "Занято", Type = LibreHardwareMonitor.Hardware.SensorType.Data, Unit = "ГБ" });
                _cache.Add(new SensorInfo { Id = "system/ram/total", Hardware = "Память", Name = "Всего", Type = LibreHardwareMonitor.Hardware.SensorType.Data, Unit = "ГБ" });
                _cache.Add(new SensorInfo { Id = "system/ram/free", Hardware = "Память", Name = "Свободно", Type = LibreHardwareMonitor.Hardware.SensorType.Data, Unit = "ГБ" });
                _cache.Add(new SensorInfo { Id = "system/ram/percent", Hardware = "Память", Name = "Загрузка", Type = LibreHardwareMonitor.Hardware.SensorType.Load, Unit = "%" });
            }

            _cache[0].Value = (float)_usedGb;
            _cache[1].Value = (float)_totalGb;
            _cache[2].Value = (float)_availGb;
            _cache[3].Value = _percent;

            if (_memorySpeedMhz > 0)
            {
                if (!_speedAdded)
                {
                    _cache.Add(new SensorInfo { Id = "system/ram/speed", Hardware = "Память", Name = "Частота", Type = LibreHardwareMonitor.Hardware.SensorType.Clock, Unit = "МГц" });
                    _speedAdded = true;
                }

                _cache[_cache.Count - 1].Value = _memorySpeedMhz;
            }

            return _cache;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint GetSystemFirmwareTable(uint firmwareTableProviderSignature,
                                                      uint firmwareTableId,
                                                      byte[] firmwareTableBuffer,
                                                      uint bufferSize);
}
