using ProgLab.Models;

namespace ProgLab.ViewModels.Instructor;

/// <summary>Sınavlar ekranındaki katılım listesinin bir satırı.</summary>
public class AttendanceRow
{
    public AttendanceRow(ExamAttendance source, bool examEnded)
    {
        Source = source;
        StatusText = source.StatusText(examEnded);
        (StatusBackground, StatusForeground) = source.HasSubmitted ? ("#DCFCE7", "#15803D")
            : source.Status == ExamAttendance.Late || source.NotSubmitted(examEnded) ? ("#FEE2E2", "#B91C1C")
            : source.Status == ExamAttendance.Disconnected ? ("#FEF3C7", "#B45309")
            : ("#EFF6FF", "#1D4ED8");
    }

    public ExamAttendance Source { get; }
    public string DisplayName => string.IsNullOrWhiteSpace(Source.FullName) ? Source.Username : Source.FullName;
    public string DisplayNumber => string.IsNullOrWhiteSpace(Source.StudentNumber) ? "-" : Source.StudentNumber;
    public string StatusText { get; }
    public string StatusBackground { get; }
    public string StatusForeground { get; }

    public string TimeText => Source.SubmittedAt is { } t
        ? $"🕒 Bağlandı {Source.FirstSeenAt:HH:mm} · Teslim {t:HH:mm:ss}"
        : $"🕒 Bağlandı {Source.FirstSeenAt:HH:mm} · Son görülme {Source.LastSeenAt:HH:mm:ss}" +
          (Source.DisconnectCount > 0 ? $" · {Source.DisconnectCount} kez koptu" : "");
}
