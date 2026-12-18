using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ProgLab.ViewModels.Instructor;

namespace ProgLab.Views.Instructor;

public partial class QuestionPickerDialog : Window
{
    public QuestionPickerViewModel ViewModel { get; }

    public QuestionPickerDialog(QuestionPickerViewModel viewModel)
    {
        InitializeComponent();
        ViewModel = viewModel;
        DataContext = viewModel;

        // Ekranın yaklaşık %85'ini kaplayan ferah çalışma alanı
        var workArea = SystemParameters.WorkArea;
        Width = Math.Max(MinWidth, Math.Round(workArea.Width * 0.85));
        Height = Math.Max(MinHeight, Math.Round(workArea.Height * 0.85));

        Loaded += (_, _) => SearchTextBox.Focus();
    }

    private void ConfirmButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            if (ViewModel.IsTypeScoringPopupOpen)
            {
                ViewModel.IsTypeScoringPopupOpen = false;
                return;
            }
            DialogResult = false;
        }
    }

    private void QuestionsListBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Space && Keyboard.FocusedElement is not TextBox && ViewModel.ActiveItem != null)
        {
            ViewModel.ActiveItem.IsSelected = !ViewModel.ActiveItem.IsSelected;
            e.Handled = true;
        }
    }

    /// <summary>
    /// Satır içindeki CheckBox veya Puan kutusuna tıklandığında ilgili satırı aktif hale getirir,
    /// böylece sağdaki canlı önizleme anında o soruyu gösterir.
    /// </summary>
    private void RowControl_ActivateItem(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: PickerQuestionItem item })
        {
            ViewModel.ActiveItem = item;
        }
    }
}
