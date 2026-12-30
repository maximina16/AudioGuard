# AudioGuard (Türkçe)

**Oyun ve ağır sistem yükü altında oluşan Windows ses cızırtısını, patlamasını ve bozulmasını kalıcı olarak önleyen, ~44 KB boyutunda, sıfır bağımlılıklı açık kaynak koruyucu** — özellikle **Intel 12/13/14. Nesil / Core Ultra hibrit işlemcilerde (P-Core + E-Core)** **SteelSeries Sonar, Voicemeeter, Elgato Wave Link, NVIDIA Broadcast ve 96 kHz USB kulaklık/DAC** kullananlar için.

> [English Documentation (README.md)](README.md)

---

## Windows'ta Sesler Neden Aniden Cızırdar?

Windows 10/11'de (özellikle P-Core + E-Core hibrit işlemcilerde) ağır bir oyun açıldığında:
1. Windows zamanlayıcısı ses motorunu (`audiodg.exe`) yavaş **E-Core** çekirdeklerine veya sistem kesmelerinin (DPC) yoğun olduğu **Core 0**'a kaydırabilir.
2. Gerçek zamanlı ses arabelleği (buffer) yetişemez ve bilgisayardaki tüm sesler cızır cızır gelmeye başlar.
3. Oyun kapansa veya kulaklık çıkarılıp takılsa bile `audiodg.exe` / sanal ses sürücüsü senkron kaybında takılı kalır.
4. Windows her yeniden başlatmada `audiodg.exe` öncelik ve çekirdek ayarlarını varsayılana sıfırlar.

**AudioGuard**, Process Lasso gibi ücretli/ağır yazılımlar yerine **tek dosyalık (~40 KB) açık kaynak C# koduyla** bu sorunu arka planda sıfır yükle kalıcı olarak çözer.

---

## Özellikler

- **Dinamik P-Core / E-Core Tespiti:** `GetLogicalProcessorInformationEx` Win32 API'si ile işlemcinin gerçek çekirdek haritasını anlık okur (sabit çekirdek numarası yazmaz). Core 0'ı ve tüm E-Core'ları atlayıp:
  - `audiodg.exe` → **Yüksek Öncelik (`High`)** + ayrılmış **P-Core #2**
  - Algılanan sanal ses motorları (`SteelSeriesSonar`, `Voicemeeter`, `WaveLink`, `NVIDIA Broadcast` vb.) → **Normal Üstü (`AboveNormal`)** + ayrılmış **P-Core #3**
  - Hibrit olmayan AMD Ryzen / eski Intel işlemcilerde de Core 0'ı atlayarak çalışır.
- **Oyun İçinde Bile Tek Tuşla Sıfırlama (`Ctrl + Alt + Shift + A`):** UAC sormadan 2–3 saniyede `Audiosrv` + aktif sanal ses uygulamasını temizce sıfırlayıp P-Core'a geri sabitler.
- **Tek Tık Ses Çıkışı Değiştirme:** Sistem tepsisindeki menüde tüm aktif Windows çıkış cihazlarını örnekleme hızıyla (`48 kHz`, `96 kHz`) dinamik listeler.
- **Güvenli MMCSS İyileştirmesi + Otomatik Yedek:** Kurulum öncesi orijinal Windows ayarlarını `backup\mmcss_audio_backup.reg` içine yedekler.
- **Kendi PC'nde 1 Saniyede Derle:** Harici kütüphane yoktur; Windows'un yerleşik `.NET Framework 4.8` derleyicisiyle (`csc.exe`) yerel olarak derlenir.

---

## Hızlı Kurulum

### 1. Yol: Hazır Kurulum Paketini İndir (En Hızlı)
1. [Son Sürüm (Releases)](https://github.com/maximina16/AudioGuard/releases/latest) sayfasından **`AudioGuard-v1.0.0-win64.zip`** dosyasını indirin.
2. Klasöre çıkarıp **`Install.bat`** dosyasına çift tıklayın.
3. Çıkan tek Windows UAC onayına **"Evet"** deyin.

### 2. Yol: Kaynak Koddan Kendi PC'nde Derleyerek Kur (SmartScreen Uyarısız)
1. Depoyu indirin veya klonlayın:
   ```powershell
   git clone https://github.com/maximina16/AudioGuard.git
   cd AudioGuard
   ```
2. **`Install.bat`** dosyasını çalıştırın (`src/AudioGuard.cs` kaynak kodunu bilgisayarınızda derler, yedeği alır, `%LOCALAPPDATA%\AudioGuard` içine kurar ve korumayı hemen başlatır).
3. Çıkan tek Windows UAC onayına **"Evet"** deyin.

Sadece derleyip test etmek isterseniz **`Build.bat`** çalıştırıp şunu deneyebilirsiniz:
```powershell
.\AudioGuard.exe --check
```

### Tamamen Kaldırma ve Eski Ayarlara Dönme
**`Uninstall.bat`** (depo içinden veya `%LOCALAPPDATA%\AudioGuard\Uninstall.bat`) çalıştırıldığında:
- Tüm görevleri (`AudioGuardService`, `AudioGuardTray`) durdurur ve siler.
- Orijinal Windows MMCSS kayıt defteri ayarlarını yedekten geri yükler.
- Windows Ses hizmetini temizce yeniden başlatır.

---

## Lisans

MIT Lisansı — bkz. [LICENSE](LICENSE).
