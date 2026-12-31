using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace BookShelfSorter.App.Views;

/// <summary>장르 탭에 그 장르의 파스텔 색을 입힌다(R105). 색은 테마의 `Genre…Fill`, `Genre…Line`, `Genre…Strong`이다.</summary>
public static class GenreTone
{
    public static readonly DependencyProperty KeyProperty = DependencyProperty.RegisterAttached("Key", typeof(string), typeof(GenreTone), new PropertyMetadata(null, OnKeyChanged));
    /// <summary>고른 탭의 바탕색.</summary>
    public static readonly DependencyProperty StrongProperty = DependencyProperty.RegisterAttached("Strong", typeof(Brush), typeof(GenreTone));

    public static string? GetKey(DependencyObject x) => (string?)x.GetValue(KeyProperty);
    public static void SetKey(DependencyObject x, string? value) => x.SetValue(KeyProperty, value);
    public static Brush? GetStrong(DependencyObject x) => (Brush?)x.GetValue(StrongProperty);
    public static void SetStrong(DependencyObject x, Brush? value) => x.SetValue(StrongProperty, value);

    private static void OnKeyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Control control || e.NewValue is not string key) return;
        control.SetResourceReference(Control.BackgroundProperty, key + "Fill");
        control.SetResourceReference(Control.BorderBrushProperty, key + "Line");
        control.SetResourceReference(StrongProperty, key + "Strong");
    }
}
