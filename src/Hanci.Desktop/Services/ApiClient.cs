using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.IO;
using System.Net.Http.Json;
using System.Text.Json;
using Hanci.Contracts;

namespace Hanci.Desktop.Services;

/// <summary>Sunucudan dönen, kullanıcıya gösterilecek hata.</summary>
public sealed class ApiException(string message, HttpStatusCode status) : Exception(message)
{
    public HttpStatusCode Status { get; } = status;
    /// <summary>Yetki yok: yetkili kişinin PIN'i ile tekrar denenebilir.</summary>
    public bool NeedsApproval => Status == HttpStatusCode.Forbidden && Message.Contains("PIN", StringComparison.Ordinal);
}

/// <summary>Sunucu API'sine erişim. Tüm hatalar Türkçe mesajlı ApiException'a çevrilir.</summary>
public sealed class ApiClient
{
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(20) };
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public string? BaseUrl { get; private set; }
    public string? Token { get; private set; }

    /// <param name="deviceKey">Cihaz anahtarı (1.4): onaylı cihaz olduğunu kanıtlar; giriş ve mesai bununla kabul edilir.</param>
    public void Configure(string baseUrl, Guid? terminalId, string? deviceKey = null)
    {
        BaseUrl = baseUrl.TrimEnd('/');
        _http.DefaultRequestHeaders.Remove(ApiConstants.TerminalHeader);
        _http.DefaultRequestHeaders.Remove(ApiConstants.DeviceKeyHeader);
        if (terminalId is { } id) _http.DefaultRequestHeaders.Add(ApiConstants.TerminalHeader, id.ToString());
        if (deviceKey is { Length: > 0 } key) _http.DefaultRequestHeaders.Add(ApiConstants.DeviceKeyHeader, key);
    }

    public void SetToken(string? token)
    {
        Token = token;
        _http.DefaultRequestHeaders.Authorization = token is null ? null : new AuthenticationHeaderValue("Bearer", token);
    }

    public Task<T> GetAsync<T>(string path) => SendAsync<T>(HttpMethod.Get, path, null);
    public Task<T> PostAsync<T>(string path, object? body = null) => SendAsync<T>(HttpMethod.Post, path, body);
    public Task<T> PutAsync<T>(string path, object? body) => SendAsync<T>(HttpMethod.Put, path, body);
    public Task<T> DeleteAsync<T>(string path) => SendAsync<T>(HttpMethod.Delete, path, null);
    public Task PostAsync(string path, object? body = null) => SendAsync<object?>(HttpMethod.Post, path, body, expectBody: false);

    private async Task<T> SendAsync<T>(HttpMethod method, string path, object? body, bool expectBody = true)
    {
        if (BaseUrl is null) throw new ApiException("Sunucu adresi ayarlı değil.", HttpStatusCode.ServiceUnavailable);
        using var request = new HttpRequestMessage(method, BaseUrl + path);
        if (body is not null) request.Content = JsonContent.Create(body, body.GetType(), options: Json);

        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request);
        }
        catch (HttpRequestException)
        {
            throw new ApiException("Ana PC'ye ulaşılamıyor. Ana PC açık mı, ağ bağlantısı var mı?", HttpStatusCode.ServiceUnavailable);
        }
        catch (TaskCanceledException)
        {
            throw new ApiException("Ana PC yanıt vermedi (zaman aşımı). Tekrar deneyin.", HttpStatusCode.RequestTimeout);
        }

        using (response)
        {
            await EnsureSuccessAsync(response);
            if (!expectBody || response.StatusCode == HttpStatusCode.NoContent) return default!;
            return (await response.Content.ReadFromJsonAsync<T>(Json))!;
        }
    }

    private async Task EnsureSuccessAsync(HttpResponseMessage response)
    {
        if (response.IsSuccessStatusCode) return;
        string message;
        try { message = (await response.Content.ReadFromJsonAsync<ApiError>(Json))?.Message ?? response.ReasonPhrase ?? "Hata"; }
        catch (JsonException) { message = $"Sunucu hatası ({(int)response.StatusCode})."; }
        if (response.StatusCode == HttpStatusCode.Unauthorized && Token is not null && message == "Unauthorized")
            message = "Oturumun süresi doldu. Lütfen tekrar giriş yapın.";
        throw new ApiException(message, response.StatusCode);
    }

    // ── Büyük dosyalar (güncelleme paketi): süre sınırı yok, ilerleme bildirilir ──

    private readonly HttpClient _transfer = new() { Timeout = Timeout.InfiniteTimeSpan };

    private HttpRequestMessage TransferRequest(HttpMethod method, string path)
    {
        if (BaseUrl is null) throw new ApiException("Sunucu adresi ayarlı değil.", HttpStatusCode.ServiceUnavailable);
        var request = new HttpRequestMessage(method, BaseUrl + path);
        request.Headers.Authorization = _http.DefaultRequestHeaders.Authorization;
        if (_http.DefaultRequestHeaders.TryGetValues(ApiConstants.TerminalHeader, out var terminal))
            request.Headers.TryAddWithoutValidation(ApiConstants.TerminalHeader, terminal);
        if (_http.DefaultRequestHeaders.TryGetValues(ApiConstants.DeviceKeyHeader, out var device))
            request.Headers.TryAddWithoutValidation(ApiConstants.DeviceKeyHeader, device);
        return request;
    }

    private static ApiException Unreachable() =>
        new("Ana PC'ye ulaşılamıyor. Ana PC açık mı, ağ bağlantısı var mı?", HttpStatusCode.ServiceUnavailable);

    public async Task<byte[]> GetBytesAsync(string path)
    {
        using var request = TransferRequest(HttpMethod.Get, path);
        try
        {
            using var response = await _http.SendAsync(request);
            await EnsureSuccessAsync(response);
            return await response.Content.ReadAsByteArrayAsync();
        }
        catch (HttpRequestException) { throw Unreachable(); }
        catch (TaskCanceledException) { throw new ApiException("Ana PC yanıt vermedi (zaman aşımı).", HttpStatusCode.RequestTimeout); }
    }

    public async Task DownloadAsync(string path, string file, long expectedSize, IProgress<int>? progress, CancellationToken ct = default)
    {
        using var request = TransferRequest(HttpMethod.Get, path);
        try
        {
            using var response = await _transfer.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            await EnsureSuccessAsync(response);
            await using var input = await response.Content.ReadAsStreamAsync(ct);
            await using var output = File.Create(file);
            var buffer = new byte[81920];
            long total = 0;
            int read;
            while ((read = await input.ReadAsync(buffer, ct)) > 0)
            {
                await output.WriteAsync(buffer.AsMemory(0, read), ct);
                total += read;
                if (expectedSize > 0) progress?.Report((int)Math.Min(100, total * 100 / expectedSize));
            }
        }
        catch (HttpRequestException) { throw Unreachable(); }
        catch (IOException ex) when (ex is not FileNotFoundException) { throw new ApiException($"İndirme yarıda kaldı: {ex.Message}", HttpStatusCode.ServiceUnavailable); }
    }

    public async Task<T> UploadAsync<T>(string path, Stream body, IReadOnlyDictionary<string, string> headers)
    {
        using var request = TransferRequest(HttpMethod.Post, path);
        request.Content = new StreamContent(body, 81920);
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        foreach (var (k, v) in headers) request.Headers.TryAddWithoutValidation(k, v);
        try
        {
            using var response = await _transfer.SendAsync(request);
            await EnsureSuccessAsync(response);
            return (await response.Content.ReadFromJsonAsync<T>(Json))!;
        }
        catch (HttpRequestException) { throw Unreachable(); }
    }
}
