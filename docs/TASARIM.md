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
