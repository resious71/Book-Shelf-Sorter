using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using BookShelfSorter.App.ViewModels;
using BookShelfSorter.Core.Library;
using LiveChartsCore;
using LiveChartsCore.Measure;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using LiveChartsCore.SkiaSharpView.WPF;
using SkiaSharp;

namespace BookShelfSorter.App.Views;

/// <summary>표의 앞 항목을 가로 막대로 그린다. 막대를 누르면 그 항목의 책 목록이 열린다(R53).</summary>
public sealed class StatChart : UserControl
{
    public const int MaxBars = 10;
    private static readonly SKTypeface Font = SKTypeface.FromFamilyName("Malgun Gothic");
    private readonly CartesianChart _chart = new() { TooltipPosition = TooltipPosition.Top, AnimationsSpeed = TimeSpan.FromMilliseconds(200), ZoomMode = ZoomAndPanMode.None, Background = Brushes.Transparent };
    private IReadOnlyList<StatRow> _shown = [];

    public static readonly DependencyProperty RowsProperty = DependencyProperty.Register(nameof(Rows), typeof(IReadOnlyList<StatRow>), typeof(StatChart), new(null, (d, _) => ((StatChart)d).Draw()));
    public static readonly DependencyProperty ShowSizeProperty = DependencyProperty.Register(nameof(ShowSize), typeof(bool), typeof(StatChart), new(false, (d, _) => ((StatChart)d).Draw()));
    public static readonly DependencyProperty SelectedRowProperty = DependencyProperty.Register(nameof(SelectedRow), typeof(StatRow), typeof(StatChart),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

    public StatChart()
    {
        Content = _chart;
        _chart.DataPointerDown += (_, points) =>
        {
            if (points.FirstOrDefault() is { } point && point.Index >= 0 && point.Index < _shown.Count) SelectedRow = _shown[point.Index];
        };
        Loaded += (_, _) => Draw();
    }

    public IReadOnlyList<StatRow>? Rows { get => (IReadOnlyList<StatRow>?)GetValue(RowsProperty); set => SetValue(RowsProperty, value); }
    public bool ShowSize { get => (bool)GetValue(ShowSizeProperty); set => SetValue(ShowSizeProperty, value); }
    public StatRow? SelectedRow { get => (StatRow?)GetValue(SelectedRowProperty); set => SetValue(SelectedRowProperty, value); }

    private SKColor Color(string key) => TryFindResource(key) is SolidColorBrush { Color: var c } brush ? new SKColor(c.R, c.G, c.B, (byte)(c.A * brush.Opacity)) : SKColors.Gray;
    private SolidColorPaint Paint(string key) => new(Color(key)) { SKTypeface = Font };

    private void Draw()
    {
        if (!IsLoaded) return;
        _shown = [.. (Rows ?? []).Take(MaxBars)];
        Visibility = _shown.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (_shown.Count == 0) return;
        var compare = !ShowSize && _shown.Any(x => x.Expected is not null);
        List<ISeries> series = [];
        if (compare) series.Add(Bars("예상", [.. _shown.Select(x => (double)(x.Expected ?? 0))], "ChartExpected"));
        series.Add(Bars(compare ? "실제" : ShowSize ? "용량" : "권수", [.. _shown.Select(x => ShowSize ? x.Size : (double)x.Books)], "ChartBar"));
        _chart.LegendPosition = compare ? LegendPosition.Top : LegendPosition.Hidden;
        _chart.LegendTextPaint = _chart.TooltipTextPaint = Paint("TextFillColorPrimaryBrush");
        _chart.LegendTextSize = _chart.TooltipTextSize = 12;
        _chart.TooltipBackgroundPaint = new SolidColorPaint(Color("ChartTooltip"));
        _chart.YAxes = [new Axis
        {
            Labels = [.. _shown.Select(x => x.Name.Length > 16 ? x.Name[..15] + "…" : x.Name)], IsInverted = true, LabelsPaint = Paint("TextFillColorPrimaryBrush"), TextSize = 12,
            MinStep = 1, ForceStepToMin = true, SeparatorsPaint = null, TicksPaint = null,
        }];
        // 막대 끝에 숫자가 있으므로 눈금은 그리지 않는다. 숫자가 잘리지 않게 오른쪽을 비운다.
        var max = _shown.Max(x => ShowSize ? x.Size : (double)Math.Max(x.Books, x.Expected ?? 0));
        _chart.XAxes = [new Axis { MinLimit = 0, MaxLimit = Math.Max(1, max * 1.18), IsVisible = false }];
        _chart.Series = series;
        Height = 34 + _shown.Count * (compare ? 38 : 25);
    }

    private RowSeries<double> Bars(string name, double[] values, string color)
    {
        string Text(double value) => ShowSize ? BookRow.FormatSize((long)value) : $"{value:N0}권";
        return new RowSeries<double>
        {
            Name = name, Values = values, Fill = new SolidColorPaint(Color(color)), Stroke = null, MaxBarWidth = 16, Padding = 2, Rx = 4, Ry = 4,
            DataLabelsPaint = Paint("TextFillColorPrimaryBrush"), DataLabelsSize = 12, DataLabelsPosition = DataLabelsPosition.End, DataLabelsFormatter = x => Text(x.Model),
            XToolTipLabelFormatter = x => Text(x.Model), YToolTipLabelFormatter = x => _shown.ElementAtOrDefault(x.Index)?.Name ?? "",
        };
    }
}
