# Ferah

Windows için ücretsiz, sade ve Türkçe bir bilgisayar bakım programı.

Diskini dolduran şeyleri bulur, gereksizleri güvenle temizler, programlarını ve oyunlarını tek yerden yönetmeni sağlar. Reklam yok, hesap yok, kişisel bilgi toplamaz. İnternete yalnızca güncellemeleri ararken bağlanır. Kurulum gerektirmez: indir, aç, kullan.

## Neler yapar

### Temizle
- Windows'un geçici dosyaları, güncelleme artıkları, çökme raporları
- Tarayıcı önbellekleri (Chrome, Edge, Brave, Opera, Firefox…)
- Oyun ve ekran kartı önbellekleri (NVIDIA, AMD, DirectX, Steam, Epic…)
- Discord, Spotify, VS Code gibi yüzlerce programın önbelleği
- Her satırda ne kadar yer açılacağı ve silinmesinin ne anlama geldiği yazar

### Dosyalarım
- **İndirilenler:** Eski kurulum dosyalarını, yarım kalan indirmeleri, zaten açtığın zip'leri ayırır
- **Büyük dosyalar:** 50 MB'tan büyük dosyaları ve 1 GB'tan büyük klasörleri en büyükten başlayarak gösterir. AppData gibi gözden uzak klasörler de dahil
- **Kopya dosyalar:** İçeriği birebir aynı olan dosyaları bulur, adları farklı olsa bile
- Silinenler Geri Dönüşüm Kutusu'na gider. Dosyaları başka diske taşıyabilirsin
- Her satırda dosyanın yerini açan bir düğme var

### Program Kaldır
- Kurulu bütün programlar ve oyunlar, gerçek boyutları ve hangi diskte oldukları
- Steam, Epic Games, GOG, Ubisoft Connect, EA, Xbox, Riot, Battle.net, Rockstar, Heroic ve itch.io oyunları
- Hiçbir mağazaya kayıtlı olmayan oyun klasörlerini de tanır
- Kaldırdıktan sonra geride kalan klasörleri bulur
- Windows'un, sürücülerin ve sistem uygulamalarının kaldırılmasına izin vermez

### Güncellemeler
- Kurulu programların güncellemeleri (winget ile)
- Windows güncellemeleri ve NVIDIA sürücüsü

### Optimize Et
- Başlangıçta açılan programlar
- Güç planı ve disk bakımı (birleştirme / TRIM)
- Geri yükleme noktası

### Canlı Durum ve Donanım
- İşlemci, ekran kartı, bellek ve disk kullanımı
- Sıcaklıklar, açık programlar
- Bilgisayarın donanım bilgileri

## İndir

**Releases** bölümünden son sürümün zip'ini indir, bir klasöre çıkar, `Ferah.exe`'yi aç.

Program imzasız olduğu için Windows ilk açılışta "Bilgisayarınızı korudu" diyebilir. "Ek bilgi" > "Yine de çalıştır" de.

Windows 10 veya 11 (64 bit) gerekir.

## Dikkat

- Temizle sekmesinde silinenler geri gelmez. Dosyalarım'da silinenler Geri Dönüşüm Kutusu'na gider.
- "Dikkat" yazanları silmeden önce nedenini oku. Yanında (?) olan işlemlerde önce açıklamaya bak.
- Hiçbir dosya kendiliğinden seçilmez, silmeden önce hep sorulur.
- Program deneme aşamasında (0.5). Bir sorun görürsen **Issues** bölümüne yaz.

## Derleme

.NET 9 SDK ile:

```
dotnet publish Ferah.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true
```

## Lisans

Ferah ücretsizdir, satılamaz. Kullanılan kaynaklar ve lisansları `LISANSLAR.txt` dosyasında.
