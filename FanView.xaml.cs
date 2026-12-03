using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace SysMon;

/// <summary>
/// Что окно вентиляторов может делать с живым железом. Реализует MainWindow,
/// чтобы окно не тащило за собой весь виджет.
/// </summary>
public interface IFanHost
{
    Dictionary<string, SensorInfo> FanSnapshot();
    bool FanCanControl(string id);
    bool FanSetRaw(string id, double percent);
    bool FanSetManual(string id, double percent);
    bool FanSetAuto(string id);
    void FanHoldCurve(string id, bool hold);
    bool FanCurveActive(string id);
    void FanSetCurveActive(string id, bool active);
}

/// <summary>
/// Вентиляторы: человеческие имена каналов, опознание по звуку, ручной процент,
/// кривые с проверкой значений. Управление живёт только здесь; в виджете — только показ.
/// </summary>
public partial class FanView : UserControl
{
    private const double TempMin = 20;
    private const double TempMax = 100;
    private const double PlotWidth = 560;
    private const double PlotHeight = 220;
    private const int MaxPoints = 12;
    private const int SpinSeconds = 8;

    private static readonly Brush GridBrush = Frozen("#232A35");
    private static readonly Brush AxisTextBrush = Frozen("#6B7484");
    private static readonly Brush CurveBrush = Frozen("#5B9DFF");
    private static readonly Brush PointBrush = Frozen("#3DDC84");
    private static readonly Brush DimBrush = Frozen("#7D8798");

    private AppConfig _cfg;
    private IFanHost _host;
    private readonly List<RowConfig> _fans = new();
    private readonly List<ListBoxItem> _items = new();
    private readonly List<TextBlock> _itemStatus = new();
    private readonly List<CurvePoint> _points = new();

    public event EventHandler DoneRequested;

    private readonly DispatcherTimer _live = new();
    private readonly DispatcherTimer _spin = new();

    private RowConfig _current;
    private CurvePoint _drag;

    private string _spinId;
    private DateTime _spinUntil;
    private bool _spinPrevCurve;
    private double? _spinPrevManual;
    private bool _syncing;

    public FanView()
    {
        InitializeComponent();
    }

    /// <summary>Наполняет вкладку: конфиг, живое железо, канал в фокусе.</summary>
    public void Init(AppConfig cfg, IFanHost host, string focusId = null, bool showDone = true)
    {
        _cfg = cfg;
        _host = host;
        DoneButton.Visibility = showDone ? Visibility.Visible : Visibility.Collapsed;

        foreach (GroupConfig group in _cfg.Groups ?? new List<GroupConfig>())
        {
            if (group?.Rows == null) continue;

            foreach (RowConfig row in group.Rows)
            {
                if (row != null && row.Control && !string.IsNullOrWhiteSpace(row.Id))
                    _fans.Add(row);
            }
        }

        BuildList();

        if (_fans.Count == 0)
        {
            NoFansText.Visibility = Visibility.Visible;
            FanTitle.Text = "Нет каналов";
            SetControlsEnabled(false);
        }
        else
        {
            int index = _fans.FindIndex(r => string.Equals(r.Id, focusId, StringComparison.OrdinalIgnoreCase));
            FanList.SelectedIndex = index >= 0 ? index : 0;
        }

        _live.Interval = TimeSpan.FromSeconds(1);
        _live.Tick += (_, __) => RefreshLive();
        _live.Start();

        _spin.Interval = TimeSpan.FromMilliseconds(200);
        _spin.Tick += (_, __) => SpinTick();

        RefreshLive();
    }

    // ── список каналов ─────────────────────────────────────────────────────

    private void BuildList()
    {
        FanList.Items.Clear();
        _items.Clear();
        _itemStatus.Clear();

        for (int i = 0; i < _fans.Count; i++)
        {
            var name = new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(_fans[i].Label) ? "Вентилятор " + (i + 1) : _fans[i].Label,
                FontSize = 12,
                Foreground = Frozen("#E6EAF2"),
                TextTrimming = TextTrimming.CharacterEllipsis,
            };

            var status = new TextBlock
            {
                Text = "—",
                FontSize = 10,
                Foreground = DimBrush,
                Margin = new Thickness(0, 1, 0, 0),
            };

            var stack = new StackPanel();
            stack.Children.Add(name);
            stack.Children.Add(status);

            var item = new ListBoxItem { Content = stack, Tag = _fans[i] };
            FanList.Items.Add(item);
            _items.Add(item);
            _itemStatus.Add(status);
        }
    }

    private void FanList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        int index = FanList.SelectedIndex;
        if (index < 0 || index >= _fans.Count) return;

        StopSpin(restore: true);

        _current = _fans[index];
        LoadCurve();
        Redraw();
        RefreshLive();
    }

    private void LoadCurve()
    {
        _points.Clear();

        CurveConfig curve = _current?.Curve;
        if (curve?.Points is { Count: > 0 })
        {
            foreach (CurvePoint p in curve.Points)
                if (p != null) _points.Add(new CurvePoint { Temp = p.Temp, Percent = p.Percent });
        }

        if (_points.Count < 2)
        {
            _points.Clear();
            _points.Add(new CurvePoint { Temp = 40, Percent = 30 });
            _points.Add(new CurvePoint { Temp = 75, Percent = 85 });
        }

        EnabledBox.IsChecked = curve?.Enabled ?? false;
        HysteresisBox.Text = (curve?.Hysteresis ?? 2).ToString("0.#", CultureInfo.InvariantCulture);
        MaxStepBox.Text = (curve?.MaxStep ?? 10).ToString("0.#", CultureInfo.InvariantCulture);
        MinPercentBox.Text = Math.Clamp(_current?.MinPercent ?? 20, 0, 100).ToString("0.#", CultureInfo.InvariantCulture);

        string source = curve?.Source ?? "cpu";
        int sourceIndex = source.ToLowerInvariant() switch
        {
            "cpu" => 0,
            "gpu" => 1,
            "gpu-mem" => 2,
            _ => 3,
        };
        SourceBox.SelectedIndex = sourceIndex;
        CustomSourceBox.Text = sourceIndex == 3 ? source : "";
        CustomSourceBox.Visibility = sourceIndex == 3 ? Visibility.Visible : Visibility.Collapsed;

        NameBox.Text = string.IsNullOrWhiteSpace(_current?.Label)
            ? "Вентилятор " + (FanList.SelectedIndex + 1)
            : _current.Label;

        FanTitle.Text = NameBox.Text;
    }

    private void SetControlsEnabled(bool enabled)
    {
        ManualSlider.IsEnabled = enabled;
        ManualBox.IsEnabled = enabled;
        ApplyManualButton.IsEnabled = enabled;
        SpinButton.IsEnabled = enabled;
        Plot.IsEnabled = enabled;
        SaveCurveButton.IsEnabled = enabled;
    }

    // ── живое состояние ────────────────────────────────────────────────────

    private void RefreshLive()
    {
        Dictionary<string, SensorInfo> snapshot = _host?.FanSnapshot()
            ?? new Dictionary<string, SensorInfo>(StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < _fans.Count; i++)
        {
            RowConfig row = _fans[i];
            snapshot.TryGetValue(row.Id, out SensorInfo sensor);

            string mode = ModeText(row, sensor);
            string value = sensor?.Value.HasValue == true ? Math.Round(sensor.Value.Value) + " %" : "—";
            string text = mode + " · " + value;

            if (_itemStatus[i].Text != text) _itemStatus[i].Text = text;
        }

        if (_current == null) return;

        snapshot.TryGetValue(_current.Id, out SensorInfo live);
        string state;

        if (live?.Value.HasValue != true)
            state = "Канал не отдаёт значение.";
        else
        {
            state = "Сейчас: " + Math.Round(live.Value.Value) + " %";
            SensorInfo tach = FindTach(snapshot, _current.Id);
            if (tach?.Value.HasValue == true)
                state += " · " + Math.Round(tach.Value.Value) + " об/мин";

            state += " · режим: " + ModeText(_current, live);

            if (!live.CanControl)
                state += " (управление недоступно)";
        }

        if (StatusText.Text != state) StatusText.Text = state;

        bool canControl = live?.CanControl == true && _host != null;
        SpinButton.IsEnabled = canControl;
        ManualSlider.IsEnabled = canControl;
        ManualBox.IsEnabled = canControl;
        ApplyManualButton.IsEnabled = canControl;

        // ползунок и поле повторяют реальный процент, но не мешают вводу
        if (live?.Value.HasValue == true && !ManualSlider.IsMouseCaptureWithin && !ManualBox.IsKeyboardFocusWithin)
        {
            _syncing = true;
            double value = Math.Clamp(Math.Round(live.Value.Value), 0, 100);
            if (Math.Abs(ManualSlider.Value - value) > 1) ManualSlider.Value = value;
            string text = ((int)value).ToString(CultureInfo.InvariantCulture);
            if (ManualBox.Text != text) ManualBox.Text = text;
            _syncing = false;
        }

        UpdatePreview(snapshot);
    }

    private string ModeText(RowConfig row, SensorInfo sensor)
    {
        if (sensor == null) return "нет данных";
        if (_host != null && _host.FanCurveActive(row.Id)) return "кривая";
        if (sensor.SoftwareControl) return "ручной";
        return "авто";
    }

    private void UpdatePreview(Dictionary<string, SensorInfo> snapshot)
    {
        if (_current == null)
        {
            PreviewText.Text = "";
            return;
        }

        double min = ParseDouble(MinPercentBox.Text, 20);
        double? temp = ResolveSourceTemp(SelectedSource(), snapshot);

        if (!temp.HasValue)
        {
            PreviewText.Text = "Источник температуры сейчас не отдаёт значение.";
            return;
        }

        double percent = Math.Max(min, EvaluatePoints(temp.Value));
        PreviewText.Text = $"Сейчас {Math.Round(temp.Value)} °C → кривая даст {Math.Round(percent)} %";
    }

    private string SelectedSource() => SourceBox.SelectedIndex switch
    {
        0 => "cpu",
        1 => "gpu",
        2 => "gpu-mem",
        _ => CustomSourceBox.Text?.Trim() ?? "",
    };

    private static double? ResolveSourceTemp(string source, Dictionary<string, SensorInfo> snapshot)
    {
        if (string.IsNullOrWhiteSpace(source)) return null;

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
            .Where(s => s.Type == LibreHardwareMonitor.Hardware.SensorType.Temperature && s.Value.HasValue);

        SensorInfo hit = temps.FirstOrDefault(s => s.Name != null &&
                                                   s.Name.Contains(namePart, StringComparison.OrdinalIgnoreCase));

        if (hit == null && source.Equals("cpu", StringComparison.OrdinalIgnoreCase))
            hit = temps.FirstOrDefault(s => s.Name != null &&
                                            s.Name.Contains("CPU Package", StringComparison.OrdinalIgnoreCase));

        return hit?.Value;
    }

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
        if (index == null || !snapshot.TryGetValue(controlId, out SensorInfo control)) return null;

        return snapshot.Values.FirstOrDefault(s =>
            s.Type == LibreHardwareMonitor.Hardware.SensorType.Fan &&
            s.Value.HasValue &&
            string.Equals(s.Hardware, control.Hardware, StringComparison.OrdinalIgnoreCase) &&
            TrailingIndex(s.Id) == index);
    }

    private static string TrailingIndex(string id)
    {
        int slash = id.LastIndexOf('/');
        return slash >= 0 && slash + 1 < id.Length ? id.Substring(slash + 1) : null;
    }

    // ── имя канала ─────────────────────────────────────────────────────────

    private void ApplyName_Click(object sender, RoutedEventArgs e) => ApplyName();

    private void NameBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        ApplyName();
        e.Handled = true;
    }

    private void NameBox_LostFocus(object sender, RoutedEventArgs e) => ApplyName();

    private void ApplyName()
    {
        if (_current == null) return;

        string name = (NameBox.Text ?? "").Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            name = "Вентилятор " + (FanList.SelectedIndex + 1);
            NameBox.Text = name;
        }

        _current.Label = name;
        FanTitle.Text = name;

        int index = FanList.SelectedIndex;
        if (index >= 0 && index < _items.Count && _items[index].Content is StackPanel stack &&
            stack.Children.Count > 0 && stack.Children[0] is TextBlock title)
            title.Text = name;
    }

    // ── ручное управление ──────────────────────────────────────────────────

    private void ManualSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncing || _current == null) return;
        ApplyManual((int)Math.Round(e.NewValue));
    }

    private void ManualBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        ApplyManualFromBox();
        e.Handled = true;
    }

    private void ApplyManual_Click(object sender, RoutedEventArgs e) => ApplyManualFromBox();

    private void ApplyManualFromBox()
    {
        double value = Math.Clamp(ParseDouble(ManualBox.Text, 50), 0, 100);
        ManualBox.Text = Math.Round(value).ToString(CultureInfo.InvariantCulture);
        ApplyManual((int)Math.Round(value));
    }

    private void ApplyManual(int percent)
    {
        if (_current == null || _host == null) return;

        StopSpin(restore: true);
        if (!_host.FanSetManual(_current.Id, percent)) return;

        _current.ManualPercent = percent;
        if (_current.Curve != null) _current.Curve.Enabled = false; // ручной режим выключает кривую насовсем
        if (EnabledBox.IsChecked == true) EnabledBox.IsChecked = false;
    }

    private void Auto_Click(object sender, RoutedEventArgs e)
    {
        if (_current == null || _host == null) return;

        StopSpin(restore: true);
        _host.FanSetAuto(_current.Id);
        _current.ManualPercent = null;
        if (_current.Curve != null) _current.Curve.Enabled = false;
        if (EnabledBox.IsChecked == true) EnabledBox.IsChecked = false;
        RefreshLive();
    }

    // ── «покрутить» ────────────────────────────────────────────────────────

    private void Spin_Click(object sender, RoutedEventArgs e)
    {
        if (_current == null || _host == null) return;

        if (_spinId != null)
        {
            StopSpin(restore: true);
            return;
        }

        _spinId = _current.Id;
        _spinPrevCurve = _host.FanCurveActive(_current.Id);
        _spinPrevManual = _current.ManualPercent;
        _spinUntil = DateTime.UtcNow.AddSeconds(SpinSeconds);

        _host.FanHoldCurve(_spinId, true);

        if (!_host.FanSetRaw(_spinId, 100))
        {
            _host.FanHoldCurve(_spinId, false);
            _spinId = null;
            return;
        }

        SpinButton.Content = $"Остановить ({SpinSeconds})";
        _spin.Start();
    }

    private void SpinTick()
    {
        int left = (int)Math.Ceiling((_spinUntil - DateTime.UtcNow).TotalSeconds);

        if (left <= 0)
        {
            StopSpin(restore: true);
            return;
        }

        SpinButton.Content = $"Остановить ({left})";
        RefreshLive();
    }

    private void StopSpin(bool restore)
    {
        if (_spinId == null) return;

        string id = _spinId;
        _spinId = null;
        _spin.Stop();
        SpinButton.Content = "Покрутить 100 %";

        if (_host == null) return;

        _host.FanHoldCurve(id, false);

        if (!restore) return;

        if (_spinPrevCurve)
        {
            _host.FanSetCurveActive(id, true); // движок вернёт процент по кривой
        }
        else if (_spinPrevManual.HasValue)
        {
            _host.FanSetManual(id, _spinPrevManual.Value);
        }
        else
        {
            _host.FanSetAuto(id);
        }

        _spinPrevCurve = false;
        _spinPrevManual = null;
    }

    // ── рисование кривой ───────────────────────────────────────────────────

    private void SourceBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (CustomSourceBox == null) return;
        CustomSourceBox.Visibility = SourceBox.SelectedIndex == 3 ? Visibility.Visible : Visibility.Collapsed;
    }

    private double CurrentMinPercent() => Math.Clamp(ParseDouble(MinPercentBox.Text, 20), 0, 100);

    private void Redraw()
    {
        Plot.Children.Clear();

        for (int t = 20; t <= 100; t += 20)
        {
            double x = TempToX(t);
            Plot.Children.Add(new Line
            {
                X1 = x, Y1 = 0, X2 = x, Y2 = PlotHeight,
                Stroke = GridBrush, StrokeThickness = 1,
            });

            var label = new TextBlock { Text = t + "°", FontSize = 9, Foreground = AxisTextBrush };
            Canvas.SetLeft(label, x + 2);
            Canvas.SetTop(label, PlotHeight + 3);
            Plot.Children.Add(label);
        }

        for (int p = 25; p <= 100; p += 25)
        {
            double y = PercentToY(p);
            Plot.Children.Add(new Line
            {
                X1 = 0, Y1 = y, X2 = PlotWidth, Y2 = y,
                Stroke = GridBrush, StrokeThickness = 1,
            });

            var label = new TextBlock { Text = p + "%", FontSize = 9, Foreground = AxisTextBrush };
            Canvas.SetLeft(label, 3);
            Canvas.SetTop(label, Math.Max(2, y - 12));
            Plot.Children.Add(label);
        }

        // линия минимального процента
        double min = CurrentMinPercent();
        if (min > 0)
        {
            double y = PercentToY(min);
            Plot.Children.Add(new Line
            {
                X1 = 0, Y1 = y, X2 = PlotWidth, Y2 = y,
                Stroke = Frozen("#F5C542"), StrokeThickness = 1, StrokeDashArray = new DoubleCollection { 3, 3 },
            });
            var minLabel = new TextBlock { Text = "min " + min.ToString("0.#") + "%", FontSize = 9, Foreground = Frozen("#F5C542") };
            Canvas.SetLeft(minLabel, PlotWidth - 74);
            Canvas.SetTop(minLabel, Math.Max(2, y - 12));
            Plot.Children.Add(minLabel);
        }

        var ordered = _points.OrderBy(p => p.Temp).ToList();

        var line = new Polyline
        {
            Stroke = CurveBrush,
            StrokeThickness = 2,
            StrokeLineJoin = PenLineJoin.Round,
        };

        foreach (CurvePoint point in ordered)
            line.Points.Add(new Point(TempToX(point.Temp), PercentToY(point.Percent)));

        Plot.Children.Add(line);

        foreach (CurvePoint point in _points)
        {
            var dot = new Ellipse
            {
                Width = 11,
                Height = 11,
                Fill = point == _drag ? Brushes.White : PointBrush,
                Stroke = Frozen("#0F1319"),
                StrokeThickness = 1,
                Tag = point,
                Cursor = Cursors.Hand,
            };

            Canvas.SetLeft(dot, TempToX(point.Temp) - 5.5);
            Canvas.SetTop(dot, PercentToY(point.Percent) - 5.5);

            dot.MouseRightButtonDown += (_, e) =>
            {
                if (_points.Count > 2)
                {
                    _points.Remove(point);
                    Redraw();
                }
                e.Handled = true;
            };

            Plot.Children.Add(dot);
        }
    }

    private static double TempToX(double temp) =>
        Math.Clamp((temp - TempMin) / (TempMax - TempMin) * PlotWidth, 0, PlotWidth);

    private static double PercentToY(double percent) =>
        Math.Clamp(PlotHeight - percent / 100.0 * PlotHeight, 0, PlotHeight);

    private static double XToTemp(double x) =>
        Math.Clamp(TempMin + x / PlotWidth * (TempMax - TempMin), TempMin, TempMax);

    private double YToPercent(double y) =>
        Math.Clamp(100 - y / PlotHeight * 100, CurrentMinPercent(), 100);

    // ── мышь ───────────────────────────────────────────────────────────────

    private void Plot_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_current == null) return;

        if (e.OriginalSource is Ellipse el && el.Tag is CurvePoint existing)
        {
            _drag = existing;
            Plot.CaptureMouse();
            Redraw();
            e.Handled = true;
            return;
        }

        if (e.OriginalSource != Plot) return;
        if (_points.Count >= MaxPoints) return;

        Point pos = e.GetPosition(Plot);
        var added = new CurvePoint
        {
            Temp = Math.Round(XToTemp(pos.X)),
            Percent = Math.Round(YToPercent(pos.Y)),
        };

        _points.Add(added);
        _drag = added;
        Plot.CaptureMouse();
        Redraw();
        e.Handled = true;
    }

    private void Plot_MouseMove(object sender, MouseEventArgs e)
    {
        if (_drag == null) return;

        Point pos = e.GetPosition(Plot);
        _drag.Temp = Math.Round(XToTemp(pos.X));
        _drag.Percent = Math.Round(YToPercent(pos.Y));
        Redraw();
    }

    private void Plot_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_drag == null) return;

        _drag = null;
        Plot.ReleaseMouseCapture();
        Redraw();
    }

    private void Plot_MouseLeave(object sender, MouseEventArgs e)
    {
        if (_drag == null) return;

        _drag = null;
        Plot.ReleaseMouseCapture();
        Redraw();
    }

    // ── сохранение кривой ──────────────────────────────────────────────────

    private void SaveCurve_Click(object sender, RoutedEventArgs e)
    {
        if (_current == null) return;

        string source = SelectedSource();
        if (string.IsNullOrWhiteSpace(source))
        {
            MessageBox.Show("Укажи источник температуры.", "Вентиляторы", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        double min = CurrentMinPercent();
        double hysteresis = Math.Clamp(ParseDouble(HysteresisBox.Text, 2), 1, 20);
        double maxStep = Math.Clamp(ParseDouble(MaxStepBox.Text, 10), 1, 50);

        HysteresisBox.Text = hysteresis.ToString("0.#", CultureInfo.InvariantCulture);
        MaxStepBox.Text = maxStep.ToString("0.#", CultureInfo.InvariantCulture);
        MinPercentBox.Text = min.ToString("0.#", CultureInfo.InvariantCulture);

        List<CurvePoint> points = ConfigStore.NormalizeCurve(_points, min);

        if (points.Count < 2)
        {
            MessageBox.Show("Нужно хотя бы две точки на разных температурах.", "Вентиляторы",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        _points.Clear();
        foreach (CurvePoint p in points) _points.Add(p);

        bool enabled = EnabledBox.IsChecked == true;

        _current.MinPercent = min;
        _current.Curve = new CurveConfig
        {
            Enabled = enabled,
            Source = source,
            Hysteresis = hysteresis,
            MaxStep = maxStep,
            Points = points.Select(p => new CurvePoint { Temp = p.Temp, Percent = p.Percent }).ToList(),
        };

        if (_host != null)
        {
            if (enabled)
            {
                _current.ManualPercent = null;
                _host.FanSetCurveActive(_current.Id, true);
            }
            else
            {
                _host.FanSetCurveActive(_current.Id, false);
                if (_current.ManualPercent.HasValue)
                    _host.FanSetManual(_current.Id, _current.ManualPercent.Value);
                else
                    _host.FanSetAuto(_current.Id);
            }
        }

        Redraw();
        RefreshLive();
        PreviewText.Text = "Кривая сохранена: " + points.Count + " точек.";
    }

    private double EvaluatePoints(double temp)
    {
        var points = _points.Where(p => p != null).OrderBy(p => p.Temp).ToList();
        if (points.Count == 0) return CurrentMinPercent();

        if (temp <= points[0].Temp) return Math.Clamp(points[0].Percent, CurrentMinPercent(), 100);
        if (temp >= points[^1].Temp) return Math.Clamp(points[^1].Percent, CurrentMinPercent(), 100);

        for (int i = 1; i < points.Count; i++)
        {
            if (temp > points[i].Temp) continue;

            double t0 = points[i - 1].Temp, t1 = points[i].Temp;
            double p0 = points[i - 1].Percent, p1 = points[i].Percent;
            double k = t1 - t0 <= 0 ? 0 : (temp - t0) / (t1 - t0);
            return Math.Clamp(p0 + (p1 - p0) * k, CurrentMinPercent(), 100);
        }

        return Math.Clamp(points[^1].Percent, CurrentMinPercent(), 100);
    }

    private void Done_Click(object sender, RoutedEventArgs e) => DoneRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>Останавливает таймеры и возвращает «покрутить» в прежний режим.</summary>
    public void Shutdown()
    {
        _live.Stop();
        StopSpin(restore: true);
    }

    private static double ParseDouble(string text, double fallback) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) ? value : fallback;

    private static Brush Frozen(string hex)
    {
        var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(hex);
        brush.Freeze();
        return brush;
    }
}
