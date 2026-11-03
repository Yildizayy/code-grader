using System.Collections.ObjectModel;
using System.Windows.Input;
using ProgLab.Core;
using ProgLab.Models;
using ProgLab.Services;

namespace ProgLab.ViewModels.Student;

// KİŞİ 4: Öğrenci ana ekranı. Prototipte sınavlar doğrudan repodan gelir.
// TODO(Kişi 2 + Kişi 4): sınavları INetworkClient.ExamReceived ile ağdan al.
public class StudentHomeViewModel : ObservableObject
{
    private readonly Action<ObservableObject> _navigate;

    public ObservableCollection<Exam> Exams { get; } = new();
    public ICommand StartCommand { get; }

    public StudentHomeViewModel(Action<ObservableObject> navigate)
    {
        _navigate = navigate;
        foreach (var e in AppServices.Exams.GetAll()) Exams.Add(e);
        // CANLI AĞ DİNLEYİCİSİ: Eğitmen sınav dağıttığı an öğrencinin ekranına anında düşer
        AppServices.Client.ExamReceived += exam =>
       {
            System.Windows.Application.Current.Dispatcher.Invoke(() =>
            {
                if (!Exams.Any(x => x.Id == exam.Id))
                {
                     Exams.Add(exam);
                }
            });
        };
        StartCommand = new RelayCommand(p =>
        {
            if (p is Exam exam) _navigate(new ExamViewModel(exam, () => _navigate(new StudentHomeViewModel(_navigate))));
        });
    }
}
