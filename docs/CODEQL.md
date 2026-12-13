# CodeQL bulguları

`security-extended` taraması (13.12.2026): JavaScript 0, C# 4 bulgu. Dördü de incelendi ve yanlış alarm.

| Kural | Yer | Gerekçe |
|---|---|---|
| `cs/web/missing-function-level-access-control` | `AdministrationController.MasterCodes` (GET), `Support` | `Program.cs` tüm controller'lara genel `AuthorizeFilter` ekler; giriş zorunludur. Bu iki ekran her role açıktır, yönetici gerektiren işlemler ayrıca `[Authorize(Roles = Admin)]` taşır. |
| `cs/web/missing-function-level-access-control` | `AccountController.ChangePassword` (GET) | Giriş yapmış her kullanıcı kendi şifresini değiştirir; genel filtre girişi zorunlu kılar. |
| `cs/web/missing-token-validation` | `ShiftClosuresApiController.Close` | JSON REST ucu. Yalnızca `application/json` kabul eder (başka siteden gönderim CORS ön isteği ister, CORS açık değildir) ve oturum cookie'si `SameSite=Strict`'tir. |

Güncel liste: Actions → CodeQL çalıştırmasındaki uyarılar ya da Security → Code scanning.
