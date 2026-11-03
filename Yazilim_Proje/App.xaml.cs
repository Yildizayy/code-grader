using System.Collections.Generic;
using System.Linq;
using System.Windows;
using ProgLab.Core;
using ProgLab.Models;
using ProgLab.Services;
using ProgLab.ViewModels.Student;
using ProgLab.Views.Student;

namespace ProgLab;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // 1. Sahte Kullanıcı
        AppServices.CurrentUser = new User
        {
            Id = 1,
            Username = "210202001",
            FullName = "Firdevs Eren",
            Role = UserRole.Student
        };

        // 2. Sahte Sorular (2 Test, 1 Klasik, 1 Kodlama)

        // Soru 1: Test (MultipleChoice)
        var q1 = new Question
        {
            Id = 1,
            Type = QuestionType.MultipleChoice,
            Text = "C dilinde dinamik bellek ayırmak için hangi fonksiyon kullanılır?",
            Options = new List<string> { "A) printf()", "B) malloc()", "C) scanf()", "D) free()" }
        };

        // Soru 2: Klasik (Classic)
        var q2 = new Question
        {
            Id = 2,
            Type = QuestionType.Classic,
            Text = "Pointer (işaretçi) nedir? Kısaca açıklayınız ve bir değişkenin adresinin C dilinde nasıl alınacağını belirtiniz."
        };

        // Soru 3: Test (MultipleChoice)
        var q3 = new Question
        {
            Id = 3,
            Type = QuestionType.MultipleChoice,
            Text = "Aşağıdaki veri tiplerinden hangisi tam sayı değerleri tutmak için kullanılır?",
            Options = new List<string> { "A) float", "B) char", "C) int", "D) double" }
        };

        // Soru 4: Kodlama (Coding)
        var q4 = new Question
        {
            Id = 4,
            Type = QuestionType.Coding,
            Text = "Kullanıcıdan iki tam sayı alıp toplamını ekrana yazdıran C programını yazınız."
        };

        // Tekrar eklemeyi önlemek için LINQ ile kontrol ediyoruz
        var existingQuestions = AppServices.Questions.GetAll();
        if (!existingQuestions.Any(q => q.Id == 1)) AppServices.Questions.Add(q1);
        if (!existingQuestions.Any(q => q.Id == 2)) AppServices.Questions.Add(q2);
        if (!existingQuestions.Any(q => q.Id == 3)) AppServices.Questions.Add(q3);
        if (!existingQuestions.Any(q => q.Id == 4)) AppServices.Questions.Add(q4);

        // 3. Sahte Sınav (4 Soru Dahil Edildi)
        var mockExam = new Exam
        {
            Id = 101,
            Title = "C Programlama Vize Sınavı",
            DurationMinutes = 30,
            QuestionIds = new List<int> { 1, 2, 3, 4 }
        };

        if (!AppServices.Exams.GetAll().Any(e => e.Id == 101))
        {
            AppServices.Exams.Add(mockExam);
        }

        // 4. Ekran Navigasyonu ve Ana Pencere
        Window? mainWindow = null;

        void NavigateTo(ObservableObject viewModel)
        {
            if (viewModel is StudentHomeViewModel homeVM)
            {
                mainWindow!.Content = new StudentHomeView { DataContext = homeVM };
            }
            else if (viewModel is ExamViewModel examVM)
            {
                mainWindow!.Content = new ExamView { DataContext = examVM };
            }
        }

        mainWindow = new Window
        {
            Title = "ProgLab - Öğrenci Sınav Modülü",
            Width = 1000,
            Height = 700,
            WindowStartupLocation = WindowStartupLocation.CenterScreen
        };

        NavigateTo(new StudentHomeViewModel(NavigateTo));
        mainWindow.Show();
    }
}