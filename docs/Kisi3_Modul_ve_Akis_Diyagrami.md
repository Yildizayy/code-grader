# Kişi 3 Modül Dokümantasyonu, Akış Diyagramları ve Sunum Notları

Bu belge **Kişi 3 (Eğitmen Arayüzü, Soru Bankası, Sınav Yönetimi, Otomatik Puanlama ve Sonuç Raporlama)** modülünün mimarisini, algoritmalarını, akış diyagramlarını ve sunumda anlatılacak temel noktaları içerir.

---

## 1. Modül Sorumlulukları ve Dosya Yapısı

| Alt Modül | İlgili Dosyalar | Görev Özeti |
|---|---|---|
| **Soru Bankası Yönetimi** | `Views/Instructor/QuestionBankView.xaml`<br>`ViewModels/Instructor/QuestionBankViewModel.cs` | Çoktan seçmeli, klasik ve kodlama sorusu ekleme, düzenleme, onaylı silme, kategori filtreleme ve canlı metin arama. |
| **Sınav Oluşturma ve Dağıtma** | `Views/Instructor/ExamManagerView.xaml`<br>`ViewModels/Instructor/ExamManagerViewModel.cs` | Sınav başlığı, başlangıç-bitiş saati, soru seçimi, soru başına puan belirleme (eşit veya özel), başlatma modu seçimi (Hoca / Öğrenci), yayınlama ve başlatma. |
| **Otomatik Puanlama Motoru** | `Services/ScoringService.cs` | Çoktan seçmeli (şık indeks karşılaştırması), klasik (anahtar kelime ve Türkçe kök eşleşmesi) ve kodlama sorularının otomatik puanlanması + birim testleri. |
| **Sonuç Görüntüleme** | `Views/Instructor/ResultsView.xaml`<br>`ViewModels/Instructor/ResultsViewModel.cs` | Sınav bazlı filtreleme, gerçek zamanlı sonuç yenileme, sınıf ortalaması/min/max istatistikleri ve soru bazlı cevap anahtarı karşılaştırması. |

---

## 2. Otomatik Puanlama Algoritması (`ScoringService`)

### 2.1. Soru Başına Puan Ağırlığı Hesabı
Sınavdaki her soru için `Exam.QuestionPoints` sözlüğünde özel bir puan tanımlanmışsa bu puanlar kullanılır; tanımlanmamışsa toplam 100 puan soru sayısına eşit bölünür (`100.0 / N`). Toplam puan her zaman 100 üzerinden normalize edilir:

$$\text{Toplam Puan} = \frac{\sum_{i=1}^{N} r_i \cdot p_i}{\sum_{i=1}^{N} p_i} \times 100$$

Burada $r_i \in [0, 1]$ $i$. sorunun doğruluk oranını, $p_i$ ise $i$. sorunun puan ağırlığını temsil eder.

### 2.2. Soru Türlerine Göre Doğruluk Oranı ($r_i$)
1. **Çoktan Seçmeli (`MultipleChoice`):**
   - Öğrencinin seçtiği şık (`SelectedOptionIndex`) cevap anahtarındaki `CorrectOptionIndex` ile eşitse $r_i = 1.0$, aksi halde veya boş bırakılmışsa (`-1`) $r_i = 0.0$.
2. **Klasik Soru (`Classic`):**
   - Cevap anahtarı metni (`AnswerKey`) küçük harfe (`tr-TR`) dönüştürülür, noktalama işaretlerinden ayrılır ve bağlaç/edat (`ve`, `ile`, `için`, `bir` vb.) kelimeler çıkarılarak **anahtar kelime listesi** elde edilir.
   - Öğrencinin cevabında geçen anahtar kelimeler (Türkçe sondan eklemeli yapı için 5+ harfli kelimelerde kök/önek eşleşmesi dahil) sayılır:
     $$r_i = \frac{\text{Eşleşen Anahtar Kelime Sayısı}}{\text{Toplam Anahtar Kelime Sayısı}}$$
3. **Kodlama Sorusu (`Coding`):**
   - Derlenen kodlar için ağırlıklı formül uygulanır:
     $$r_i = w_1 \cdot \frac{\text{Geçen Test}}{\text{Toplam Test}} + w_2 \cdot \text{Zaman Uyumu} + w_3 \cdot \text{Bellek Uyumu}$$

### 2.3. Puanlama Pseudocode (Rapor İçin)
```text
FONKSİYON SınavPuanla(sınav, sorular, öğrenciCevapları, ağırlıklar):
    EĞER sorular.Sayısı == 0 İSE DÖNDÜR 0
    toplamAğırlık <- 0
    kazanılanPuan <- 0

    HER soru İÇİN sorular İÇİNDE:
        soruPuanı <- sınav.SoruPuanları[soru.Id] VEYA (100 / sorular.Sayısı)
        toplamAğırlık <- toplamAğırlık + soruPuanı
        cevap <- öğrenciCevapları.Bul(soru.Id)

        EĞER cevap == BOŞ İSE:
            oran <- 0
        DEĞİLSE EĞER soru.Tip == ÇoktanSeçmeli İSE:
            oran <- (cevap.SeçilenŞık == soru.DoğruŞık) ? 1.0 : 0.0
        DEĞİLSE EĞER soru.Tip == Klasik İSE:
            anahtarKelimeler <- AnahtarKelimeleriAyıkla(soru.CevapAnahtarı)
            eşleşen <- EşleşenKelimeSayısı(cevap.Metin, anahtarKelimeler)
            oran <- eşleşen / anahtarKelimeler.Sayısı
        DEĞİLSE EĞER soru.Tip == Kodlama İSE:
            oran <- AğırlıklıKodPuanla(cevap.Değerlendirme, soru, ağırlıklar)

        kazanılanPuan <- kazanılanPuan + (oran * soruPuanı)

    DÖNDÜR Yuvarla((kazanılanPuan / toplamAğırlık) * 100, 1)
```

---

## 3. Akış Diyagramları (Rapor İçin)

### 3.1. Uçtan Uca Sınav Oluşturma, Dağıtma ve Puanlama Akışı

```mermaid
flowchart TD
    A["Eğitmen Soru Bankasına Soru Ekler (Çoktan Seçmeli / Klasik / Kodlama)"] --> B["Eğitmen Sınav Oluşturur (Başlık, Başlangıç-Bitiş Saati, Soru Başına Puan)"]
    B --> C{"Sınavı Kim Başlatsın?"}
    C -- "Hoca Başlatsın" --> D["Eğitmen 'Sınavı Yayınla'ya Basar: Öğrenci Ekranında Beklemede Görünür"]
    D --> E["Eğitmen 'Başlat'a Basar: Öğrenci Ekranında Sınav Otomatik Başlar"]
    C -- "Öğrenciler Başlatsın" --> F["Eğitmen 'Sınavı Yayınla'ya Basar: Öğrenci 'Başla' Butonuyla Sınava Girer"]
    E --> G["Kalan Süre Bitiş Saatine Göre Hesaplanır (BitişSaati - ŞuAn)"]
    F --> G
    G --> H["Öğrenci Soruları Çözer ve Gönderir (veya Süre Bitince Otomatik Gönderilir)"]
    H --> I["ScoringService Cevapları Cevap Anahtarıyla Otomatik Puanlar"]
    I --> J["Sonuçlar Veritabanına Kaydedilir ve Eğitmen Sonuç Ekranında Canlı Listelenir"]
```

### 3.2. Klasik ve Çoktan Seçmeli Otomatik Puanlama Akış Diyagramı

```mermaid
flowchart LR
    Start["Öğrenci Gönderimi (Submission)"] --> Loop["Her Soru İçin Cevabı Al"]
    Loop --> CheckType{"Soru Türü?"}
    CheckType -- "Çoktan Seçmeli" --> MC["Seçilen Şık == Doğru Şık mı?"]
    MC -- "Evet" --> Full["Oran = 1.0"]
    MC -- "Hayır / Boş" --> Zero["Oran = 0.0"]
    CheckType -- "Klasik" --> CL["Cevap Anahtarından Anahtar Kelimeleri Çıkar"]
    CL --> Match["Öğrenci Metninde Eşleşen Kelime Oranını Hesapla (0.0 - 1.0)"]
    Full --> Calc["Soru Puanı = Oran x Soru Ağırlığı"]
    Zero --> Calc
    Match --> Calc
    Calc --> Sum["Toplam Puanı 100 Üzerinden Normalize Et"]
```

---

## 4. Sunumda Anlatılacak Kısa Notlar (Demo Rehberi)

1. **Soru Bankası (`QuestionBankView`):**
   - Çoktan seçmeli sorularda en az 2 şık ve geçerli doğru şık numarası kontrolü, klasik sorularda cevap anahtarı zorunluluğu bulunur.
   - Üst çubuktan kategoriye göre filtreleme ve soru metninde anlık arama yapılabilir.
2. **Sınav Oluşturma ve Yayınlama (`ExamManagerView`):**
   - Başlangıç ve bitiş saati girildiğinde sınav süresi otomatik hesaplanır; geç kalan öğrencinin kalan süresi bitiş saatine göre düşülür.
   - Seçilen sorulara `Eşit Puanla` ile 100 puan eşit dağıtılabilir veya her sorunun yanındaki kutudan özel puan verilebilir.
   - `Sınavı Yayınla` ile sınav öğrencilerin ekranına düşer; `Hoca Başlatsın` seçildiyse eğitmen `Başlat`a bastığında öğrencilerde sınav başlar.
3. **Otomatik Puanlama ve Sonuç Ekranı (`ResultsView` & `ScoringService`):**
   - Üstteki sınav filtresinden belirli bir sınav seçilerek sadece o sınavın sonuçları, sınıf ortalaması, en yüksek ve en düşük puanlar görülür.
   - Tablodan bir öğrenci seçildiğinde sağ panelde her soruya verdiği cevap, cevap anahtarı ve o sorudan aldığı puan detaylı gösterilir.
   - `Puanlama Testleri` butonuna basılarak doğru, yanlış, boş ve klasik anahtar kelime birim testlerinin tamamının geçtiği canlı olarak gösterilebilir.
