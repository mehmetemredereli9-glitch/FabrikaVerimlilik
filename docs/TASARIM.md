# Tasarım kuralları

Temel: Bootstrap 5.3 + `wwwroot/css/app.css`. Renk ve ölçüler değişkenlerdedir; bileşende sabit renk yazmayın.

| Konu | Kural |
|---|---|
| Ana renk | Lacivert (`--bs-primary`, `#1e3a8a`); koyu temada metinde açık mavi |
| Zemin / yüzey | `--bs-body-bg` açık gri, kartlar `--fv-surface` (beyaz) |
| Köşe | Kart 12 px (`--bs-border-radius-lg`), düğme ve alan ~8-9 px |
| Gölge | `--fv-shadow` (tek, hafif) |
| Yazı | Inter (sunucudan; CDN yok) |
| İkon | Yalnızca `wwwroot/img/icons.svg` sembolleri (`fv-ico`) |

- **Sayfa başlığı:** `fv-content` içinde `h3`, altında küçük açıklama; sağda ana işlem.
- **Kart:** `.card` + `.card-header` (başlık) + `.card-body`. İç içe kart yok.
- **Tablo:** `.table .table-sm` + `.table-responsive`. 5 ve daha çok sütunda **Sütunlar** menüsü kendiliğinden gelir.
- **Filtre:** tablonun üstünde `GET` formu; tarih + vardiya için `_DateShiftFilter`, hat için ayrı seçim.
- **Düğme:** ana işlem `btn-primary`, ikincil `btn-outline-primary`, geri dönüşü zor işlem `btn-outline-danger` + `data-confirm`.
- **Dokunmatik ekran:** `.fv-touch` içinde hedefler en az 56 px.
- **Erişilebilirlik:** renk tek başına anlam taşımaz; açılır bölümlerde `aria-expanded`; her alanın etiketi ya da `aria-label`'ı var.
- **CSP:** gömülü betik ve `onclick` yok; davranış `data-*` ile `wwwroot/js` içinde.

## Rol bazlı yoğunluk

Operatör ile fabrika müdürü aynı yoğunlukta arayüz görmez.

| | Yönetici / mühendis | Operatör / saha |
|---|---|---|
| Ana sayfa | 4 büyük KPI (OEE en büyük) → alarm merkezi → hat durumu → tek trend grafiği | Yalnız kendi hattı: Çalışıyor / Durdu, vardiya üretim/hedef çubuğu, "Duruş bildir" ve "Fire gir" |
| Ayrıntı | Kapalı "Ayrıntılar" bölümünde (tablo, Pareto, görevler, simülatör) | Gösterilmez: grafik, tablo ve OEE yok |
| Menü | Rolün tüm sayfaları | Hattım, operatör ekranı, görevler, giriş/çıkış, izin, rehber |
| Dokunma hedefi | Standart | En az 56 px (`.fv-touch`), ana düğmeler 96 px |

- **KPI kartı** yalnız şunları taşır: büyük değer, hedefe göre durum (renk + simge + metin) ve düne göre fark (bugün − dün; bugün henüz kapanış yoksa kapanışı olan son iki gün, etiket "önceki güne göre").
- **Durum eşiği:** hedef ve üstü yeşil, hedefin 15 puana kadar altı sarı, daha aşağısı kırmızı. OEE hedefi kural ayarından; bileşen hedefleri Kullanılabilirlik %90, Performans %95, Kalite %99.
- **Vardiya üretimi** makine sayacından hesaplanır; sayaç yoksa çubuk gösterilmez.
- Yeni bir kart eklemeden önce "Ayrıntılar"a ya da ilgili sayfaya koymayı deneyin.
