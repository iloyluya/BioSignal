# BioSignal: Gerçek Zamanlı Hasta İzleme (Simülasyon)

Sanal hastalardan gelen sensör verilerini **gerçek zamanlı olarak işleyen, izleyen ve alarm üreten**
bir veri hattı (pipeline) simülasyonu.

> **Eğitim amaçlıdır.** Tüm hastalar, sensörler ve ölçümler sanaldır. Hiçbir çıktı tıbbi teşhis veya klinik karar değildir.

## Neler var?

- **Sensör simülasyonu:** Fizyoloji modeli ve sentetik EKG sinyali üreten sanal sensörler
- **Veri hattı:** Paketlerin bir kanal (channel) üzerinden alınması, dağıtılması ve işlenmesi
- **Sinyal işleme:** EKG'de R dalgası tespiti, kalp hızı ve RMSSD hesaplama, paket sıra takibi
- **Alarm motoru:** Eşik aşımlarında alarm üretimi ve canlı bildirim
- **Ağ hatası simülasyonu:** Paket kaybı ve gecikme gibi durumların sisteme etkisi
- **Kalıcılık:** Ölçümlerin SQLite'a yazılması ve saklama süresi (retention) yönetimi
- **Canlı arayüz (SignalR):** Komuta merkezi, EKG monitörü, hasta detayı, geçmiş, ağ ve performans sayfaları
- **Yük testi** projesi ve birim / entegrasyon testleri

## Teknolojiler

| Katman | Teknoloji |
|---|---|
| Backend | ASP.NET Core 8, EF Core, SQLite, SignalR |
| Frontend | React, TypeScript, Vite, Tailwind CSS, Recharts |
| Test | xUnit |

## Çalıştırma

Gereksinimler: .NET 8 SDK ve Node.js

```powershell
powershell -ExecutionPolicy Bypass -File .\start-dev.ps1
```

Ardından tarayıcıda **http://localhost:5174** adresini açın.

## Ekran görüntüleri

![](docs/ekran-1.png)
![](docs/ekran-2.png)
![](docs/ekran-3.png)
