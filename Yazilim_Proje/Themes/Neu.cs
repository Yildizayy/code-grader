using System.Windows;

namespace ProgLab.Themes;

/// <summary>
/// Neumorphism temasındaki şablonların kullandığı ekli (attached) özellikler.
/// Örn: &lt;Button t:Neu.CornerRadius="20"/&gt; veya &lt;Button t:Neu.IsActive="{Binding IsSelected}"/&gt;
/// </summary>
public static class Neu
{
    public static readonly DependencyProperty CornerRadiusProperty =
        DependencyProperty.RegisterAttached("CornerRadius", typeof(CornerRadius), typeof(Neu),
            new FrameworkPropertyMetadata(new CornerRadius(12)));

    public static CornerRadius GetCornerRadius(DependencyObject d) => (CornerRadius)d.GetValue(CornerRadiusProperty);
    public static void SetCornerRadius(DependencyObject d, CornerRadius value) => d.SetValue(CornerRadiusProperty, value);

    /// <summary>Sekme / menü düğmelerinde "seçili" durumunu belirtir.</summary>
    public static readonly DependencyProperty IsActiveProperty =
        DependencyProperty.RegisterAttached("IsActive", typeof(bool), typeof(Neu),
            new FrameworkPropertyMetadata(false));

    public static bool GetIsActive(DependencyObject d) => (bool)d.GetValue(IsActiveProperty);
    public static void SetIsActive(DependencyObject d, bool value) => d.SetValue(IsActiveProperty, value);
}
