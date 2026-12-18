using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace ProgLab.Core;

/// <summary>
/// Şifre kutusuna "şifreyi göster" düğmesi bağlar. Şablonda PART_Reveal (göz düğmesi) ve PART_Plain
/// (açık metin kutusu) bulunmalıdır; düğmeye basılınca şifre açık metin olarak görünür ve orada da düzenlenebilir.
/// </summary>
public static class PasswordReveal
{
    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
        "IsEnabled", typeof(bool), typeof(PasswordReveal), new PropertyMetadata(false, OnIsEnabledChanged));

    public static bool GetIsEnabled(DependencyObject d) => (bool)d.GetValue(IsEnabledProperty);
    public static void SetIsEnabled(DependencyObject d, bool value) => d.SetValue(IsEnabledProperty, value);

    private static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is PasswordBox box && e.NewValue is true)
            box.Loaded += (_, _) => Attach(box);
    }

    private static void Attach(PasswordBox box)
    {
        box.ApplyTemplate();
        if (box.Template.FindName("PART_Reveal", box) is not ToggleButton reveal ||
            box.Template.FindName("PART_Plain", box) is not TextBox plain ||
            box.Template.FindName("PART_ContentHost", box) is not FrameworkElement host ||
            reveal.Tag is "bagli")
            return;

        reveal.Tag = "bagli"; // sekme değişince Loaded tekrar gelir; olaylar iki kez bağlanmasın
        bool syncing = false;

        reveal.Checked += (_, _) =>
        {
            syncing = true;
            plain.Text = box.Password;
            syncing = false;
            host.Visibility = Visibility.Hidden;
            plain.Visibility = Visibility.Visible;
            reveal.ToolTip = "Şifreyi gizle";
            plain.Focus();
            plain.CaretIndex = plain.Text.Length;
        };
        reveal.Unchecked += (_, _) =>
        {
            plain.Visibility = Visibility.Collapsed;
            host.Visibility = Visibility.Visible;
            reveal.ToolTip = "Şifreyi göster";
            box.Focus();
        };

        // Açık metinde yapılan değişiklik şifre kutusuna yazılır (PasswordChanged ViewModel'i günceller)
        plain.TextChanged += (_, _) =>
        {
            if (!syncing && box.Password != plain.Text)
                box.Password = plain.Text;
        };
        // Şifre kutusu dışarıdan temizlenirse (ör. kayıt sonrası) açık metin de güncellenir
        box.PasswordChanged += (_, _) =>
        {
            if (plain.Text == box.Password) return;
            syncing = true;
            plain.Text = box.Password;
            syncing = false;
        };
    }
}
