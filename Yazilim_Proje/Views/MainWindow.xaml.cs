using System;
using System.ComponentModel;
using System.Windows;
using ProgLab.Core;
using ProgLab.ViewModels;

namespace ProgLab.Views;

public partial class MainWindow : Window
{
    private readonly ExamKioskGuard _examKioskGuard;
    private MainViewModel? _boundViewModel;

    public MainWindow()
    {
        InitializeComponent();
        _examKioskGuard = new ExamKioskGuard(this);
        DataContextChanged += OnDataContextChanged;
        Loaded += (_, _) => SyncExamLockState();
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_boundViewModel != null)
            _boundViewModel.PropertyChanged -= OnViewModelPropertyChanged;

        _boundViewModel = e.NewValue as MainViewModel;
        if (_boundViewModel != null)
            _boundViewModel.PropertyChanged += OnViewModelPropertyChanged;

        if (IsLoaded)
            SyncExamLockState();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.IsExamLockActive))
            SyncExamLockState();
    }

    private void SyncExamLockState()
    {
        if (_boundViewModel?.IsExamLockActive == true)
            _examKioskGuard.Enable();
        else
            _examKioskGuard.Disable();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (DataContext is MainViewModel vm && !vm.ConfirmClose())
            e.Cancel = true;
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        if (_boundViewModel != null)
        {
            _boundViewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _boundViewModel = null;
        }
        _examKioskGuard.Dispose();
        base.OnClosed(e);
    }
}
