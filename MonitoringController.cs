using System;

namespace SysMon;

public enum MonitoringMode
{
    Auto,
    Always,
    Manual,
}

public enum PauseLevel
{
    None,
    Soft,
    Stopped,
}

/// <summary>
/// Решает, когда мониторинг на паузе. Железо само не трогает: сообщает уровень
/// через apply, а MainWindow останавливает таймеры и драйвер.
/// </summary>
public sealed class MonitoringController
{
    private readonly Func<AppConfig> _cfg;
    private readonly Func<bool> _hasActiveCurves;
    private readonly Action<PauseLevel> _apply;

    public PauseLevel Level { get; private set; } = PauseLevel.None;

    /// <summary>Пауза поставлена автоматически (открытием Центра), а не вручную.</summary>
    public bool AutoPaused { get; private set; }

    /// <summary>Уровень изменился — для индикатора в Центре.</summary>
    public event Action<PauseLevel> Changed;

    public MonitoringController(Func<AppConfig> cfg, Func<bool> hasActiveCurves, Action<PauseLevel> apply)
    {
        _cfg = cfg;
        _hasActiveCurves = hasActiveCurves;
        _apply = apply;
    }

    /// <summary>Открылся «Центр управления»: в режиме auto — мягкая пауза.</summary>
    public void EnterCenter()
    {
        if (Level == PauseLevel.Stopped) return;
        if (!string.Equals(_cfg().Monitoring.Mode, "auto", StringComparison.OrdinalIgnoreCase)) return;

        AutoPaused = true;
        Set(PauseLevel.Soft);
    }

    /// <summary>Центр закрылся: снимаем автоматическую паузу, ручную не трогаем.</summary>
    public void LeaveCenter()
    {
        if (Level != PauseLevel.Soft) return;

        AutoPaused = false;
        Set(PauseLevel.None);
    }

    /// <summary>Полная остановка с выгрузкой драйвера. error — предупреждение, не отказ.</summary>
    public bool StopNow(out string error)
    {
        error = null;

        if (_hasActiveCurves())
            error = "кривые вентиляторов стоят, пока мониторинг остановлен";

        AutoPaused = false;
        Set(PauseLevel.Stopped);
        return true;
    }

    public void StartNow()
    {
        AutoPaused = false;
        Set(PauseLevel.None);
    }

    /// <summary>Виджет ушёл в трей или вернулся.</summary>
    public void TrayChanged(bool hidden)
    {
        AppConfig cfg = _cfg();

        if (Level == PauseLevel.Stopped)
        {
            if (!hidden) Set(PauseLevel.None);
            return;
        }

        if (hidden &&
            !string.Equals(cfg.Monitoring.Mode, "manual", StringComparison.OrdinalIgnoreCase) &&
            cfg.Monitoring.StopInTray &&
            !_hasActiveCurves())
        {
            AutoPaused = false;
            Set(PauseLevel.Stopped);
        }
        else if (!hidden && Level == PauseLevel.Soft && AutoPaused)
        {
            AutoPaused = false;
            Set(PauseLevel.None);
        }
    }

    /// <summary>Ручной переключатель из трея: пауза → работа → пауза.</summary>
    public void ManualToggle()
    {
        AutoPaused = false;

        if (Level == PauseLevel.Stopped) Set(PauseLevel.None);
        else if (Level == PauseLevel.None) Set(PauseLevel.Soft);
        else Set(PauseLevel.None);
    }

    private void Set(PauseLevel level)
    {
        if (Level == level) return;
        Level = level;
        _apply(level);
        Changed?.Invoke(level);
    }
}
