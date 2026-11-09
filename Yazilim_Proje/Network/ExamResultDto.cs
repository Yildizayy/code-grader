using System;
using System.Collections.Generic;

namespace ProgLab.Network
{
    public class ExamResultDto
    {
        public string StudentId { get; set; } = string.Empty;
        public string StudentName { get; set; } = string.Empty;
        public int ExamId { get; set; }
        public string ExamTitle { get; set; } = string.Empty;
        public int Score { get; set; }
        public DateTime SubmittedAt { get; set; }

        // Soru No (Key) ve Öğrencinin İşaretlediği Şık (Value) detayını taşır
        public Dictionary<int, string> Answers { get; set; } = new Dictionary<int, string>();
    }
}