using System.Windows;

namespace ProgLab.Views.Instructor;

public partial class UnitTestResultsWindow : Window
{
    public UnitTestResultsWindow(int passed, int total, IEnumerable<string> results)
    {
        InitializeComponent();
        TxtSummary.Text = $"{passed} / {total} Başarılı";
        ItemsTestList.ItemsSource = results;
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
