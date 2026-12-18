using System.Data;
using System.Globalization;
using ProgLab.Core;
using ProgLab.Data;

namespace ProgLab.ViewModels.Instructor;

public sealed record ColumnChoice(string Name, string Label)
{
    public const string AllColumns = "*";
}

/// <summary>
/// Veritabanı ekranındaki tek bir süzme koşulu: "Sütun · İşlem · Değer". Sayılar sayı olarak, tarihler
/// tarih olarak karşılaştırılır (ör. Gönderim Tarihi ≥ 18.12.2026, Toplam Puan ≥ 50).
/// </summary>
public sealed class TableFilterCondition : ObservableObject
{
    public const string Contains = "İçerir";
    public const string NotContains = "İçermez";
    public const string EqualsOp = "Eşittir";
    public const string NotEquals = "Eşit değil";
    public const string StartsWith = "İle başlar";
    public const string GreaterOrEqual = "≥ Büyük / sonra";
    public const string LessOrEqual = "≤ Küçük / önce";
    public const string IsEmpty = "Boş";
    public const string IsNotEmpty = "Dolu";

    public static readonly string[] Operators =
        { Contains, NotContains, EqualsOp, NotEquals, StartsWith, GreaterOrEqual, LessOrEqual, IsEmpty, IsNotEmpty };

    private static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");
    private readonly Action _changed;

    public TableFilterCondition(Action changed) => _changed = changed;

    private ColumnChoice? _column;
    public ColumnChoice? Column { get => _column; set { if (Set(ref _column, value)) _changed(); } }

    private string _operator = Contains;
    public string Operator
    {
        get => _operator;
        set
        {
            if (Set(ref _operator, value))
            {
                OnPropertyChanged(nameof(NeedsValue));
                _changed();
            }
        }
    }

    private string _value = "";
    public string Value { get => _value; set { if (Set(ref _value, value)) _changed(); } }

    public bool NeedsValue => Operator is not (IsEmpty or IsNotEmpty);

    /// <summary>Koşul doldurulmamışsa (değer gerekip boşsa) süzme yapılmaz.</summary>
    public bool IsActive => Column != null && (!NeedsValue || !string.IsNullOrWhiteSpace(Value));

    public void Reset()
    {
        _operator = Contains;
        _value = "";
        OnPropertyChanged(nameof(Operator));
        OnPropertyChanged(nameof(Value));
        OnPropertyChanged(nameof(NeedsValue));
    }

    public bool Matches(DataRow row)
    {
        if (Column == null) return true;
        if (Column.Name == ColumnChoice.AllColumns)
        {
            bool negative = Operator is NotContains or NotEquals or IsEmpty;
            var cells = row.Table.Columns.Cast<DataColumn>().Select(c => row[c]?.ToString() ?? "");
            return negative ? cells.All(Test) : cells.Any(Test);
        }
        return row.Table.Columns.Contains(Column.Name) && Test(row[Column.Name]?.ToString() ?? "");
    }

    private bool Test(string cell)
    {
        string v = Value.Trim();
        switch (Operator)
        {
            case IsEmpty: return string.IsNullOrWhiteSpace(cell);
            case IsNotEmpty: return !string.IsNullOrWhiteSpace(cell);
            case Contains: return cell.Contains(v, StringComparison.CurrentCultureIgnoreCase);
            case NotContains: return !cell.Contains(v, StringComparison.CurrentCultureIgnoreCase);
            case StartsWith: return cell.StartsWith(v, StringComparison.CurrentCultureIgnoreCase);
            case EqualsOp: return Compare(cell, v) == 0;
            case NotEquals: return Compare(cell, v) != 0;
            case GreaterOrEqual: return !string.IsNullOrWhiteSpace(cell) && Compare(cell, v) >= 0;
            case LessOrEqual: return !string.IsNullOrWhiteSpace(cell) && Compare(cell, v) <= 0;
            default: return true;
        }
    }

    /// <summary>Önce sayı, sonra tarih olarak karşılaştırır; ikisi de değilse metin.</summary>
    private static int Compare(string cell, string value)
    {
        if (TryNumber(cell, out double a) && TryNumber(value, out double b))
            return a.CompareTo(b);

        if (TryDate(cell, out var da) && TryDate(value, out var db))
        {
            // Yalnızca tarih yazıldıysa (saat yok) günün tamamı eşit sayılır
            bool dayOnly = db.TimeOfDay == TimeSpan.Zero && !value.Contains(':');
            return dayOnly ? da.Date.CompareTo(db.Date) : da.CompareTo(db);
        }

        return string.Compare(cell.Trim(), value, Tr, CompareOptions.IgnoreCase);
    }

    private static bool TryNumber(string s, out double d)
        => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out d) ||
           double.TryParse(s, NumberStyles.Float, Tr, out d);

    private static bool TryDate(string s, out DateTime d)
        => DateTime.TryParse(s, Tr, DateTimeStyles.None, out d) ||
           DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out d);
}
