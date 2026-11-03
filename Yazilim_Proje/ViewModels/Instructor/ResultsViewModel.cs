using System.Collections.ObjectModel;
using System.Windows.Input;
using ProgLab.Core;
using ProgLab.Models;
using ProgLab.Services;

namespace ProgLab.ViewModels.Instructor;

// KİŞİ 3: Sonuç listesi. TODO(Kişi 3): sınıf ortalaması, grafikler, karmaşıklık karşılaştırması (final).
public class ResultsViewModel : ObservableObject
{
    public ObservableCollection<Submission> Submissions { get; } = new();
    private Submission? _selectedSubmission;
    /// <summary>
    /// Hocanın tablodan tıkladığı öğrenciyi ve onun detaylı cevaplarını tutar.
    /// </summary>
    public Submission? SelectedSubmission
    {
        get => _selectedSubmission;
        set => Set(ref _selectedSubmission, value);
    }
    
    public ICommand RefreshCommand { get; }

    public ResultsViewModel()
    {
        RefreshCommand = new RelayCommand(Reload);
        Reload();
    }

    private void Reload()
    {
        Submissions.Clear();
        foreach (var s in AppServices.Submissions.GetAll()) Submissions.Add(s);
    }
}
