using System;
using System.Windows;
using System.Windows.Controls;
using ProgLab.Models;

namespace ProgLab.Views.Instructor;

public partial class ExtraTimeDialog : Window
{
    private readonly Exam _exam;

    public int AddedMinutes { get; private set; }

    public ExtraTimeDialog(Exam exam)
    {
        InitializeComponent();
        _exam = exam;

        ExamInfoText.Text = $"Sınav: {exam.Title}\nMevcut Saat: {exam.TimeRangeText} ({exam.DurationMinutes} dk)";
        UpdatePreview();

        Loaded += (_, _) =>
        {
            MinutesTextBox.Focus();
            MinutesTextBox.SelectAll();
        };
    }

    private void PresetButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string tag)
        {
            MinutesTextBox.Text = tag;
            MinutesTextBox.CaretIndex = MinutesTextBox.Text.Length;
        }
    }

    private void MinutesTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        UpdatePreview();
    }

    private void UpdatePreview()
    {
        if (PreviewText == null || ErrorText == null)
            return;

        if (!TryGetValidMinutes(out int minutes, out string error))
        {
            ErrorText.Text = error;
            ErrorText.Visibility = Visibility.Visible;
            PreviewText.Text = "Geçerli bir dakika değeri girin (1 - 240 dk).";
            return;
        }

        ErrorText.Visibility = Visibility.Collapsed;
        var (_, newEndTime, newDuration) = CalculateExtendedSchedule(_exam, minutes, DateTime.Now);
        PreviewText.Text = $"Bağlı tüm öğrencilerin süresine +{minutes} dk eklenecek.\nYeni Bitiş Saati: {newEndTime}  •  Güncel Süre: {newDuration} dk";
    }

    private void ConfirmButton_Click(object sender, RoutedEventArgs e)
    {
        if (!TryGetValidMinutes(out int minutes, out string error))
        {
            ErrorText.Text = error;
            ErrorText.Visibility = Visibility.Visible;
            return;
        }

        AddedMinutes = minutes;
        DialogResult = true;
    }

    private bool TryGetValidMinutes(out int minutes, out string error)
    {
        error = "";
        if (!int.TryParse(MinutesTextBox.Text?.Trim(), out minutes) || minutes < 1 || minutes > 240)
        {
            error = "Lütfen 1 ile 240 arasında tam sayı bir dakika değeri girin.";
            return false;
        }

        return true;
    }

    /// <summary>
    /// Sınavın mevcut tarih/saat bilgisine belirtilen dakika eklenince oluşacak yeni bitiş saati ve süreyi hesaplar.
    /// </summary>
    public static (string NewExamDate, string NewEndTime, int NewDurationMinutes) CalculateExtendedSchedule(
        Exam exam,
        int extraMinutes,
        DateTime now)
    {
        string examDate = string.IsNullOrWhiteSpace(exam.ExamDate)
            ? now.Date.ToString("yyyy-MM-dd")
            : exam.ExamDate;

        if (!exam.IsExpiredAt(now) && TimeSpan.TryParse(exam.EndTime, out var currentEndTs))
        {
            TimeSpan newEndTs = currentEndTs.Add(TimeSpan.FromMinutes(extraMinutes));
            if (newEndTs >= TimeSpan.FromHours(24))
                newEndTs = new TimeSpan(23, 59, 0);

            int newDuration = TimeSpan.TryParse(exam.StartTime, out var startTs) && newEndTs > startTs
                ? Math.Max(1, (int)Math.Round((newEndTs - startTs).TotalMinutes))
                : Math.Max(1, exam.DurationMinutes + extraMinutes);

            return (examDate, newEndTs.ToString(@"hh\:mm"), newDuration);
        }

        // Sınav süresi az önce dolmuşsa veya bitiş saati tanımsızsa şu andan itibaren ek süre ver
        DateTime targetEnd = now.AddMinutes(extraMinutes);
        if (targetEnd.Date > now.Date)
            targetEnd = now.Date.AddHours(23).AddMinutes(59);

        string updatedDate = now.Date.ToString("yyyy-MM-dd");
        string updatedEndTime = targetEnd.ToString("HH:mm");

        int duration = TimeSpan.TryParse(exam.StartTime, out var existingStart) && targetEnd.TimeOfDay > existingStart
            ? Math.Max(1, (int)Math.Round((targetEnd.TimeOfDay - existingStart).TotalMinutes))
            : Math.Max(1, extraMinutes);

        return (updatedDate, updatedEndTime, duration);
    }
}
