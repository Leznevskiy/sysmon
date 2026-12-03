using System;
using System.Runtime.InteropServices;

namespace SysMon;

/// <summary>Цифры памяти: ОЗУ, standby-списки, изменённые страницы.</summary>
public sealed record MemoryStats(
    long TotalBytes,
    long AvailableBytes,
    long StandbyNormalBytes,
    long StandbyReserveBytes,
    long StandbyCoreBytes,
    long ModifiedBytes);

public enum MemoryCommand
{
    EmptyWorkingSets = 2,
    FlushModifiedList = 3,
    PurgeStandbyList = 4,
}

/// <summary>
/// Память: чтение standby/изменённых страниц через PDH и очистка через
/// NtSetSystemInformation. Требует включённых привилегий в текущем токене;
/// без них возвращает false с понятным текстом, а не падает.
/// </summary>
public static class MemoryCleaner
{
    private const uint PdhFmtDouble = 0x00000200;
    private const uint PdhCstatusValidData = 0x00000000;
    private const uint PdhCstatusNewData = 0x00000001;
    private const int SystemMemoryListInformation = 80;

    private const uint TokenAdjustPrivileges = 0x0020;
    private const uint TokenQuery = 0x0008;
    private const uint SePrivilegeEnabled = 0x00000002;

    private const uint StatusSuccess = 0x00000000;
    private const uint StatusPrivilegeNotHeld = 0xC0000061;
    private const uint StatusAccessDenied = 0xC0000022;
    private const uint StatusInvalidParameter = 0xC000000D;

    private static readonly object Sync = new();
    private static IntPtr _query;
    private static IntPtr _standbyNormal;
    private static IntPtr _standbyReserve;
    private static IntPtr _standbyCore;
    private static IntPtr _modified;

    public static MemoryStats Read()
    {
        long total = 0;
        long available = 0;

        var mem = new MemoryStatusEx { dwLength = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        if (GlobalMemoryStatusEx(ref mem))
        {
            total = (long)mem.ullTotalPhys;
            available = (long)mem.ullAvailPhys;
        }

        long standbyNormal = 0, standbyReserve = 0, standbyCore = 0, modified = 0;

        lock (Sync)
        {
            if (EnsureCounters())
            {
                if (PdhCollectQueryData(_query) == 0)
                {
                    standbyNormal = ReadCounter(_standbyNormal);
                    standbyReserve = ReadCounter(_standbyReserve);
                    standbyCore = ReadCounter(_standbyCore);
                    modified = ReadCounter(_modified);
                }
                else
                {
                    Reset();
                }
            }
        }

        return new MemoryStats(total, available, standbyNormal, standbyReserve, standbyCore, modified);
    }

    /// <summary>Очистка памяти. false — команда не выполнена, текст в error.</summary>
    public static bool Run(MemoryCommand command, out string error, Action<string> log = null)
    {
        error = null;

        log?.Invoke("  run: включаю привилегии");
        EnablePrivilege("SeProfileSingleProcessPrivilege", log);
        EnablePrivilege("SeIncreaseQuotaPrivilege", log);
        log?.Invoke("  run: привилегии включены");

        uint cmd = (uint)command;
        log?.Invoke("  run: вызываю NtSetSystemInformation");
        uint status = NtSetSystemInformation(SystemMemoryListInformation, ref cmd, sizeof(uint));
        log?.Invoke("  run: NtSet вернул 0x" + status.ToString("X8"));

        if (status == StatusSuccess) return true;

        error = status switch
        {
            StatusPrivilegeNotHeld => "не хватает прав: запусти SysMon от администратора",
            StatusAccessDenied => "доступ запрещён: запусти SysMon от администратора",
            StatusInvalidParameter => "Windows не приняла команду очистки",
            _ => "ошибка очистки, код 0x" + status.ToString("X8"),
        };

        return false;
    }

    private static bool EnsureCounters()
    {
        if (_query != IntPtr.Zero) return true;

        if (PdhOpenQuery(null, IntPtr.Zero, out IntPtr query) != 0) return false;

        int added = 0;

        _standbyNormal = IntPtr.Zero;
        _standbyReserve = IntPtr.Zero;
        _standbyCore = IntPtr.Zero;
        _modified = IntPtr.Zero;

        if (PdhAddEnglishCounter(query, @"\Memory\Standby Cache Normal Priority Bytes", IntPtr.Zero, out IntPtr normal) == 0)
        {
            _standbyNormal = normal;
            added++;
        }

        if (PdhAddEnglishCounter(query, @"\Memory\Standby Cache Reserve Bytes", IntPtr.Zero, out IntPtr reserve) == 0)
        {
            _standbyReserve = reserve;
            added++;
        }

        if (PdhAddEnglishCounter(query, @"\Memory\Standby Cache Core Bytes", IntPtr.Zero, out IntPtr core) == 0)
        {
            _standbyCore = core;
            added++;
        }

        if (PdhAddEnglishCounter(query, @"\Memory\Modified Page List Bytes", IntPtr.Zero, out IntPtr modified) == 0)
        {
            _modified = modified;
            added++;
        }

        if (added == 0)
        {
            PdhCloseQuery(query);
            return false;
        }

        _query = query;
        return true;
    }

    private static long ReadCounter(IntPtr counter)
    {
        if (counter == IntPtr.Zero) return 0;

        uint status = PdhGetFormattedCounterValue(counter, PdhFmtDouble, out _, out PdhFmtCounterValue value);
        if (status != 0) return 0;
        if (value.CStatus != PdhCstatusValidData && value.CStatus != PdhCstatusNewData) return 0;
        if (double.IsNaN(value.DoubleValue) || double.IsInfinity(value.DoubleValue)) return 0;

        return (long)Math.Max(0, value.DoubleValue);
    }

    private static void Reset()
    {
        if (_query != IntPtr.Zero)
        {
            try { PdhCloseQuery(_query); } catch { /* ignore */ }
        }

        _query = IntPtr.Zero;
        _standbyNormal = _standbyReserve = _standbyCore = _modified = IntPtr.Zero;
    }

    private static void EnablePrivilege(string name, Action<string> log)
    {
        log?.Invoke("    " + name + ": open token");
        if (!OpenProcessToken(GetCurrentProcess(), TokenAdjustPrivileges | TokenQuery, out IntPtr token))
        {
            log?.Invoke("    " + name + ": open token failed");
            return;
        }

        try
        {
            log?.Invoke("    " + name + ": lookup");
            if (!LookupPrivilegeValue(null, name, out Luid luid))
            {
                log?.Invoke("    " + name + ": lookup failed");
                return;
            }

            var tp = new TokenPrivileges
            {
                PrivilegeCount = 1,
                Luid = luid,
                Attributes = SePrivilegeEnabled,
            };

            log?.Invoke("    " + name + ": adjust");
            AdjustTokenPrivileges(token, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero);
            log?.Invoke("    " + name + ": adjusted");
        }
        finally
        {
            log?.Invoke("    " + name + ": close token");
            CloseHandle(token);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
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

    [StructLayout(LayoutKind.Sequential)]
    private struct PdhFmtCounterValue
    {
        public uint CStatus;
        public double DoubleValue;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Luid
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TokenPrivileges
    {
        public uint PrivilegeCount;
        public Luid Luid;
        public uint Attributes;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx lpBuffer);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhOpenQuery(string dataSource, IntPtr userData, out IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhAddEnglishCounter(IntPtr query, string fullCounterPath,
        IntPtr userData, out IntPtr counter);

    [DllImport("pdh.dll")]
    private static extern uint PdhCollectQueryData(IntPtr query);

    [DllImport("pdh.dll")]
    private static extern uint PdhGetFormattedCounterValue(IntPtr counter, uint format,
        out uint type, out PdhFmtCounterValue value);

    [DllImport("pdh.dll")]
    private static extern uint PdhCloseQuery(IntPtr query);

    [DllImport("ntdll.dll")]
    private static extern uint NtSetSystemInformation(int systemInformationClass,
        ref uint systemInformation, int systemInformationLength);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr processHandle, uint desiredAccess, out IntPtr tokenHandle);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool LookupPrivilegeValue(string systemName, string name, out Luid luid);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool AdjustTokenPrivileges(IntPtr tokenHandle, bool disableAllPrivileges,
        ref TokenPrivileges newState, uint bufferLength, IntPtr previousState, IntPtr returnLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();
}
