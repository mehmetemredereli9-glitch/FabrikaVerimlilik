using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace FabrikaVerimlilik.Services;

/// <summary>Gönderimin sonucu: kuyruk buna göre mesajı kapatır, yeniden dener ya da "başarısız" işaretler.</summary>
public enum ErpSendOutcome
{
    /// <summary>ERP aldı (2xx).</summary>
    Delivered,

    /// <summary>ERP bu mesajı zaten almış (409 ve yanıtta aynı Idempotency-Key): başarı sayılır.</summary>
    Duplicate,

    /// <summary>ERP içeriği reddetti (400 / 404 / 422, anahtarsız 409): tekrar denemek düzeltmez, insan bakmalı.</summary>
    Rejected,

    /// <summary>Geçici hata (ağ, zaman aşımı, 5xx, 429, 401/403): sonra yeniden denenir.</summary>
    Transient
}

public sealed record ErpSendResult(ErpSendOutcome Outcome, string? Detail = null);

/// <summary>Kuyruktan gönderilecek mesaj.</summary>
public sealed record ErpOutgoingMessage(Guid MessageId, string IdempotencyKey, string Type, string Payload);

/// <summary>ERP'ye mesaj gönderen istemci. Uygulamada HTTP; testlerde sahte uygulama.</summary>
public interface IErpClient
{
    Task<ErpSendResult> SendAsync(ErpOutgoingMessage message, CancellationToken cancellationToken);
}

/// <summary>
/// HTTP ile ERP istemcisi. Her istekte:
///  • Idempotency-Key: ERP aynı mesajı iki kez işlemez (yanıt kaybolup yeniden gönderilirse).
///  • X-Message-Id ve X-Message-Type: izlenebilirlik.
///  • Authorization: Bearer {OutboundApiKey}.
/// Yanıt kodu, kuyruğun ne yapacağını belirler (bkz. <see cref="ErpSendOutcome"/>).
/// </summary>
public sealed class ErpHttpClient(HttpClient http, IOptions<ErpOptions> options) : IErpClient
{
    private const int MaxDetailLength = 300;

    public async Task<ErpSendResult> SendAsync(ErpOutgoingMessage message, CancellationToken cancellationToken)
    {
        var settings = options.Value;
        using var request = new HttpRequestMessage(HttpMethod.Post, settings.ConfirmationPath)
        {
            Content = new StringContent(message.Payload, Encoding.UTF8, "application/json")
        };
        var key = WireKey(message);
        request.Headers.Add("Idempotency-Key", key);
        request.Headers.Add("X-Message-Id", message.MessageId.ToString());
        request.Headers.Add("X-Message-Type", message.Type);
        if (!string.IsNullOrWhiteSpace(settings.OutboundApiKey))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.OutboundApiKey);

        try
        {
            using var response = await http.SendAsync(request, cancellationToken);
            return await MapAsync(response, message.IdempotencyKey, cancellationToken); // yankılanan anahtar bunu içerir
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            // Bağlantı reddedildi, DNS, zaman aşımı...: ERP'ye ulaşılamadı, sonra yeniden denenir.
            return new ErpSendResult(ErpSendOutcome.Transient, Shorten(ex.Message));
        }
    }

    /// <summary>
    /// ERP'ye giden anahtar: kuyruk anahtarı + iş değerlerinin özeti. Yedekten dönüşte sıra numarası yeniden 1'den
    /// başlar; farklı girilen kapanış aynı anahtarla gitseydi ERP "zaten aldım" (409) deyip eskisini tutardı.
    /// </summary>
    private static string WireKey(ErpOutgoingMessage message)
    {
        using var json = JsonDocument.Parse(message.Payload);
        var values = string.Join('|', BusinessFields.Select(name => json.RootElement.TryGetProperty(name, out var v) ? v.ToString() : ""));
        return $"{message.IdempotencyKey}:{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(values)))[..8]}";
    }

    // messageId / occurredAt yeniden girişte değişir; özete girmez.
    private static readonly string[] BusinessFields =
        { "type", "workOrderNo", "goodQuantity", "scrapQuantity", "plannedQuantity", "downtimeMinutes" };

    private static async Task<ErpSendResult> MapAsync(HttpResponseMessage response, string idempotencyKey, CancellationToken cancellationToken)
    {
        var code = (int)response.StatusCode;
        if (response.IsSuccessStatusCode)
            return new ErpSendResult(ErpSendOutcome.Delivered);

        var raw = await response.Content.ReadAsStringAsync(cancellationToken);
        // 409 yalnızca ERP "bu anahtarı zaten aldım" diyorsa (yanıtta aynı Idempotency-Key) başarıdır. Başka bir 409
        // (ör. iş emri ERP'de kapalı) iş kuralı çatışmasıdır: başarı sayılırsa teyit sessizce kaybolur.
        if (response.StatusCode == HttpStatusCode.Conflict && raw.Contains(idempotencyKey, StringComparison.Ordinal))
            return new ErpSendResult(ErpSendOutcome.Duplicate, "ERP: bu mesaj zaten alınmış");

        var body = Shorten(ProblemTitle(raw));
        var detail = $"HTTP {code} {response.ReasonPhrase}" + (string.IsNullOrWhiteSpace(body) ? string.Empty : $": {body}");
        return response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.NotFound or HttpStatusCode.Conflict or HttpStatusCode.UnprocessableEntity
            ? new ErpSendResult(ErpSendOutcome.Rejected, detail)
            : new ErpSendResult(ErpSendOutcome.Transient, detail);
    }

    /// <summary>Yanıt ProblemDetails ise yalnızca başlığı (ERP'nin hata cümlesi); değilse gövdenin kendisi.</summary>
    private static string ProblemTitle(string body)
    {
        if (!body.TrimStart().StartsWith('{'))
            return body;
        try
        {
            using var json = JsonDocument.Parse(body);
            return json.RootElement.ValueKind == JsonValueKind.Object
                   && json.RootElement.TryGetProperty("title", out var title) && title.ValueKind == JsonValueKind.String
                ? title.GetString() ?? body
                : body;
        }
        catch (JsonException)
        {
            return body;
        }
    }

    private static string Shorten(string? text)
    {
        var value = (text ?? string.Empty).ReplaceLineEndings(" ").Trim();
        return value.Length <= MaxDetailLength ? value : value[..MaxDetailLength] + "…";
    }
}
