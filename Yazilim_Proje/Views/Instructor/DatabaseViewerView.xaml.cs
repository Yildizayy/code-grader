using System.Windows.Controls;
using ProgLab.Data;

namespace ProgLab.Views.Instructor;

public partial class DatabaseViewerView : UserControl
{
    public DatabaseViewerView()
    {
        InitializeComponent();
    }

    private void DataGrid_AutoGeneratingColumn(object? sender, DataGridAutoGeneratingColumnEventArgs e)
    {
        e.Column.Header = SqliteDatabaseBrowserService.GetTurkishColumnHeader(e.PropertyName);
    }
}
