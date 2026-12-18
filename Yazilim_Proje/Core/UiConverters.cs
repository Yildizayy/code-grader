using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using ProgLab.Models;
using ProgLab.ViewModels.Instructor;
using ProgLab.ViewModels.Student;

namespace ProgLab.Core;

/// <summary>true → Collapsed, false → Visible (BooleanToVisibilityConverter'ın tersi).</summary>
public sealed class InverseBoolToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is true ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => value is Visibility.Collapsed;
}

public sealed class InitialsConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not string fullName || string.IsNullOrWhiteSpace(fullName))
            return "?";

        var parts = fullName.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 1)
            return char.ToUpper(parts[0][0], new CultureInfo("tr-TR")).ToString();

        char first = char.ToUpper(parts[0][0], new CultureInfo("tr-TR"));
        char last = char.ToUpper(parts[^1][0], new CultureInfo("tr-TR"));
        return $"{first}{last}";
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => Binding.DoNothing;
}

public sealed class RoleDisplayConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is UserRole role)
            return UserRoleToTurkishConverter.ToTurkish(role);
        return "";
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => Binding.DoNothing;
}

public sealed class UserRoleToTurkishConverter : IValueConverter
{
    public static string ToTurkish(UserRole role) => role switch
    {
        UserRole.Instructor => "Eğitmen",
        UserRole.Student => "Öğrenci",
        _ => role.ToString()
    };

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is UserRole role ? ToTurkish(role) : "";

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => Binding.DoNothing;
}

public sealed class QuestionTypeToTurkishConverter : IValueConverter
{
    public static string ToTurkish(QuestionType type) => type switch
    {
        QuestionType.MultipleChoice => "Çoktan Seçmeli",
        QuestionType.Classic => "Klasik",
        QuestionType.Coding => "Kodlama",
        _ => type.ToString()
    };

    public static QuestionType? FromTurkishFilter(string? label) => label?.Trim() switch
    {
        "Kodlama" => QuestionType.Coding,
        "Klasik" => QuestionType.Classic,
        "Çoktan Seçmeli" => QuestionType.MultipleChoice,
        _ => null
    };

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is QuestionType type ? ToTurkish(type) : "";

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => Binding.DoNothing;
}

public sealed class IsActiveNavConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        if (values.Length < 2 || values[0] is not string title || values[1] == null || values[1] == DependencyProperty.UnsetValue)
            return false;

        return values[1] switch
        {
            QuestionBankViewModel => title == "Soru Bankası",
            ExamManagerViewModel => title == "Sınavlar",
            ResultsViewModel => title == "Sonuçlar",
            ReportsViewModel => title == "Raporlar",
            CodeComparisonViewModel => title == "Kod Karşılaştırma",
            LogsViewModel => title == "Sistem Logları",
            DatabaseViewerViewModel => title == "Veritabanı",
            AdminQuestionsViewModel => title == "Soru Yönetimi",
            StudentHomeViewModel => title == "Sınavlarım",
            ExamViewModel => title == "Sınavlarım",
            _ => false
        };
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
        => Array.Empty<object>();
}

public sealed class NavIconGeometryConverter : IValueConverter
{
    // Sol menü başlıklarına karşılık gelen SVG path verileri
    private static readonly Geometry QuestionBankIcon = Geometry.Parse("M4,6H2V20A2,2 0 0,0 4,22H18V20H4V6M20,2H8A2,2 0 0,0 6,4V16A2,2 0 0,0 8,18H20A2,2 0 0,0 22,16V4A2,2 0 0,0 20,2M20,16H8V4H20V16M10,9H18V11H10V9M10,12H15V14H10V12M10,6H18V8H10V6Z");
    private static readonly Geometry ExamIcon = Geometry.Parse("M19,3H14.82C14.4,1.84 13.3,1 12,1C10.7,1 9.6,1.84 9.18,3H5A2,2 0 0,0 3,5V19A2,2 0 0,0 5,21H19A2,2 0 0,0 21,19V5A2,2 0 0,0 19,3M12,3A1,1 0 0,1 13,4A1,1 0 0,1 12,5A1,1 0 0,1 11,4A1,1 0 0,1 12,3M7,7H17V5H19V19H5V5H7V7M7,11H17V13H7V11M7,15H14V17H7V15Z");
    private static readonly Geometry ResultsIcon = Geometry.Parse("M19,3H5C3.9,3 3,3.9 3,5V19C3,20.1 3.9,21 5,21H19C20.1,21 21,20.1 21,19V5C21,3.9 20.1,3 19,3M9,17H7V10H9V17M13,17H11V7H13V17M17,17H15V13H17V17Z");
    private static readonly Geometry ReportsIcon = Geometry.Parse("M3,3H5V19H21V21H3V3M8,12H11V17H8V12M13,8H16V17H13V8M18,5H21V17H18V5Z");
    private static readonly Geometry CompareIcon = Geometry.Parse("M3,4H10V20H3V4M5,6V18H8V6H5M14,4H21V20H14V4M16,6V18H19V6H16Z");
    private static readonly Geometry LogsIcon = Geometry.Parse("M14,2H6A2,2 0 0,0 4,4V20A2,2 0 0,0 6,22H18A2,2 0 0,0 20,20V8L14,2M18,20H6V4H13V9H18V20M8,12H16V14H8V12M8,16H13V18H8V16Z");
    private static readonly Geometry DatabaseIcon = Geometry.Parse("M12,3C7.58,3 4,4.79 4,7C4,9.21 7.58,11 12,11C16.42,11 20,9.21 20,7C20,4.79 16.42,3 12,3M4,9V12C4,14.21 7.58,16 12,16C16.42,16 20,14.21 20,12V9C20,11.21 16.42,13 12,13C7.58,13 4,11.21 4,9M4,14V17C4,19.21 7.58,21 12,21C16.42,21 20,19.21 20,17V14C20,16.21 16.42,18 12,18C7.58,18 4,16.21 4,14Z");
    private static readonly Geometry StudentExamsIcon = Geometry.Parse("M12,3L1,9L12,15L21,10.09V17H23V9M5,13.18V17.18L12,21L19,17.18V13.18L12,17L5,13.18Z");

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        return (value as string) switch
        {
            "Soru Bankası" => QuestionBankIcon,
            "Sınavlar" => ExamIcon,
            "Sonuçlar" => ResultsIcon,
            "Raporlar" => ReportsIcon,
            "Kod Karşılaştırma" => CompareIcon,
            "Sistem Logları" => LogsIcon,
            "Veritabanı" => DatabaseIcon,
            "Soru Yönetimi" => QuestionBankIcon,
            "Sınavlarım" => StudentExamsIcon,
            _ => ExamIcon
        };
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => Binding.DoNothing;
}
