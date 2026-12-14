"""
LabRat — Rapor ve Kod Karşılaştırma ekranlarını tanıtmak için ÖRNEK öğrenci sonuçları.

Kullanım (LabRat kapalıyken):
    python tools/ornek_veri.py ekle     -> önce yedek alır, sonra örnek veriyi ekler
    python tools/ornek_veri.py kaldir   -> yalnızca örnek kayıtları siler

Örnek kayıtlar işaretlidir: kullanıcı adları "ornek_" ile başlar, sınav adları "(Örnek)" ile biter,
örnek kodlama sorusu metni ORNEK_SORU_METNI'dir. Kaldırma yalnızca bunlara dokunur.
"""
import datetime
import os
import sqlite3
import sys

DB = os.path.join(os.environ["LOCALAPPDATA"], "ProgLab", "proglab.db")
ORNEK_SORU_METNI = "n elemanlı bir dizideki en büyük elemanı bulan C programını yazın."

# ---------------- Örnek C kodları (öğrenci cevapları) ----------------
KOD = {
    "toplam_dogrusal": """#include <stdio.h>
int main() {
    int n, x;
    long toplam = 0;
    scanf("%d", &n);
    for (int i = 0; i < n; i++) {
        scanf("%d", &x);
        toplam += x;
    }
    printf("%ld", toplam);
    return 0;
}""",
    "toplam_dizi": """#include <stdio.h>
int main() {
    int n, a[10000];
    long toplam = 0;
    scanf("%d", &n);
    for (int i = 0; i < n; i++) scanf("%d", &a[i]);
    for (int i = 0; i < n; i++) toplam += a[i];
    printf("%ld", toplam);
    return 0;
}""",
    "toplam_ic_ice": """#include <stdio.h>
int main() {
    int n, a[10000];
    long toplam = 0;
    scanf("%d", &n);
    for (int i = 0; i < n; i++) scanf("%d", &a[i]);
    for (int i = 0; i < n; i++)
        for (int j = 0; j < n; j++)
            if (i == j) toplam += a[j];
    printf("%ld", toplam);
    return 0;
}""",
    "toplam_hatali": """#include <stdio.h>
int main() {
    int n, x, toplam = 0
    scanf("%d", &n);
    for (int i = 0; i < n; i++) { scanf("%d", &x); toplam += x; }
    printf("%d", toplam);
    return 0;
}""",
    "max_dogrusal": """#include <stdio.h>
int main() {
    int n, x, enBuyuk;
    scanf("%d %d", &n, &enBuyuk);
    for (int i = 1; i < n; i++) {
        scanf("%d", &x);
        if (x > enBuyuk) enBuyuk = x;
    }
    printf("%d", enBuyuk);
    return 0;
}""",
    "max_dizi": """#include <stdio.h>
int main() {
    int n, a[10000];
    scanf("%d", &n);
    for (int i = 0; i < n; i++) scanf("%d", &a[i]);
    int enBuyuk = a[0];
    for (int i = 1; i < n; i++)
        if (a[i] > enBuyuk) enBuyuk = a[i];
    printf("%d", enBuyuk);
    return 0;
}""",
    "max_kabarcik": """#include <stdio.h>
int main() {
    int n, a[10000];
    scanf("%d", &n);
    for (int i = 0; i < n; i++) scanf("%d", &a[i]);
    /* Kabarcık sıralaması: O(n^2) */
    for (int i = 0; i < n - 1; i++)
        for (int j = 0; j < n - 1 - i; j++)
            if (a[j] > a[j + 1]) { int t = a[j]; a[j] = a[j + 1]; a[j + 1] = t; }
    printf("%d", a[n - 1]);
    return 0;
}""",
    "max_qsort": """#include <stdio.h>
#include <stdlib.h>
int karsilastir(const void *x, const void *y) { return *(int *)x - *(int *)y; }
int main() {
    int n, a[10000];
    scanf("%d", &n);
    for (int i = 0; i < n; i++) scanf("%d", &a[i]);
    qsort(a, n, sizeof(int), karsilastir);
    printf("%d", a[n - 1]);
    return 0;
}""",
    "max_sifirdan": """#include <stdio.h>
int main() {
    int n, x, enBuyuk = 0;   /* Negatif sayılarda yanlış sonuç verir */
    scanf("%d", &n);
    for (int i = 0; i < n; i++) {
        scanf("%d", &x);
        if (x > enBuyuk) enBuyuk = x;
    }
    printf("%d", enBuyuk);
    return 0;
}""",
    "max_hatali": """#include <stdio.h>
int main() {
    int n, x, enBuyuk;
    scanf("%d %d", &n, &enBuyuk);
    for (int i = 1; i < n; i++) {
        scanf("%d", &x);
        if (x > enBuyuk) enBuyuk = x
    }
    printf("%d", enBuyuk);
    return 0;
}""",
}

# Kod -> (derlendi, geçen test oranı fonksiyonu, zaman, yer, derleyici çıktısı)
# geçen test sayısı soru başına toplam test sayısına göre hesaplanır.
SONUC = {
    "toplam_dogrusal": (1, "hepsi", "O(n)", "O(1)", ""),
    "toplam_dizi":     (1, "hepsi", "O(n)", "O(n)", ""),
    "toplam_ic_ice":   (1, "hepsi", "O(n^2)", "O(n)", ""),
    "toplam_hatali":   (0, "yok", "?", "?", "main.c:3:28: error: expected ',' or ';' before 'scanf'"),
    "max_dogrusal":    (1, "hepsi", "O(n)", "O(1)", ""),
    "max_dizi":        (1, "hepsi", "O(n)", "O(n)", ""),
    "max_kabarcik":    (1, "hepsi", "O(n^2)", "O(n)", ""),
    "max_qsort":       (1, "hepsi", "O(n log n)", "O(n)", ""),
    "max_sifirdan":    (1, "negatifsiz", "O(n)", "O(1)", ""),
    "max_hatali":      (0, "yok", "?", "?", "main.c:7:41: error: expected ';' before '}' token"),
}

# (ad soyad, öğrenci no, mc1 doğru, mc2 doğru, klasik, toplam kodu, max kodu)
OGRENCILER = [
    ("Ayşe Yılmaz",   "2026101", True,  True,  "anahtar", "toplam_dogrusal", "max_dogrusal"),
    ("Mehmet Kaya",   "2026102", True,  False, "anahtar", "toplam_dogrusal", "max_kabarcik"),
    ("Zeynep Demir",  "2026103", True,  True,  "yanlis",  "toplam_dizi",     "max_dogrusal"),
    ("Can Öztürk",    "2026104", False, True,  "bos",     "toplam_hatali",   "max_hatali"),
    ("Elif Şahin",    "2026105", True,  True,  "anahtar", "toplam_dogrusal", "max_qsort"),
    ("Burak Arslan",  "2026106", False, False, "yanlis",  None,              "max_sifirdan"),
    ("Selin Koç",     "2026107", True,  False, "anahtar", "toplam_dogrusal", None),
    ("Emre Aydın",    "2026108", True,  True,  "anahtar", "toplam_ic_ice",   "max_dizi"),
    ("Deniz Çelik",   "2026109", False, True,  "anahtar", "toplam_dogrusal", "max_sifirdan"),
    ("Ece Aksoy",     "2026110", True,  True,  "anahtar", "toplam_dizi",     "max_qsort"),
    ("Kaan Yıldız",   "2026111", False, False, "bos",     None,              None),
    ("Merve Kurt",    "2026112", True,  True,  "anahtar", "toplam_dogrusal", "max_dizi"),
]

# Kısa quiz (kodlama yok): (öğrenci indeksi, mc1, mc2, klasik)
QUIZ = [(0, True, True, "anahtar"), (1, True, True, "yanlis"), (2, False, True, "anahtar"), (3, False, False, "bos"),
        (4, True, True, "anahtar"), (5, True, False, "yanlis"), (6, True, True, "anahtar"), (7, False, True, "anahtar"),
        (8, True, False, "bos"), (9, True, True, "anahtar")]

AGIRLIK = (0.60, 0.25, 0.15)  # test / zaman / yer


def kaldir(c):
    with c:
        c.execute("DELETE FROM Exams WHERE Title LIKE '%(Örnek)'")           # gönderim, cevap, kod sonuçları zincirleme silinir
        c.execute("DELETE FROM Questions WHERE Text = ? AND Id NOT IN (SELECT QuestionId FROM ExamQuestions) "
                  "AND Id NOT IN (SELECT QuestionId FROM Answers)", (ORNEK_SORU_METNI,))
        c.execute("DELETE FROM Users WHERE Username LIKE 'ornek\\_%' ESCAPE '\\' "
                  "AND Id NOT IN (SELECT StudentId FROM Submissions)")
    print("Örnek veriler kaldırıldı.")


def ekle(c):
    if c.execute("SELECT count(*) FROM Exams WHERE Title LIKE '%(Örnek)'").fetchone()[0]:
        raise SystemExit("Örnek veriler zaten ekli. Önce 'kaldir' çalıştırın.")

    # Sorular ve sınavlar eğitmene özeldir: örnekler "hoca" hesabına eklenir
    r = c.execute("SELECT Id FROM Users WHERE Username='hoca' AND Role=0").fetchone()
    if not r:
        raise SystemExit("'hoca' eğitmen hesabı bulunamadı.")
    sahip = r[0]

    # Var olan demo soruları
    def soru_id(tur, metin_parca):
        r = c.execute("SELECT Id FROM Questions WHERE Type=? AND Text LIKE ?", (tur, f"%{metin_parca}%")).fetchone()
        if not r:
            raise SystemExit(f"Demo soru bulunamadı: {metin_parca}")
        return r[0]

    q_mc1 = soru_id(0, "int türü")
    q_mc2 = soru_id(0, "binary search")
    q_kl = soru_id(1, "Yığın")
    q_top = soru_id(2, "toplamını")

    def secenekler(qid):
        rows = c.execute("SELECT Id, IsCorrect FROM QuestionOptions WHERE QuestionId=? ORDER BY Id", (qid,)).fetchall()
        dogru = next(i for i, r in enumerate(rows) if r[1] == 1)
        return [r[0] for r in rows], dogru

    mc1_ids, mc1_dogru = secenekler(q_mc1)
    mc2_ids, mc2_dogru = secenekler(q_mc2)
    klasik_anahtar = c.execute("SELECT AnswerKey FROM Questions WHERE Id=?", (q_kl,)).fetchone()[0]
    klasik = {"anahtar": klasik_anahtar, "yanlis": "Bilmiyorum.", "bos": ""}

    with c:
        # Toplam sorusunun beklenen karmaşıklığı ve testleri yoksa tamamla
        c.execute("UPDATE Questions SET ExpectedTime = CASE WHEN ExpectedTime = '' THEN 'O(n)' ELSE ExpectedTime END, "
                  "ExpectedSpace = CASE WHEN ExpectedSpace = '' THEN 'O(1)' ELSE ExpectedSpace END WHERE Id=?", (q_top,))
        if c.execute("SELECT count(*) FROM TestCases WHERE QuestionId=?", (q_top,)).fetchone()[0] == 0:
            c.execute("INSERT INTO TestCases (QuestionId, Input, ExpectedOutput) VALUES (?, '3\n1 2 3', '6')", (q_top,))
        exp = {q_top: c.execute("SELECT ExpectedTime, ExpectedSpace FROM Questions WHERE Id=?", (q_top,)).fetchone()}

        # Örnek kodlama sorusu
        q_max = c.execute(
            "INSERT INTO Questions (Type, Category, Text, AnswerKey, ExpectedTime, ExpectedSpace, CreatedBy) VALUES (2, 'Diziler', ?, ?, 'O(n)', 'O(1)', ?)",
            (ORNEK_SORU_METNI, KOD["max_dogrusal"], sahip)).lastrowid
        for girdi, cikti in [("5\n3 9 1 7 4", "9"), ("3\n-2 -8 -1", "-1"), ("1\n42", "42")]:
            c.execute("INSERT INTO TestCases (QuestionId, Input, ExpectedOutput) VALUES (?,?,?)", (q_max, girdi, cikti))
        exp[q_max] = ("O(n)", "O(1)")
        test_sayisi = {q: c.execute("SELECT count(*) FROM TestCases WHERE QuestionId=?", (q,)).fetchone()[0] for q in (q_top, q_max)}

        # Öğrenciler (örnek hesaplar giriş yapamaz; yalnızca raporlarda görünür)
        uid = []
        for ad, no, *_ in OGRENCILER:
            uid.append(c.execute(
                "INSERT INTO Users (Username, PasswordHash, Salt, FullName, Role, ClassName, Email) VALUES (?, '', '', ?, 1, ?, ?)",
                (f"ornek_{no}", ad, no, f"{no}@ornek.edu.tr")).lastrowid)

        def sinav(baslik, sure, bas, bit, sorular):
            eid = c.execute(
                "INSERT INTO Exams (Title, DurationMinutes, StartTime, EndTime, IsPublished, IsStarted, IsInstructorStarted, "
                "WeightTests, WeightTime, WeightSpace, CreatedBy) VALUES (?,?,?,?,1,0,1,?,?,?,?)",
                (baslik, sure, bas, bit, *AGIRLIK, sahip)).lastrowid
            for i, q in enumerate(sorular):
                c.execute("INSERT INTO ExamQuestions (ExamId, QuestionId, OrderNo, Points) VALUES (?,?,?,10)", (eid, q, i))
            return eid

        def gonderim(eid, ogr, zaman, cevaplar, soru_sayisi):
            puan = 0.0
            sid = c.execute("INSERT INTO Submissions (ExamId, StudentId, SubmittedAt, TotalScore) VALUES (?,?,?,0)",
                            (eid, ogr, zaman.isoformat())).lastrowid
            for qid, tur, deger in cevaplar:
                if tur == "mc":
                    ids, dogru, ok = deger
                    secilen = ids[dogru] if ok else ids[(dogru + 1) % len(ids)]
                    c.execute("INSERT INTO Answers (SubmissionId, QuestionId, SelectedOptionId) VALUES (?,?,?)", (sid, qid, secilen))
                    puan += 1 if ok else 0
                elif tur == "klasik":
                    c.execute("INSERT INTO Answers (SubmissionId, QuestionId, TextAnswer) VALUES (?,?,?)", (sid, qid, klasik[deger]))
                    puan += 1 if deger == "anahtar" else 0
                else:  # kod
                    if deger is None:
                        c.execute("INSERT INTO Answers (SubmissionId, QuestionId) VALUES (?,?)", (sid, qid))
                        continue
                    aid = c.execute("INSERT INTO Answers (SubmissionId, QuestionId, Code) VALUES (?,?,?)",
                                    (sid, qid, KOD[deger])).lastrowid
                    derlendi, gecen, zm, yr, cikti = SONUC[deger]
                    toplam = test_sayisi[qid]
                    gecen_n = {"hepsi": toplam, "yok": 0, "negatifsiz": max(0, toplam - 1)}[gecen]
                    c.execute("INSERT INTO CodeResults (AnswerId, Compiled, PassedTests, TotalTests, TimeComplexity, SpaceComplexity, CompilerOutput) "
                              "VALUES (?,?,?,?,?,?,?)", (aid, derlendi, gecen_n, toplam, zm, yr, cikti or "Derleme başarılı."))
                    if derlendi:
                        et, es = exp[qid]
                        puan += AGIRLIK[0] * gecen_n / toplam + (AGIRLIK[1] if zm == et else 0) + (AGIRLIK[2] if yr == es else 0)
            c.execute("UPDATE Submissions SET TotalScore=? WHERE Id=?", (round(puan / soru_sayisi * 100, 1), sid))

        # 1) Kodlamalı final denemesi
        sorular = [q_mc1, q_mc2, q_kl, q_top, q_max]
        e1 = sinav("Final Deneme Sınavı (Örnek)", 40, "10:00", "10:40", sorular)
        t0 = datetime.datetime(2026, 12, 10, 10, 18)
        for i, (ad, no, m1, m2, kl, kt, km) in enumerate(OGRENCILER):
            gonderim(e1, uid[i], t0 + datetime.timedelta(minutes=i * 2, seconds=7 * i), [
                (q_mc1, "mc", (mc1_ids, mc1_dogru, m1)),
                (q_mc2, "mc", (mc2_ids, mc2_dogru, m2)),
                (q_kl, "klasik", kl),
                (q_top, "kod", kt),
                (q_max, "kod", km),
            ], len(sorular))

        # 2) Kodlama içermeyen kısa quiz
        sorular2 = [q_mc1, q_mc2, q_kl]
        e2 = sinav("Kısa Quiz (Örnek)", 15, "14:00", "14:15", sorular2)
        t1 = datetime.datetime(2026, 12, 3, 14, 6)
        for k, (i, m1, m2, kl) in enumerate(QUIZ):
            gonderim(e2, uid[i], t1 + datetime.timedelta(minutes=k, seconds=11 * k), [
                (q_mc1, "mc", (mc1_ids, mc1_dogru, m1)),
                (q_mc2, "mc", (mc2_ids, mc2_dogru, m2)),
                (q_kl, "klasik", kl),
            ], len(sorular2))

    print(f"Örnek veriler eklendi: {len(OGRENCILER)} öğrenci, 2 sınav (#{e1}, #{e2}), {len(OGRENCILER) + len(QUIZ)} gönderim.")


if __name__ == "__main__":
    if len(sys.argv) != 2 or sys.argv[1] not in ("ekle", "kaldir"):
        raise SystemExit(__doc__)
    if not os.path.exists(DB):
        raise SystemExit(f"Veritabanı bulunamadı: {DB}\nLabRat'ı bir kez açıp kapatın.")
    con = sqlite3.connect(DB)
    con.execute("PRAGMA foreign_keys = ON")
    if sys.argv[1] == "ekle":
        yedek = os.path.join(os.path.dirname(DB), f"proglab_yedek_{datetime.datetime.now():%Y%m%d_%H%M%S}.db")
        dst = sqlite3.connect(yedek)
        con.backup(dst)
        dst.close()
        print("Yedek alındı:", yedek)
        ekle(con)
    else:
        kaldir(con)
    con.execute("PRAGMA wal_checkpoint(TRUNCATE)")
    con.close()
