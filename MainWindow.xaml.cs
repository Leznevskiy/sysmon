using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using LibreHardwareMonitor.Hardware;
using IOPath = System.IO.Path;

namespace SysMon;

public partial class MainWindow : Window, IFanHost
{
    // ── палитра ────────────────────────────────────────────────────────────
    private static readonly Brush BrText = Frozen("#E6EAF2");
    private static readonly Brush BrLabel = Frozen("#9AA4B5");
    private static readonly Brush BrDim = Frozen("#6B7484");
    private static readonly Brush BrOk = Frozen("#3DDC84");
    private static readonly Brush BrWarn = Frozen("#F5C542");
    private static readonly Brush BrCrit = Frozen("#FF5C5C");
    private static readonly Brush BrAccent = Frozen("#5B9DFF");
    private static readonly Brush BrBarBg = Frozen("#232A35");
    private static readonly Brush BrGroup = Frozen("#5D6678");
    private static readonly Brush BrChip = FrozenArgb(16, 255, 255, 255);
    private static readonly Brush BrChipOn = FrozenArgb(46, 91, 157, 255);

    private static readonly FontFamily UiFont = new("Segoe UI");

    private AppConfig _cfg;
    private readonly string _configPath;
    private SensorService _sensors = new();
    private readonly List<RowView> _rows = new();
    private readonly DispatcherTimer _timer = new();
    private TextBlock _statusText;
    private TextBlock _scaleLabel;
    private bool _needsFirstConfig;
    private bool _tickErrorLogged;
    private bool _temperatureSeen;
    private int _ticks;
    private int _bootTicks;

    private System.Windows.Forms.NotifyIcon _tray;
    private bool _quitting;
    private ControlCenterWindow _center;
    private bool _quitWhenCenterCloses;
    private MonitoringController _monitoring;
    private readonly DispatcherTimer _controlTimer = new();
    private TextBlock _pauseLabel;
    private bool _sensorsStopped;
    private bool _hiddenByPause;

    public MainWindow(AppConfig cfg, string configPath)
    {
        _configPath = configPath;
        _cfg = cfg ?? new AppConfig { Groups = new List<GroupConfig>() };
        _needsFirstConfig = _cfg.Groups == null || _cfg.Groups.Count == 0;

        InitializeComponent();

        try
        {
            string exe = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exe))
            {
                using var appIcon = System.Drawing.Icon.ExtractAssociatedIcon(exe);
                if (appIcon != null)
                    Icon = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(
                        appIcon.Handle,
                        System.Windows.Int32Rect.Empty,
                        System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions());
            }
        }
        catch { /* без иконки тоже работает */ }

        ApplyScale(_cfg.Scale);

        if (MigrateDiskRows(_cfg) || _cfg.NeedsMigration)
            ConfigStore.Save(_configPath, _cfg);

        Topmost = _cfg.Topmost;
        Opacity = Math.Clamp(_cfg.Opacity, 0.3, 1.0);

        Shell.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState == MouseButtonState.Pressed)
            {
                try { DragMove(); } catch { /* окно могли закрыть во время перетаскивания */ }
                SavePosition();
            }
        };
        Shell.MouseRightButtonUp += (_, __) => ShowMenu();

        BuildUi();
        ContentRendered += (_, __) =>
        {
            PlaceWindow();

            if (_cfg.StartHidden)
            {
                Hide();
                EnsureTray();
                _sensors.RefreshMs = Math.Max(1000, _cfg.TrayRefreshMs);
                _monitoring?.TrayChanged(true);
            }
        };

        _sensors.RefreshMs = Math.Max(250, _cfg.RefreshMs);
        _sensors.Start();

        _timer.Interval = TimeSpan.FromMilliseconds(Math.Max(250, _cfg.RefreshMs));
        _timer.Tick += (_, __) => Tick();
        _timer.Start();

        _monitoring = new MonitoringController(() => _cfg, HasActiveCurves, ApplyPauseLevel);

        _controlTimer.Interval = TimeSpan.FromSeconds(2);
        _controlTimer.Tick += (_, __) => ControlTick();
    }

    /// <summary>
    /// Старые конфиги держали чтение и запись диска отдельными строками.
    /// Схлопываем их в одну, чтобы не терять пользовательские правки при обновлении.
    /// </summary>
    private static bool MigrateDiskRows(AppConfig cfg)
    {
        if (cfg?.Groups == null) return false;

        const string readSuffix = " · чтение";
        const string writeSuffix = " · запись";
        bool changed = false;

        foreach (GroupConfig group in cfg.Groups)
        {
            if (group?.Rows == null) continue;

            foreach (RowConfig readRow in group.Rows.ToList())
            {
                if (readRow?.Label == null || !readRow.Label.EndsWith(readSuffix, StringComparison.Ordinal)) continue;

                string prefix = readRow.Label.Substring(0, readRow.Label.Length - readSuffix.Length);
                RowConfig writeRow = group.Rows.FirstOrDefault(r =>
                    r?.Label != null && r.Label.Equals(prefix + writeSuffix, StringComparison.Ordinal));

                if (writeRow == null || string.IsNullOrWhiteSpace(readRow.Id) || string.IsNullOrWhiteSpace(writeRow.Id))
                    continue;

                readRow.Label = "↳ (чтение / запись)";
                readRow.Combine = new[] { readRow.Id, writeRow.Id };
                readRow.Id = null;
                readRow.Sep = " / ";
                readRow.Unit = " МБ/с";
                readRow.Decimals = 1;

                group.Rows.Remove(writeRow);
                changed = true;
            }
        }

        return changed;
    }

    // ── построение интерфейса ──────────────────────────────────────────────

    private void BuildUi()
    {
        Body.Children.Clear();
        _rows.Clear();

        Body.Children.Add(BuildHeader());

        _statusText = new TextBlock
        {
            FontFamily = UiFont,
            FontSize = S(9.5),
            Foreground = BrWarn,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, S(2), 0, S(2)),
            Visibility = Visibility.Collapsed,
        };
        Body.Children.Add(_statusText);

        if (_needsFirstConfig)
        {
            Body.Children.Add(new TextBlock
            {
                Text = "ищу датчики…",
                FontFamily = UiFont,
                FontSize = 11.5,
                Foreground = BrDim,
                Margin = new Thickness(0, 6, 0, 2),
            });
            return;
        }

        foreach (GroupConfig group in _cfg.Groups ?? new List<GroupConfig>())
        {
            if (group == null) continue;
            var rows = (group.Rows ?? new List<RowConfig>()).Where(r => r != null && !r.Hidden).ToList();
            if (rows.Count == 0) continue;

            if (group.Collapsed)
            {
                Body.Children.Add(BuildCollapsibleGroup(group, rows));
                continue;
            }

            if (!string.IsNullOrWhiteSpace(group.Title))
            {
                Body.Children.Add(new TextBlock
                {
                    Text = group.Title.ToUpperInvariant(),
                    FontFamily = UiFont,
                    FontSize = S(9.5),
                    Foreground = BrGroup,
                    Margin = new Thickness(0, S(8), 0, S(3)),
                });
            }

            foreach (RowConfig row in rows)
                Body.Children.Add(BuildRow(row));
        }
    }

    /// <summary>
    /// Группа со стрелкой: строки не строятся до раскрытия и выгружаются при сворачивании,
    /// чтобы вентиляторы не занимали место и не опрашивались без надобности.
    /// </summary>
    private UIElement BuildCollapsibleGroup(GroupConfig group, List<RowConfig> rows)
    {
        var panel = new StackPanel();
        var content = new StackPanel { Visibility = Visibility.Collapsed };
        var loaded = new List<RowView>();

        string title = (group.Title ?? "…").ToUpperInvariant();

        var header = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(12, 255, 255, 255)), // лёгкая подсветка + надёжный хит-тест
            CornerRadius = new CornerRadius(S(4)),
            Padding = new Thickness(S(8), S(6), S(8), S(6)),
            Margin = new Thickness(-S(6), S(5), -S(6), S(2)),
            Cursor = Cursors.Hand,
            ToolTip = "Развернуть",
        };

        var headerText = new TextBlock
        {
            Text = title + "   ▸",
            FontFamily = UiFont,
            FontSize = S(9.5),
            Foreground = BrGroup,
        };

        header.Child = headerText;

        header.MouseEnter += (_, __) => headerText.Foreground = BrText;
        header.MouseLeave += (_, __) => headerText.Foreground = BrGroup;

        header.MouseLeftButtonDown += (_, e) =>
        {
            bool expand = content.Visibility != Visibility.Visible;

            if (expand)
            {
                if (content.Children.Count == 0)
                {
                    int start = _rows.Count;
                    foreach (RowConfig row in rows)
                        content.Children.Add(BuildRow(row));
                    loaded.AddRange(_rows.Skip(start));
                }

                content.Visibility = Visibility.Visible;
                headerText.Text = title + "   ▾";
                header.ToolTip = "Свернуть";
                Tick(); // сразу заполнить значения
            }
            else
            {
                content.Visibility = Visibility.Collapsed;
                headerText.Text = title + "   ▸";
                header.ToolTip = "Развернуть";

                foreach (RowView view in loaded) _rows.Remove(view);
                content.Children.Clear();
                loaded.Clear();
            }

            e.Handled = true; // чтобы окно не начало перетаскивание
        };

        panel.Children.Add(header);
        panel.Children.Add(content);
        return panel;
    }

    private UIElement BuildHeader()
    {
        var header = new Grid { Margin = new Thickness(0, 0, 0, S(2)) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(new Ellipse
        {
            Width = S(6), Height = S(6), Fill = BrOk,
            Margin = new Thickness(0, 0, S(6), 0),
            VerticalAlignment = VerticalAlignment.Center,
        });
        left.Children.Add(new TextBlock
        {
            Text = "МОНИТОР",
            FontFamily = UiFont, FontSize = S(10), Foreground = BrDim,
            VerticalAlignment = VerticalAlignment.Center,
        });

        _scaleLabel = new TextBlock
        {
            Text = "",
            FontFamily = UiFont, FontSize = S(9), Foreground = BrGroup,
            Margin = new Thickness(S(6), 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        left.Children.Add(_scaleLabel);

        _pauseLabel = new TextBlock
        {
            Text = "",
            FontFamily = UiFont, FontSize = S(9), Foreground = BrWarn,
            Margin = new Thickness(S(6), 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
        };
        left.Children.Add(_pauseLabel);

        var titleBox = new Border
        {
            Child = left,
            Background = Brushes.Transparent,
            Padding = new Thickness(0, S(2), S(4), S(2)),
            Cursor = Cursors.Hand,
            ToolTip = "Размер виджета: нажми, чтобы изменить",
        };

        titleBox.PreviewMouseLeftButtonDown += (_, e) =>
        {
            CycleScale();
            e.Handled = true; // чтобы окно не начало перетаскивание
        };

        header.Children.Add(titleBox);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(HeaderButton("—", "Свернуть в трей", HideToTray));
        buttons.Children.Add(HeaderButton("Ц", "Центр управления", () => OpenCenter()));
        buttons.Children.Add(HeaderButton("⚙", "Настройки", OpenSettings, "Segoe UI Symbol"));
        buttons.Children.Add(HeaderButton("✕", "Закрыть", Quit));

        Grid.SetColumn(buttons, 2);
        header.Children.Add(buttons);

        UpdateScaleLabel();
        return header;
    }

    /// <summary>Клик по заголовку переключает масштаб по кругу.</summary>
    private void CycleScale()
    {
        double[] presets = { 0.75, 1.0, 1.25, 1.5, 2.0 };

        int index = Array.FindIndex(presets, p => Math.Abs(p - _cfg.Scale) < 0.01);
        int next = index < 0 ? 1 : (index + 1) % presets.Length;

        ApplyScale(presets[next]);
        ConfigStore.Save(_configPath, _cfg);
        BuildUi();
        Tick();
        PlaceWindow();
    }

    private void UpdateScaleLabel()
    {
        if (_scaleLabel == null) return;

        double scale = _cfg.Scale;
        _scaleLabel.Text = Math.Abs(scale - 1.0) < 0.01 ? "" : $"{scale * 100:0}%";
    }

    private UIElement HeaderButton(string glyph, string tooltip, Action onClick, string fontFamily = null)
    {
        var text = new TextBlock
        {
            Text = glyph,
            FontFamily = fontFamily != null ? new FontFamily(fontFamily) : UiFont,
            FontSize = S(12),
            Foreground = BrDim,
        };

        var button = new Border
        {
            Child = text,
            Background = Brushes.Transparent,
            CornerRadius = new CornerRadius(S(3)),
            Padding = new Thickness(S(7), S(1), S(6), S(1)),
            Margin = new Thickness(S(2), 0, 0, 0),
            Cursor = Cursors.Hand,
            ToolTip = tooltip,
            VerticalAlignment = VerticalAlignment.Center,
        };

        // именно нажатие: иначе DragMove окна перехватывает mouse up и обработчик не срабатывает
        button.MouseLeftButtonDown += (_, e) => { onClick(); e.Handled = true; };
        button.MouseEnter += (_, __) => text.Foreground = BrText;
        button.MouseLeave += (_, __) => text.Foreground = BrDim;

        return button;
    }

    private UIElement BuildRow(RowConfig cfg)
    {
        if (cfg.Graph) return BuildGraphRow(cfg);
        if (cfg.Control) return BuildControlRow(cfg);

        var grid = new Grid { Margin = new Thickness(0, S(2), 0, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var label = new TextBlock
        {
            Text = cfg.Label ?? "",
            FontFamily = UiFont,
            FontSize = S(11.5),
            Foreground = BrLabel,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };

        var value = new TextBlock
        {
            Text = "—",
            FontFamily = UiFont,
            FontSize = S(12),
            FontWeight = FontWeights.SemiBold,
            Foreground = BrText,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };

        grid.Children.Add(label);
        Grid.SetColumn(value, 1);
        grid.Children.Add(value);

        var view = new RowView { Cfg = cfg, ValueText = value, LabelText = label };

        var stack = new StackPanel();
        stack.Children.Add(grid);

        if (cfg.Bar.HasValue || !string.IsNullOrWhiteSpace(cfg.BarOf))
        {
            var host = new Grid { Height = S(3), Margin = new Thickness(0, S(3), 0, S(1)), Background = BrBarBg, ClipToBounds = true };
            var fill = new Border
            {
                Background = BrAccent,
                HorizontalAlignment = HorizontalAlignment.Left,
                Width = 0,
                CornerRadius = new CornerRadius(S(1.5)),
            };
            host.Children.Add(fill);
            stack.Children.Add(host);
            view.BarHost = host;
            view.BarFill = fill;
        }

        if (cfg.HasLookup && !cfg.IsStatic)
            view.LabelText.ToolTip = DescribeLookup(cfg);

        _rows.Add(view);
        return stack;
    }

    /// <summary>
    /// Строка вентилятора в виджете: только показывает состояние. Всё управление —
    /// в окне «Вентиляторы» (клик по строке), чтобы случайно не сдвинуть обороты.
    /// </summary>
    private UIElement BuildControlRow(RowConfig cfg)
    {
        var panel = new Border
        {
            Background = Brushes.Transparent,
            CornerRadius = new CornerRadius(S(4)),
            Padding = new Thickness(S(4), S(2), S(4), S(3)),
            Margin = new Thickness(-S(4), 0, -S(4), 0),
            Cursor = Cursors.Hand,
            ToolTip = "Клик — открыть управление вентилятором и кривую",
        };

        var stack = new StackPanel();

        var top = new Grid();
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var label = new TextBlock
        {
            Text = cfg.Label ?? "",
            FontFamily = UiFont,
            FontSize = S(11.5),
            Foreground = BrLabel,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };

        var value = new TextBlock
        {
            Text = "—",
            FontFamily = UiFont,
            FontSize = S(11.5),
            Foreground = BrText,
            TextAlignment = TextAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(S(6), 0, 0, 0),
        };

        top.Children.Add(label);
        Grid.SetColumn(value, 1);
        top.Children.Add(value);

        var bottom = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, S(2), 0, 0) };

        var rpm = new TextBlock
        {
            Text = "",
            FontFamily = UiFont,
            FontSize = S(9),
            Foreground = BrDim,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, S(6), 0),
            Visibility = Visibility.Collapsed,
        };

        var modeText = new TextBlock { Text = "", FontFamily = UiFont, FontSize = S(9), Foreground = BrDim };
        var modeChip = new Border
        {
            Child = modeText,
            Background = BrChip,
            CornerRadius = new CornerRadius(S(3)),
            Padding = new Thickness(S(6), S(1), S(6), S(1)),
            VerticalAlignment = VerticalAlignment.Center,
        };

        bottom.Children.Add(rpm);
        bottom.Children.Add(modeChip);

        stack.Children.Add(top);
        stack.Children.Add(bottom);
        panel.Child = stack;

        var view = new RowView
        {
            Cfg = cfg,
            ValueText = value,
            LabelText = label,
            RpmText = rpm,
            ModeText = modeText,
            ModeChip = modeChip,
        };
        _rows.Add(view);

        // состояние кривой должно существовать до первого применения
        GetCurveState(cfg);

        panel.MouseLeftButtonDown += (_, e) =>
        {
            OpenFanWindow(cfg.Id);
            e.Handled = true; // иначе DragMove окна съест клик
        };

        panel.MouseEnter += (_, __) => panel.Background = BrChip;
        panel.MouseLeave += (_, __) => panel.Background = Brushes.Transparent;

        return panel;
    }

    // ── кривая вентиляторов ────────────────────────────────────────────────

    private readonly Dictionary<string, CurveState> _curveStates = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Каналы, которые временно не трогаем кривой (например, идёт «покрутить 100 %»).</summary>
    private readonly HashSet<string> _curveHold = new(StringComparer.OrdinalIgnoreCase);

    private sealed class CurveState
    {
        public bool Active;
        public double Applied = -1;
        public int Missing;
    }

    private CurveState GetCurveState(RowConfig row)
    {
        if (!_curveStates.TryGetValue(row.Id, out CurveState st))
        {
            st = new CurveState { Active = row.Curve != null && row.Curve.Enabled };
            _curveStates[row.Id] = st;
        }
        return st;
    }

    private void SetCurveActive(string id, bool active)
    {
        if (!_curveStates.TryGetValue(id, out CurveState st))
        {
            st = new CurveState { Active = active };
            _curveStates[id] = st;
        }

        st.Active = active;
        if (active)
        {
            st.Applied = -1;
            st.Missing = 0;
        }
    }

    /// <summary>
    /// Ручной процент, сохранённый в конфиге: применяем один раз, пока канал ещё под BIOS.
    /// Дальше его держит сама плата, повторно не дёргаем.
    /// </summary>
    private void ApplyManualPercents(Dictionary<string, SensorInfo> snapshot)
    {
        foreach (GroupConfig group in _cfg.Groups ?? new List<GroupConfig>())
        {
            if (group?.Rows == null) continue;

            foreach (RowConfig row in group.Rows)
            {
                if (row == null || !row.Control || !row.ManualPercent.HasValue) continue;
                if (string.IsNullOrWhiteSpace(row.Id)) continue;

                CurveState st = GetCurveState(row);
                if (st.Active) continue;

                if (!snapshot.TryGetValue(row.Id, out SensorInfo sensor) || !sensor.CanControl) continue;
                if (sensor.SoftwareControl) continue; // уже в ручном режиме

                _sensors.SetControl(row.Id, (float)Math.Clamp(row.ManualPercent.Value, 0, 100));
            }
        }
    }

    /// <summary>Фоновое применение кривых: работает даже когда группа вентиляторов свёрнута.</summary>
    private void ApplyCurves(Dictionary<string, SensorInfo> snapshot)
    {
        foreach (GroupConfig group in _cfg.Groups ?? new List<GroupConfig>())
        {
            if (group?.Rows == null) continue;

            foreach (RowConfig row in group.Rows)
            {
                if (row == null || !row.Control || string.IsNullOrWhiteSpace(row.Id)) continue;
                if (row.Curve?.Points is not { Count: > 0 }) continue;
                if (_curveHold.Contains(row.Id)) continue; // сейчас канал крутится вручную

                CurveState st = GetCurveState(row);
                if (!st.Active) continue;

                double? temp = ResolveCurveSource(row.Curve.Source, snapshot);
                if (!temp.HasValue)
                {
                    st.Missing++;
                    if (st.Missing > 5)
                    {
                        _sensors.ResetControl(row.Id); // датчик пропал — отдаём BIOS
                        st.Active = false;
                        st.Applied = -1;
                    }
                    continue;
                }

                st.Missing = 0;

                // нижняя граница: кривая не может опустить канал ниже безопасного минимума
                double floor = Math.Clamp(row.MinPercent, 0, 100);
                double target = ClampPercent(Math.Max(floor, EvaluateCurve(row.Curve, temp.Value)));

                if (st.Applied < 0)
                {
                    st.Applied = target;
                }
                else
                {
                    double dead = Math.Max(1, row.Curve.Hysteresis);
                    if (Math.Abs(target - st.Applied) < dead) continue;

                    double step = Math.Max(1, row.Curve.MaxStep);
                    st.Applied += Math.Clamp(target - st.Applied, -step, step);
                }

                if (!_sensors.SetControl(row.Id, (float)st.Applied))
                {
                    st.Active = false;
                    st.Applied = -1;
                }
            }
        }
    }

    private static double? ResolveCurveSource(string source, Dictionary<string, SensorInfo> snapshot)
    {
        if (string.IsNullOrWhiteSpace(source)) source = "cpu";

        if (snapshot.TryGetValue(source, out SensorInfo exact) && exact.Value.HasValue)
            return exact.Value;

        string namePart = source.ToLowerInvariant() switch
        {
            "cpu" => "Tctl/Tdie",
            "gpu" => "GPU Core",
            "gpu-mem" => "Memory Junction",
            _ => null,
        };

        if (namePart == null) return null;

        IEnumerable<SensorInfo> temps = snapshot.Values
            .Where(s => s.Type == SensorType.Temperature && s.Value.HasValue);

        SensorInfo hit = temps.FirstOrDefault(s => s.Name != null &&
                                                   s.Name.Contains(namePart, StringComparison.OrdinalIgnoreCase));

        if (hit == null && source.Equals("cpu", StringComparison.OrdinalIgnoreCase))
            hit = temps.FirstOrDefault(s => s.Name != null &&
                                            s.Name.Contains("CPU Package", StringComparison.OrdinalIgnoreCase));

        return hit?.Value;
    }

    private static double EvaluateCurve(CurveConfig curve, double temp)
    {
        var points = (curve.Points ?? new List<CurvePoint>())
            .Where(p => p != null)
            .OrderBy(p => p.Temp)
            .ToList();

        if (points.Count == 0) return 0;

        if (temp <= points[0].Temp) return ClampPercent(points[0].Percent);
        if (temp >= points[^1].Temp) return ClampPercent(points[^1].Percent);

        for (int i = 1; i < points.Count; i++)
        {
            if (temp > points[i].Temp) continue;

            double t0 = points[i - 1].Temp, t1 = points[i].Temp;
            double p0 = points[i - 1].Percent, p1 = points[i].Percent;
            double k = t1 - t0 <= 0 ? 0 : (temp - t0) / (t1 - t0);
            return ClampPercent(p0 + (p1 - p0) * k);
        }

        return ClampPercent(points[^1].Percent);
    }

    private static double ClampPercent(double value) => Math.Clamp(value, 0, 100);

    /// <summary>Строка-график: история значения за GraphSeconds. Собирается только пока строка построена.</summary>
    private UIElement BuildGraphRow(RowConfig cfg)
    {
        var stack = new StackPanel { Margin = new Thickness(0, S(2), 0, S(4)) };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var label = new TextBlock
        {
            Text = cfg.Label ?? "",
            FontFamily = UiFont,
            FontSize = S(11),
            Foreground = BrLabel,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };

        var value = new TextBlock
        {
            Text = "—",
            FontFamily = UiFont,
            FontSize = S(11.5),
            FontWeight = FontWeights.SemiBold,
            Foreground = BrText,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };

        grid.Children.Add(label);
        Grid.SetColumn(value, 1);
        grid.Children.Add(value);

        var canvas = new Canvas
        {
            Height = S(30),
            Margin = new Thickness(0, S(3), 0, 0),
            Background = BrBarBg,
            ClipToBounds = true,
        };

        var line = new Polyline
        {
            Stroke = BrAccent,
            StrokeThickness = S(1.2),
            StrokeLineJoin = PenLineJoin.Round,
        };

        canvas.Children.Add(line);

        stack.Children.Add(grid);
        stack.Children.Add(canvas);

        var view = new RowView
        {
            Cfg = cfg,
            ValueText = value,
            LabelText = label,
            GraphCanvas = canvas,
            GraphLine = line,
            Samples = new List<(DateTime, double)>(),
        };

        if (cfg.HasLookup && !cfg.IsStatic)
            view.LabelText.ToolTip = DescribeLookup(cfg);

        _rows.Add(view);
        return stack;
    }

    /// <summary>Добавляет точку в историю и перерисовывает график.</summary>
    private void UpdateGraphRow(RowView row, Dictionary<string, SensorInfo> snapshot)
    {
        RowConfig c = row.Cfg;

        if (!TryResolveSingle(c, snapshot, out double value))
        {
            SetValue(row, "—", BrDim);
            return;
        }

        int seconds = Math.Clamp(c.GraphSeconds <= 0 ? 120 : c.GraphSeconds, 10, 3600);
        DateTime now = DateTime.UtcNow;

        row.Samples.Add((now, value));

        DateTime cutoff = now.AddSeconds(-seconds);
        row.Samples.RemoveAll(s => s.Time < cutoff);

        int cap = Math.Max(10, seconds);
        while (row.Samples.Count > cap) row.Samples.RemoveAt(0);

        double width = row.GraphCanvas.ActualWidth;
        if (width <= 0) width = Math.Max(80, S(_cfg.Width - 26));

        double height = row.GraphCanvas.ActualHeight;
        if (height <= 0) height = 30;

        double min = row.Samples.Min(s => s.Value);
        double max = row.Samples.Max(s => s.Value);

        if (max - min < 1)
        {
            double mid = (max + min) / 2;
            min = mid - 1;
            max = mid + 1;
        }

        // небольшой запас сверху/снизу, чтобы линия не липла к краям
        double span = max - min;
        min -= span * 0.1;
        max += span * 0.1;
        span = max - min;

        var points = new PointCollection();
        int count = row.Samples.Count;

        for (int i = 0; i < count; i++)
        {
            double x = count == 1 ? 0 : i * width / (count - 1);
            double y = height - (row.Samples[i].Value - min) / span * height;
            points.Add(new Point(x, y));
        }

        row.GraphLine.Points = points;

        Brush brush = (c.Warn.HasValue || c.Crit.HasValue) ? ThresholdBrush(c, value) : BrAccent;
        if (!ReferenceEquals(row.GraphLine.Stroke, brush)) row.GraphLine.Stroke = brush;

        SetValue(row, Number(value, c) + c.Unit, ThresholdBrush(c, value));
    }

    /// <summary>Значение одной строки (без склейки и агрегатов).</summary>
    private static bool TryResolveSingle(RowConfig c, Dictionary<string, SensorInfo> snapshot, out double value)
    {
        value = 0;

        List<SensorInfo> found = ResolveAll(c, snapshot);
        SensorInfo sensor = found.FirstOrDefault(s => s.Value.HasValue);
        if (sensor == null) return false;

        value = sensor.Value.Value;
        return true;
    }

    private static string DescribeLookup(RowConfig c)
    {
        if (!string.IsNullOrWhiteSpace(c.Id)) return "датчик: " + c.Id;
        if (c.Combine is { Length: > 0 }) return "датчики: " + string.Join(", ", c.Combine);
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(c.Type)) parts.Add("тип " + c.Type);
        if (!string.IsNullOrWhiteSpace(c.Name)) parts.Add("имя ~ " + c.Name);
        if (!string.IsNullOrWhiteSpace(c.Hardware)) parts.Add("железо ~ " + c.Hardware);
        return "поиск датчика: " + string.Join(", ", parts);
    }

    // ── обновление значений ────────────────────────────────────────────────

    private void Tick()
    {
        Dictionary<string, SensorInfo> snapshot;
        IReadOnlyList<SensorInfo> all;
        try
        {
            all = _sensors.Snapshot();
            snapshot = all.ToDictionary(s => s.Id, s => s, StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex)
        {
            if (!_tickErrorLogged)
            {
                _tickErrorLogged = true;
                try
                {
                    System.IO.File.AppendAllText(
                        IOPath.Combine(AppContext.BaseDirectory, "error.log"),
                        $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] tick: {ex}\r\n\r\n");
                }
                catch { }
            }
            return;
        }

        if (_needsFirstConfig)
        {
            _bootTicks++;

            // ждём не просто "какие-то датчики", а пока железо перечислится целиком:
            // иначе конфиг соберётся из одной памяти и без дисков
            bool hasCpu = all.Any(s => s.Type == SensorType.Load && s.Name == "CPU Total");
            bool ready = (hasCpu && _bootTicks >= 8) || _bootTicks > 20;

            if (all.Count > 5 && ready)
            {
                ConfigStore.CopyInto(_cfg, Defaults.BuildFrom(all));
                ConfigStore.Save(_configPath, _cfg);
                _needsFirstConfig = false;
                BuildUi();
                PlaceWindow();
            }
            else
            {
                return;
            }
        }

        UpdateStatus(all);

        ApplyManualPercents(snapshot);
        ApplyCurves(snapshot);

        foreach (RowView row in _rows)
            UpdateRow(row, snapshot);
    }

    /// <summary>Показывает предупреждение, если датчики температур почему-то не отдают значения.</summary>
    private void UpdateStatus(IReadOnlyList<SensorInfo> all)
    {
        if (_statusText == null) return;

        _ticks++;
        if (!_temperatureSeen && all.Any(s => s.Type == SensorType.Temperature && s.Value.HasValue))
            _temperatureSeen = true;

        string status = _sensors.Status;
        if (string.IsNullOrWhiteSpace(status) && !_temperatureSeen && _ticks > 5)
            status = "нет данных с датчиков температур — запусти от администратора";

        if (string.IsNullOrWhiteSpace(status))
        {
            if (_statusText.Visibility != Visibility.Collapsed) _statusText.Visibility = Visibility.Collapsed;
        }
        else
        {
            if (_statusText.Text != status) _statusText.Text = status;
            if (_statusText.Visibility != Visibility.Visible) _statusText.Visibility = Visibility.Visible;
        }
    }

    private void UpdateRow(RowView row, Dictionary<string, SensorInfo> snapshot)
    {
        RowConfig c = row.Cfg;

        if (c.Graph)
        {
            UpdateGraphRow(row, snapshot);
            return;
        }

        if (c.Control)
        {
            UpdateControlRow(row, snapshot);
            return;
        }

        if (c.IsStatic)
        {
            SetValue(row, c.Text, BrText);
            ClearBar(row);
            return;
        }

        double? value;

        if (c.Combine is { Length: > 0 })
        {
            var parts = new List<string>();
            double? first = null;
            bool any = false;

            foreach (string id in c.Combine)
            {
                if (snapshot.TryGetValue(id, out SensorInfo s) && s.Value.HasValue)
                {
                    any = true;
                    first ??= s.Value.Value;
                    parts.Add(Number(s.Value.Value, c));
                }
                else
                {
                    parts.Add("—");
                }
            }

            if (!any)
            {
                SetValue(row, "—", BrDim);
                ClearBar(row);
                return;
            }

            SetValue(row, string.Join(c.Sep, parts) + c.Unit, BrText);
            value = first;
        }
        else
        {
            List<SensorInfo> found = ResolveAll(c, snapshot);

            if (!string.IsNullOrWhiteSpace(c.Aggregate) && found.Count > 0)
            {
                var values = found.Where(s => s.Value.HasValue).Select(s => (double)s.Value.Value).ToList();
                if (values.Count == 0)
                {
                    SetValue(row, "—", BrDim);
                    ClearBar(row);
                    return;
                }

                double agg = c.Aggregate?.ToLowerInvariant() switch
                {
                    "max" => values.Max(),
                    "sum" => values.Sum(),
                    _ => values.Average(),
                };

                SetValue(row, Number(agg, c) + c.Unit, ThresholdBrush(c, agg));
                UpdateBar(row, c, agg, snapshot);
                return;
            }

            SensorInfo sensor = found.FirstOrDefault();
            if (sensor == null || !sensor.Value.HasValue)
            {
                SetValue(row, "—", BrDim);
                ClearBar(row);
                return;
            }

            value = sensor.Value.Value;
            SetValue(row, Number(value.Value, c) + c.Unit, ThresholdBrush(c, value.Value));
        }

        if (value.HasValue) UpdateBar(row, c, value.Value, snapshot);
    }

    /// <summary>Обновляет состояние канала в виджете: процент, режим и обороты, без управления.</summary>
    private void UpdateControlRow(RowView row, Dictionary<string, SensorInfo> snapshot)
    {
        if (!snapshot.TryGetValue(row.Cfg.Id, out SensorInfo sensor) || !sensor.Value.HasValue)
        {
            SetValue(row, "—", BrDim);
            SetMode(row, "—", BrDim, BrChip);
            if (row.RpmText != null) row.RpmText.Visibility = Visibility.Collapsed;
            return;
        }

        bool curveOn = _curveStates.TryGetValue(row.Cfg.Id, out CurveState curveState) && curveState.Active;
        bool manual = !curveOn && sensor.SoftwareControl;

        SetValue(row,
            (int)Math.Round(sensor.Value.Value) + "%",
            curveOn ? BrAccent : (manual ? BrText : BrDim));

        if (curveOn)
            SetMode(row, "кривая", BrAccent, BrChipOn);
        else if (manual)
            SetMode(row, "ручной", BrText, BrChip);
        else
            SetMode(row, "авто", BrDim, BrChip);

        SensorInfo tach = FindTach(snapshot, row.Cfg.Id);
        if (row.RpmText != null)
        {
            if (tach?.Value.HasValue == true)
            {
                string text = "↳ " + Math.Round(tach.Value.Value) + " об/мин";
                if (row.RpmText.Text != text) row.RpmText.Text = text;
                if (row.RpmText.Visibility != Visibility.Visible) row.RpmText.Visibility = Visibility.Visible;
            }
            else if (row.RpmText.Visibility != Visibility.Collapsed)
            {
                row.RpmText.Visibility = Visibility.Collapsed;
            }
        }
    }

    private static void SetMode(RowView row, string text, Brush foreground, Brush background)
    {
        if (row.ModeText == null) return;
        if (row.ModeText.Text != text) row.ModeText.Text = text;
        if (!ReferenceEquals(row.ModeText.Foreground, foreground)) row.ModeText.Foreground = foreground;
        if (row.ModeChip != null && !ReferenceEquals(row.ModeChip.Background, background))
            row.ModeChip.Background = background;
    }

    /// <summary>
    /// Обороты канала управления: у LibreHardwareMonitor канал ШИМ и тахометр одного вентилятора
    /// лежат в одном железе с одинаковым номером ("/control/0" ↔ "/fan/0").
    /// </summary>
    private static SensorInfo FindTach(Dictionary<string, SensorInfo> snapshot, string controlId)
    {
        if (string.IsNullOrWhiteSpace(controlId)) return null;

        if (controlId.Contains("/control/", StringComparison.OrdinalIgnoreCase))
        {
            string fanId = controlId.Replace("/control/", "/fan/", StringComparison.OrdinalIgnoreCase);
            if (snapshot.TryGetValue(fanId, out SensorInfo direct) && direct.Value.HasValue)
                return direct;
        }

        string index = TrailingIndex(controlId);
        if (index == null) return null;
        if (!snapshot.TryGetValue(controlId, out SensorInfo control)) return null;

        return snapshot.Values.FirstOrDefault(s =>
            s.Type == SensorType.Fan &&
            s.Value.HasValue &&
            string.Equals(s.Hardware, control.Hardware, StringComparison.OrdinalIgnoreCase) &&
            TrailingIndex(s.Id) == index);
    }

    private static string TrailingIndex(string id)
    {
        int slash = id.LastIndexOf('/');
        return slash >= 0 && slash + 1 < id.Length ? id.Substring(slash + 1) : null;
    }

    private static List<SensorInfo> ResolveAll(RowConfig c, Dictionary<string, SensorInfo> snapshot)
    {
        if (!string.IsNullOrWhiteSpace(c.Id))
            return snapshot.TryGetValue(c.Id, out SensorInfo one) ? new List<SensorInfo> { one } : new List<SensorInfo>();

        IEnumerable<SensorInfo> query = snapshot.Values;

        if (!string.IsNullOrWhiteSpace(c.Type) && Enum.TryParse(c.Type, true, out SensorType type))
            query = query.Where(s => s.Type == type);

        if (!string.IsNullOrWhiteSpace(c.Name))
            query = query.Where(s => s.Name != null && s.Name.Contains(c.Name, StringComparison.OrdinalIgnoreCase));

        if (!string.IsNullOrWhiteSpace(c.Hardware))
            query = query.Where(s => s.Hardware != null && s.Hardware.Contains(c.Hardware, StringComparison.OrdinalIgnoreCase));

        var list = query.OrderBy(s => s.Id, StringComparer.OrdinalIgnoreCase).ToList();

        if (string.IsNullOrWhiteSpace(c.Aggregate))
            return c.Index >= 0 && c.Index < list.Count ? new List<SensorInfo> { list[c.Index] } : new List<SensorInfo>();

        return list;
    }

    private static void SetValue(RowView row, string text, Brush brush)
    {
        if (row.ValueText.Text != text) row.ValueText.Text = text;
        if (!ReferenceEquals(row.ValueText.Foreground, brush)) row.ValueText.Foreground = brush;
    }

    private void UpdateBar(RowView row, RowConfig c, double value, Dictionary<string, SensorInfo> snapshot)
    {
        if (row.BarHost == null) return;

        double? max = c.Bar;
        if (!string.IsNullOrWhiteSpace(c.BarOf) && snapshot.TryGetValue(c.BarOf, out SensorInfo denom) && denom.Value.HasValue)
            max = denom.Value.Value;

        if (!max.HasValue || max.Value <= 0)
        {
            ClearBar(row);
            return;
        }

        double frac = Math.Clamp(value / max.Value, 0, 1);
        double width = row.BarHost.ActualWidth;
        if (double.IsNaN(width) || width <= 0) width = Math.Max(80, S(_cfg.Width - 26));

        row.BarFill.Width = Math.Max(0, frac * width);
        Brush brush = (c.Warn.HasValue || c.Crit.HasValue) ? ThresholdBrush(c, value) : BrAccent;
        if (!ReferenceEquals(row.BarFill.Background, brush)) row.BarFill.Background = brush;
    }

    private static void ClearBar(RowView row)
    {
        if (row.BarFill != null) row.BarFill.Width = 0;
    }

    private static Brush ThresholdBrush(RowConfig c, double value)
    {
        if (c.Crit.HasValue && value >= c.Crit.Value) return BrCrit;
        if (c.Warn.HasValue && value >= c.Warn.Value) return BrWarn;
        if (c.Warn.HasValue || c.Crit.HasValue) return BrOk;
        return BrText;
    }

    private static string Number(double raw, RowConfig c)
    {
        double v = raw * (c.Scale == 0 ? 1 : c.Scale);
        int digits = Math.Clamp(c.Decimals, 0, 3);
        return v.ToString("F" + digits, CultureInfo.CurrentCulture);
    }

    // ── окно, трей, меню ───────────────────────────────────────────────────

    private void PlaceWindow()
    {
        IntPtr handle = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero) return;
        if (!GetWindowRect(handle, out RECT current)) return;

        int widthPx = current.Right - current.Left;
        int heightPx = current.Bottom - current.Top;

        // рабочая область основного монитора в физических пикселях
        IntPtr monitor = MonitorFromPoint(new POINT { X = 0, Y = 0 }, MonitorDefaultToPrimary);
        var info = new MONITORINFO { Size = Marshal.SizeOf<MONITORINFO>() };
        if (monitor == IntPtr.Zero || !GetMonitorInfo(monitor, ref info)) return;

        int x = _cfg.LeftPx;
        int y = _cfg.TopPx;

        if (!IsOnAnyScreen(x, y))
        {
            x = info.Work.Right - widthPx - 24;
            y = info.Work.Top + 24;
        }

        // окно могло вырасти (масштаб) — прижимаем к рабочей области ближайшего монитора
        IntPtr target = MonitorFromPoint(new POINT { X = x + widthPx / 2, Y = y + heightPx / 2 }, MonitorDefaultToPrimary);
        var targetInfo = new MONITORINFO { Size = Marshal.SizeOf<MONITORINFO>() };

        if (target != IntPtr.Zero && GetMonitorInfo(target, ref targetInfo))
        {
            int maxX = Math.Max(targetInfo.Work.Left, targetInfo.Work.Right - widthPx);
            int maxY = Math.Max(targetInfo.Work.Top, targetInfo.Work.Bottom - heightPx);
            x = Math.Clamp(x, targetInfo.Work.Left, maxX);
            y = Math.Clamp(y, targetInfo.Work.Top, maxY);
        }

        // WPF пересчитывает позицию при смене размера окна, поэтому задаём и его Left/Top
        double scale = GetDpiForWindow(handle) / 96.0;
        if (scale <= 0) scale = 1;
        Left = x / scale;
        Top = y / scale;

        SetWindowPos(handle, HwndTopmost, x, y, 0, 0, SwpNoSize | SwpNoActivate);
    }

    private static bool IsOnAnyScreen(int x, int y)
    {
        if (x < 0 || y < 0) return false;

        int vx = GetSystemMetrics(SmXVirtualScreen);
        int vy = GetSystemMetrics(SmYVirtualScreen);
        int vw = GetSystemMetrics(SmCxVirtualScreen);
        int vh = GetSystemMetrics(SmCyVirtualScreen);

        return x >= vx && x <= vx + vw - 20 && y >= vy && y <= vy + vh - 20;
    }

    private void SavePosition()
    {
        IntPtr handle = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero) return;
        if (!GetWindowRect(handle, out RECT rect)) return;

        _cfg.LeftPx = rect.Left;
        _cfg.TopPx = rect.Top;
        ConfigStore.Save(_configPath, _cfg);
    }

    // ── Win32: позиция окна в физических пикселях ──────────────────────────

    private static readonly IntPtr HwndTopmost = new(-1);
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoActivate = 0x0010;
    private const uint MonitorDefaultToPrimary = 2;
    private const int SmXVirtualScreen = 76;
    private const int SmYVirtualScreen = 77;
    private const int SmCxVirtualScreen = 78;
    private const int SmCyVirtualScreen = 79;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int Size;
        public RECT Monitor;
        public RECT Work;
        public uint Flags;
    }

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(POINT pt, uint flags);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO monitorInfo);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hWnd);

    [DllImport("psapi.dll", SetLastError = true)]
    private static extern bool EmptyWorkingSet(IntPtr hProcess);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    private void HideToTray()
    {
        SavePosition();
        Hide();
        EnsureTray();
        _sensors.RefreshMs = Math.Max(1000, _cfg.TrayRefreshMs);
        _timer.Interval = TimeSpan.FromMilliseconds(Math.Max(1000, _cfg.TrayRefreshMs));
        _tray?.ShowBalloonTip(1500, "SysMon", "Виджет свернут в трей", System.Windows.Forms.ToolTipIcon.Info);

        _monitoring?.TrayChanged(true);

        // свернулись — отдаём неиспользуемые страницы системе
        try { EmptyWorkingSet(GetCurrentProcess()); } catch { }
    }

    private void EnsureTray()
    {
        if (_tray != null) return;

        System.Drawing.Icon icon = null;
        try
        {
            string exe = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exe)) icon = System.Drawing.Icon.ExtractAssociatedIcon(exe);
        }
        catch { /* останется стандартная */ }

        _tray = new System.Windows.Forms.NotifyIcon
        {
            Icon = icon ?? System.Drawing.SystemIcons.Application,
            Text = "SysMon — монитор железа",
            Visible = true,
        };
        _tray.DoubleClick += (_, __) => ShowWidget();

        var menu = new System.Windows.Forms.ContextMenuStrip();
        menu.Items.Add("Показать", null, (_, __) => ShowWidget());
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add("Перечитать config.json", null, (_, __) => ReloadConfig());
        menu.Items.Add("Пересобрать config.json", null, (_, __) => RegenerateConfig());
        menu.Items.Add("Выгрузить список датчиков", null, (_, __) => RunDump());
        menu.Items.Add("Открыть config.json", null, (_, __) => OpenConfig());
        menu.Items.Add("Центр управления…", null, (_, __) => OpenCenter());
        menu.Items.Add("Пауза мониторинга", null, (_, __) => _monitoring?.ManualToggle());
        menu.Items.Add("Вентиляторы и кривые…", null, (_, __) => OpenFanWindow());
        menu.Items.Add("Профили вентиляторов…", null, (_, __) => OpenProfiles());
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add("Выход", null, (_, __) => Quit());
        _tray.ContextMenuStrip = menu;
    }

    private void ShowMenu()
    {
        EnsureTray();
        _tray.ContextMenuStrip.Show(System.Windows.Forms.Cursor.Position);
    }

    private void ShowWidget()
    {
        _hiddenByPause = false;
        _monitoring?.TrayChanged(false);

        _sensors.RefreshMs = Math.Max(250, _cfg.RefreshMs);
        _timer.Interval = TimeSpan.FromMilliseconds(Math.Max(250, _cfg.RefreshMs));
        Show();
        Activate();
    }

    // ── пауза мониторинга ───────────────────────────────────────────────────

    private bool HasActiveCurves() =>
        _curveStates.Any(kv => kv.Value.Active) ||
        _cfg.Groups.Any(g => g?.Rows != null &&
                             g.Rows.Any(r => r != null && r.Control && r.Curve?.Enabled == true));

    private void ApplyPauseLevel(PauseLevel level)
    {
        switch (level)
        {
            case PauseLevel.None:
                ResumeMonitoring();
                break;

            case PauseLevel.Soft:
                _timer.Stop();
                _controlTimer.Start();
                _sensors.RefreshMs = 3000;
                ShowPauseLabel("⏸ пауза");

                if (string.Equals(_cfg.Monitoring.WidgetWhilePaused, "hide", StringComparison.OrdinalIgnoreCase)
                    && IsVisible)
                {
                    EnsureTray();
                    Hide();
                    _hiddenByPause = true;
                }
                break;

            case PauseLevel.Stopped:
                _timer.Stop();
                _controlTimer.Stop();
                _sensors.Shutdown();
                _sensorsStopped = true;
                ShowPauseLabel("⏸ остановлен");

                if (_hiddenByPause)
                {
                    _hiddenByPause = false;
                    Show();
                    Activate();
                }
                break;
        }

        UpdateTrayText();
    }

    private void ResumeMonitoring()
    {
        if (_sensorsStopped)
        {
            _sensors = new SensorService();
            _sensors.RefreshMs = Math.Max(250, _cfg.RefreshMs);
            _sensors.Start();
            _sensorsStopped = false;
        }

        int interval = IsVisible ? Math.Max(250, _cfg.RefreshMs) : Math.Max(1000, _cfg.TrayRefreshMs);
        _sensors.RefreshMs = interval;
        _timer.Interval = TimeSpan.FromMilliseconds(interval);
        _timer.Start();
        _controlTimer.Stop();
        HidePauseLabel();

        if (_hiddenByPause && !_quitting)
        {
            _hiddenByPause = false;
            Show();
            Activate();
        }

        Tick();
    }

    private void ControlTick()
    {
        if (_monitoring?.Level != PauseLevel.Soft) return;

        try
        {
            Dictionary<string, SensorInfo> snapshot = _sensors.Snapshot()
                .ToDictionary(s => s.Id, s => s, StringComparer.OrdinalIgnoreCase);

            ApplyManualPercents(snapshot);
            ApplyCurves(snapshot);
        }
        catch { /* движок кривых не должен ронять таймер */ }
    }

    private void ShowPauseLabel(string text)
    {
        if (_pauseLabel == null) return;
        _pauseLabel.Text = text;
        _pauseLabel.Visibility = Visibility.Visible;
    }

    private void HidePauseLabel()
    {
        if (_pauseLabel == null) return;
        _pauseLabel.Visibility = Visibility.Collapsed;
    }

    private void UpdateTrayText()
    {
        if (_tray == null) return;

        _tray.Text = _monitoring?.Level switch
        {
            PauseLevel.Soft => "SysMon — мониторинг на паузе",
            PauseLevel.Stopped => "SysMon — мониторинг остановлен",
            _ => "SysMon — монитор железа",
        };
    }

    private void ReloadConfig()
    {
        try
        {
            AppConfig fresh = ConfigStore.Load(_configPath);
            ApplyConfig(fresh);
        }
        catch (Exception ex)
        {
            MessageBox.Show("config.json не читается:\n" + ex.Message, "SysMon",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void RegenerateConfig()
    {
        var answer = MessageBox.Show(
            "Собрать config.json заново по датчикам этой машины?\nВсе правки в текущем файле будут потеряны.",
            "SysMon", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) return;

        ConfigStore.CopyInto(_cfg, Defaults.BuildFrom(_sensors.Snapshot()));
        ConfigStore.Save(_configPath, _cfg);
        ApplyConfig(_cfg);
        MessageBox.Show("config.json собран заново.", "SysMon",
            MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void ApplyScale(double scale)
    {
        scale = Math.Clamp(scale <= 0 ? 1 : scale, 0.6, 2.5);
        _cfg.Scale = scale;

        Shell.LayoutTransform = Transform.Identity;
        Width = _cfg.Width * scale;

        Body.Margin = new Thickness(S(13), S(9), S(13), S(12));
        Shell.CornerRadius = new CornerRadius(S(10));
        Shell.BorderThickness = new Thickness(Math.Max(1, S(1)));
    }

    /// <summary>Размер с учётом масштаба (чтобы текст рисовался в нужном кегле, а не растягивался).</summary>
    private double S(double value) => value * _cfg.Scale;

    private void OpenSettings()
    {
        AppConfig draft = ConfigStore.Clone(_cfg);
        var window = new SettingsWindow(draft) { Owner = this };

        if (window.ShowDialog() != true) return;

        if (!ConfigStore.Save(_configPath, draft))
        {
            MessageBox.Show("Не удалось записать config.json — проверь права на папку с программой.",
                "SysMon", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        ConfigStore.CopyInto(_cfg, draft);
        ApplyConfig(_cfg);
    }

    private void OpenProfiles()
    {
        AppConfig draft = ConfigStore.Clone(_cfg);
        var window = new ProfilesWindow(draft) { Owner = this };

        if (window.ShowDialog() != true) return;

        _cfg.Groups = draft.Groups;

        if (!ConfigStore.Save(_configPath, _cfg))
        {
            MessageBox.Show("Не удалось записать config.json — проверь права на папку.",
                "SysMon", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        ApplyConfig(_cfg);
    }

    private void OpenFanWindow(string focusId = null)
    {
        AppConfig draft = ConfigStore.Clone(_cfg);
        var window = new FanWindow(draft, this, focusId) { Owner = this };
        window.ShowDialog();

        // окно меняет только вентиляторы: имена, кривые, ручной процент
        _cfg.Groups = draft.Groups;
        ConfigStore.Save(_configPath, _cfg);
        ApplyConfig(_cfg);
    }

    /// <summary>
    /// Открывает «Центр управления». Окно одно: повторный вызов активирует его.
    /// quitWhenClosed — для режима --center, когда виджет скрыт и закрытие
    /// Центра должно завершить процесс.
    /// </summary>
    public void OpenCenter(bool quitWhenClosed = false)
    {
        if (quitWhenClosed) _quitWhenCenterCloses = true;

        if (_center != null)
        {
            _center.WindowState = WindowState.Normal;
            _center.Activate();
            return;
        }

        bool hostVisible = IsVisible;
        if (!hostVisible) EnsureTray();

        _center = new ControlCenterWindow(_cfg, this, () => ConfigStore.Save(_configPath, _cfg), _monitoring)
        {
            Owner = this,
            ShowInTaskbar = !hostVisible,
        };

        _center.Closed += (_, __) =>
        {
            _center = null;
            _monitoring?.LeaveCenter();

            if (_quitWhenCenterCloses)
                Application.Current.Shutdown();
        };

        _monitoring?.EnterCenter();
        _center.Show();
    }

    // ── мост для окна «Вентиляторы» ─────────────────────────────────────────

    public Dictionary<string, SensorInfo> FanSnapshot()
    {
        try
        {
            return _sensors.Snapshot().ToDictionary(s => s.Id, s => s, StringComparer.OrdinalIgnoreCase);
        }
        catch
        {
            return new Dictionary<string, SensorInfo>(StringComparer.OrdinalIgnoreCase);
        }
    }

    public bool FanCanControl(string id) => _sensors.CanControl(id);

    public bool FanSetRaw(string id, double percent) =>
        _sensors.SetControl(id, (float)Math.Clamp(percent, 0, 100));

    public bool FanSetManual(string id, double percent)
    {
        SetCurveActive(id, false);
        return _sensors.SetControl(id, (float)Math.Clamp(percent, 0, 100));
    }

    public bool FanSetAuto(string id)
    {
        SetCurveActive(id, false);
        return _sensors.ResetControl(id);
    }

    public void FanHoldCurve(string id, bool hold)
    {
        if (hold) _curveHold.Add(id);
        else _curveHold.Remove(id);
    }

    public bool FanCurveActive(string id) =>
        _curveStates.TryGetValue(id, out CurveState st) && st.Active;

    public void FanSetCurveActive(string id, bool active) => SetCurveActive(id, active);

    private void ApplyConfig(AppConfig fresh)
    {
        ConfigStore.CopyInto(_cfg, fresh);

        ApplyScale(_cfg.Scale);
        Opacity = Math.Clamp(_cfg.Opacity, 0.3, 1.0);
        Topmost = _cfg.Topmost;

        int interval;
        if (_monitoring?.Level == PauseLevel.Soft)
        {
            interval = 3000;
        }
        else
        {
            interval = IsVisible ? Math.Max(250, _cfg.RefreshMs) : Math.Max(1000, _cfg.TrayRefreshMs);
        }

        _sensors.RefreshMs = interval;
        _timer.Interval = TimeSpan.FromMilliseconds(interval);

        _needsFirstConfig = _cfg.Groups == null || _cfg.Groups.Count == 0;
        _curveStates.Clear(); // в конфиге могли поменяться Enabled/точки
        _curveHold.Clear();   // окно закрыто — никаких временных удержаний
        BuildUi();

        _center?.RebuildFanView();

        if (_monitoring?.Level != PauseLevel.Stopped)
            Tick();
    }

    private void RunDump()
    {
        // Второй экземпляр библиотеки конфликтует с драйвером, поэтому берём живой снимок
        // уже работающего сервиса, а не открываем новый.
        string path = IOPath.Combine(AppContext.BaseDirectory, "sensors.txt");
        try
        {
            Dump.Write(path, _sensors.Snapshot(), _sensors.Status);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show("Не смог выгрузить датчики:\n" + ex.Message, "SysMon",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OpenConfig()
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(_configPath) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show("Не смог открыть config.json:\n" + ex.Message, "SysMon",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void Quit()
    {
        if (_quitting) return;
        _quitting = true;

        SavePosition();
        _timer.Stop();
        _controlTimer.Stop();
        _sensors.Shutdown();

        RestorePowerOnExit();

        if (_tray != null) { _tray.Visible = false; _tray.Dispose(); _tray = null; }

        Application.Current.Shutdown();
    }

    /// <summary>Если включено — вернуть схему питания и её параметры перед выходом.</summary>
    private void RestorePowerOnExit()
    {
        if (!_cfg.Power.RestoreOnExit) return;
        if (!Guid.TryParse(_cfg.Power.OriginalSchemeGuid, out Guid original)) return;
        if (!PowerPlans.List().Any(s => s.Guid == original)) return;

        if (_cfg.Power.OriginalMinState.HasValue && _cfg.Power.OriginalMaxState.HasValue)
        {
            PowerPlans.WriteSettings(original, new PowerSettings(
                _cfg.Power.OriginalMinState.Value,
                _cfg.Power.OriginalMaxState.Value,
                _cfg.Power.OriginalBoostMode ?? 1));
        }

        PowerPlans.SetActive(original);
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        // крестик и Alt+F4 закрывают программу; свернуть в трей можно кнопкой «—»
        if (_quitting) return;

        e.Cancel = true;
        Quit();
    }

    private static Brush Frozen(string hex)
    {
        var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(hex);
        brush.Freeze();
        return brush;
    }

    private static Brush FrozenArgb(byte a, byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }

    private sealed class RowView
    {
        public RowConfig Cfg;
        public TextBlock LabelText;
        public TextBlock ValueText;
        public TextBlock RpmText;
        public TextBlock ModeText;
        public Border ModeChip;
        public Grid BarHost;
        public Border BarFill;
        public Canvas GraphCanvas;
        public Polyline GraphLine;
        public List<(DateTime Time, double Value)> Samples;
    }
}



