using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace SysMon;

/// <summary>
/// Режим "SysMon.exe --dump": выгружает в sensors.txt полный список датчиков
/// с их идентификаторами. Именно эти id нужны для config.json.
/// </summary>
public static class Dump
{
    /// <summary>
    /// Драйвер библиотеки занимает один процесс, поэтому если виджет уже запущен,
    /// открытие может ждать бесконечно — ограничиваем ожидание таймаутом.
    /// </summary>
    private static readonly TimeSpan WaitLimit = TimeSpan.FromSeconds(15);

    public static void Run(string path = null)
    {
        path ??= Path.Combine(AppContext.BaseDirectory, "sensors.txt");

        var svc = new SensorService { RefreshMs = 700 };
        svc.Start();

        Task<IReadOnlyList<SensorInfo>> collect = Task.Run(() =>
        {
            Thread.Sleep(4000); // два-три цикла опроса, чтобы датчики успели отдать значения
            return svc.Snapshot();
        });

        IReadOnlyList<SensorInfo> snapshot = Array.Empty<SensorInfo>();
        string status = "таймаут: датчики заняты другим экземпляром SysMon";

        if (collect.Wait(WaitLimit))
        {
            snapshot = collect.Result;
            status = svc.Status;
        }

        Write(path, snapshot, status);
        svc.Dispose();
        Environment.Exit(0);
    }

    /// <summary>Пересобрать config.json с нуля по текущему железу (старый будет перезаписан).</summary>
    public static void GenerateConfig(string path = null)
    {
        path ??= ConfigStore.PathInAppDir;

        var svc = new SensorService { RefreshMs = 700 };
        svc.Start();

        Task<IReadOnlyList<SensorInfo>> collect = Task.Run(() =>
        {
            Thread.Sleep(5000);
            return svc.Snapshot();
        });

        IReadOnlyList<SensorInfo> snapshot = collect.Wait(WaitLimit)
            ? collect.Result
            : Array.Empty<SensorInfo>();

        AppConfig cfg = Defaults.BuildFrom(snapshot);
        ConfigStore.Save(path, cfg);
        svc.Dispose();

        Console.WriteLine("config -> " + path);
        Environment.Exit(0);
    }

    public static void Write(string path, IReadOnlyList<SensorInfo> snapshot, string status)
    {
        var list = snapshot
            .OrderBy(s => s.Hardware, StringComparer.OrdinalIgnoreCase)
            .ThenBy(s => s.Id, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var sb = new StringBuilder();
        sb.AppendLine("# SysMon: датчики этой машины");
        sb.AppendLine("# " + DateTime.Now.ToString("yyyy-MM-dd HH:mm"));
        sb.AppendLine("# id\tтип\tимя\tзначение\tединица");
        sb.AppendLine("# статус: " + (string.IsNullOrWhiteSpace(status) ? "ок" : status));
        sb.AppendLine("# дисков найдено: " + DiskSensors.Count);
        sb.AppendLine();

        string lastHardware = null;
        foreach (SensorInfo s in list)
        {
            if (!string.Equals(lastHardware, s.Hardware, StringComparison.Ordinal))
            {
                lastHardware = s.Hardware;
                sb.AppendLine();
                sb.AppendLine("== " + lastHardware + " ==");
            }
            string value = s.Value.HasValue ? s.Value.Value.ToString("0.###") : "-";
            sb.AppendLine($"{s.Id}\t{s.Type}\t{s.Name}\t{value}\t{s.Unit}");
        }

        try
        {
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
            Console.WriteLine("sensors -> " + path);
        }
        catch (Exception ex)
        {
            Console.WriteLine("не смог записать sensors.txt: " + ex.Message);
            throw;
        }
    }
}
