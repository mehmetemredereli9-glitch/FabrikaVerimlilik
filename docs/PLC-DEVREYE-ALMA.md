# PLC devreye alma (Siemens S7-1500 ve benzeri OPC UA sunucuları)

> Bu belge bir **hazırlık planıdır**. Uygulama projedeki simülatörle ve bağımsız opc-plc sunucusuyla denendi; gerçek bir PLC'de
> hiçbir adım doğrulanmadı. TIA Portal menü adları sürüme göre değişebilir; PLC üreticisinin belgesi esastır.
>
> **Bağımsız OPC UA sunucusuna (opc-plc) karşı CI'da doğrulandı.** Her CI çalışmasında Microsoft'un endüstriyel test
> sunucusu `mcr.microsoft.com/iotedge/opc-plc` (bizim simülatörümüz değil) Docker'da başlatılır; connector ona
> **Sign & Encrypt** ve kullanıcı adı/şifreyle bağlanır, sunucu sertifikası otomatik kabul kapalıyken **elle** trusted
> klasörüne taşınır, artan `StepUp` sayacı okunur, konteyner durdurulup yeniden başlatılınca bağlantının geri geldiği
> sınanır (`tests/.../OpcPlcTests.cs`). Bu, bizden bağımsız bir OPC UA yığınıyla uyumluluğu gösterir; **gerçek bir
> PLC (S7-1500 vb.) hâlâ denenmedi** — PLC'ye özgü ayarlar, ağ, lisans ve saha koşulları doğrulanmış değildir.

## 1. Uygulamanın PLC'den beklediği sinyaller

Her hat için üç değişken, tek bir ad alanında, **metin (String) NodeId** ile:

| NodeId (identifier) | OPC UA tipi | PLC tipi (öneri) | Anlamı |
|---|---|---|---|
| `HAT-01.Running` | Boolean | `Bool` | Hat üretimde mi |
| `HAT-01.ProducedCount` | Int64 (tamsayı tipleri dönüştürülür) | `LInt` / `DInt` | Toplam üretim sayacı (sıfırlanmayan) |
| `HAT-01.StopReason` | Int32 (tamsayı tipleri dönüştürülür) | `Int` / `DInt` | 0: çalışıyor ya da neden yok; 1-5: aşağıdaki liste |

Duruş kodları (`MachineSignals.ReasonText`): 1 kalıp sıkışması, 2 malzeme bekleme, 3 sensör arızası,
4 hidrolik basınç düşük, 5 konveyör arızası. Fabrikanın kodları farklıysa bu liste güncellenmelidir.

**S7-1500'de dikkat:** PLC'nin varsayılan düğüm adresleri (`"DB"."Değişken"`) bu adlarla aynı değildir. Seçenekler,
tercih sırasıyla:

1. TIA Portal'da bir **sunucu arayüzü** tanımlayıp (gerekirse SiOME ile hazırlanmış nodeset içe aktararak) yukarıdaki
   String NodeId'leri vermek.
2. Araya bir OPC UA ağ geçidi koyup adları orada eşlemek.
3. Uygulamada etiket eşlemesi: `Machines:Tags` ile her sinyale PLC düğümü verilir, ör.
   `"Machines__Tags__HAT-01.ProducedCount": "nsu=urn:plc;s=\"DB_Hat1\".\"Sayac\""` (opc-plc testinde böyle eşlenir).

Hangi yolun mümkün olduğu kullanılan CPU ve yazılım sürümüyle pilot öncesinde denenmelidir.

## 2. PLC tarafında ayarlar

1. CPU özelliklerinde OPC UA sunucusunu etkinleştirin (çalışma lisansı gerekebilir).
2. Güvenlik politikası: `Basic256Sha256` ya da daha yenisi, **Sign & Encrypt**. `None` uç noktasını kapatın.
3. Anonim erişimi kapatın; yalnızca okuma yetkili bir kullanıcı (`mes-okuma`) tanımlayın.
4. Yalnızca gereken değişkenleri yayınlayın, yazma izni vermeyin.
5. PLC saatini NTP ile eşitleyin (duruş süreleri PLC zaman damgasından hesaplanır).
6. Güvenlik duvarında yalnızca MES sunucusundan TCP 4840'a izin verin ([GUVENLIK.md](GUVENLIK.md)).

## 3. Sertifika değişimi

README → [Gerçek PLC'ye bağlanma](../README.md#gerçek-plcye-bağlanma) adımlarını izleyin. Özet: uygulama kendi
sertifikasını `pki/own` altında üretir; PLC sertifikasının parmak izi karşılaştırılıp `pki/trusted/certs` altına
taşınır; uygulama sertifikası PLC'nin güvenilen istemcilerine eklenir. `AutoAcceptUntrustedCertificates` **false** kalır.

## 4. Uygulama ayarı

```json
"Machines": {
  "Enabled": true,
  "Endpoint": "opc.tcp://<PLC-IP>:4840",
  "NamespaceUri": "<sunucu arayüzünün ad alanı>",
  "Lines": [ "HAT-01" ],
  "Username": "mes-okuma",
  "Security": { "Mode": "SignAndEncrypt", "AutoAcceptUntrustedCertificates": false, "PkiPath": "pki" }
}
```

Şifre `Machines__Password` ortam değişkeniyle verilir.

## 5. Kabul testleri

Hepsi bir bakım penceresinde, üretimi etkilemeden yapılır. Sonuç ve tarih yazılır.

| # | Test | Beklenen | Sonuç |
|---|---|---|---|
| 1 | Uygulamayı başlat | `/health` Healthy; dashboard kartında hat durumu görünür | |
| 2 | Hattı 3 dk durdur (kod 1) | Kendiliğinden duruş kaydı açılır; neden "Kalıp sıkışması" | |
| 3 | Hattı yeniden çalıştır | Kayıt kapanır; süre kronometreyle ±1 dk | |
| 4 | 50 parça üret | Sayaç artışı elle sayımla aynı | |
| 5 | Her duruş kodunu bir kez üret | Doğru neden metni | |
| 6 | Ağ kablosunu 5 dk çek, tak | Kart "Bağlantı yok", `/health` Degraded; bağlantı kendiliğinden döner | |
| 7 | Duruş sürerken uygulamayı yeniden başlat | Tek kayıt kalır ve doğru süreyle kapanır | |
| 8 | Yanlış şifre / güvenilmeyen sertifika | Bağlanmaz, logda neden yazar | |
| 9 | PLC'yi yeniden başlat (sayaç davranışı) | Sayaç geriye gitmiyor ya da fark not edildi | |
| 10 | 24 saat kesintisiz çalışma | Beklenmeyen kopma ve çift kayıt yok | |

Bilinen sınır: yoklama aralığından (`PollSeconds`, varsayılan 2 sn) kısa duruşlar kaçabilir.
