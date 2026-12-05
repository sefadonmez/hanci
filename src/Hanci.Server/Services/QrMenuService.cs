using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Hanci.Contracts;
using Hanci.Domain.Entities;
using Hanci.Server.Infrastructure;
using Hanci.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace Hanci.Server.Services;

/// <summary>QR menü sayfasının içeriği (veritabanından bağımsız; birim testlenir).</summary>
public sealed record QrMenuModel(string RestaurantName, IReadOnlyList<QrMenuCategory> Categories);
public sealed record QrMenuCategory(string Name, IReadOnlyList<QrMenuProduct> Products);
public sealed record QrMenuProduct(string Name, string? Description, IReadOnlyList<(string Portion, decimal Price)> Prices, bool IsSoldOut, string? Contents);

/// <summary>Menüden tek dosyalık, JavaScript'siz, telefona uygun HTML sayfası üretir.</summary>
public static class QrMenuPage
{
    private static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");
    // Yalnızca HTML'de anlamı olan 5 karakter kaçırılır (ü, ş, ğ olduğu gibi kalır; sayfa UTF-8)
    private static string E(string? s) => (s ?? "").Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;").Replace("'", "&#39;");
    public static string Price(decimal p) => p.ToString(p == decimal.Truncate(p) ? "#,0" : "#,0.00", Tr) + " ₺";

    public static string Build(QrMenuModel m)
    {
        var sb = new StringBuilder();
        sb.Append("<!DOCTYPE html>\n<html lang=\"tr\">\n<head>\n<meta charset=\"utf-8\">\n")
          .Append("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">\n")
          .Append("<title>").Append(E(m.RestaurantName)).Append(" · Menü</title>\n")
          .Append("<style>\n").Append(Css).Append("</style>\n</head>\n<body>\n")
          .Append("<header><h1>").Append(E(m.RestaurantName)).Append("</h1>\n");
        var cats = m.Categories.Where(c => c.Products.Count > 0).ToList();
        if (cats.Count > 1)
        {
            sb.Append("<nav>");
            for (var i = 0; i < cats.Count; i++) sb.Append("<a href=\"#k").Append(i).Append("\">").Append(E(cats[i].Name)).Append("</a>");
            sb.Append("</nav>\n");
        }
        sb.Append("</header>\n<main>\n");
        if (cats.Count == 0) sb.Append("<p class=\"empty\">Menü hazırlanıyor.</p>\n");
        for (var i = 0; i < cats.Count; i++)
        {
            sb.Append("<section id=\"k").Append(i).Append("\">\n<h2>").Append(E(cats[i].Name)).Append("</h2>\n");
            foreach (var p in cats[i].Products)
            {
                sb.Append("<div class=\"item").Append(p.IsSoldOut ? " out" : "").Append("\">\n<div class=\"row\"><h3>").Append(E(p.Name));
                if (p.IsSoldOut) sb.Append(" <span class=\"badge\">Tükendi</span>");
                sb.Append("</h3>");
                if (p.Prices.Count == 1) sb.Append("<span class=\"price\">").Append(Price(p.Prices[0].Price)).Append("</span>");
                sb.Append("</div>\n");
                if (!string.IsNullOrWhiteSpace(p.Contents)) sb.Append("<p class=\"contents\">").Append(E(p.Contents)).Append("</p>\n");
                if (!string.IsNullOrWhiteSpace(p.Description)) sb.Append("<p class=\"desc\">").Append(E(p.Description)).Append("</p>\n");
                if (p.Prices.Count > 1)
                {
                    sb.Append("<ul class=\"portions\">");
                    foreach (var (portion, price) in p.Prices)
                        sb.Append("<li><span>").Append(E(portion)).Append("</span><span class=\"price\">").Append(Price(price)).Append("</span></li>");
                    sb.Append("</ul>\n");
                }
                sb.Append("</div>\n");
            }
            sb.Append("</section>\n");
        }
        sb.Append("</main>\n<footer>Fiyatlara KDV dahildir.</footer>\n</body>\n</html>\n");
        return sb.ToString();
    }

    private const string Css = """
        :root{--p:#0F766E;--a:#D97706;--bg:#FAF7F2;--t:#1F2937;--m:#6B7280;--line:#E7E1D8}
        *{box-sizing:border-box}
        body{margin:0;font-family:system-ui,-apple-system,"Segoe UI",Roboto,sans-serif;background:var(--bg);color:var(--t);line-height:1.4}
        header{position:sticky;top:0;background:var(--p);color:#fff;z-index:1;box-shadow:0 2px 6px rgba(0,0,0,.15)}
        h1{margin:0;padding:14px 16px 10px;font-size:1.35rem}
        nav{display:flex;gap:8px;overflow-x:auto;padding:0 12px 12px;scrollbar-width:none}
        nav::-webkit-scrollbar{display:none}
        nav a{flex:none;color:#fff;text-decoration:none;border:1px solid rgba(255,255,255,.5);border-radius:999px;padding:6px 14px;font-size:.95rem;white-space:nowrap}
        main{max-width:720px;margin:0 auto;padding:4px 12px 24px}
        section{scroll-margin-top:110px}
        h2{color:var(--p);font-size:1.15rem;margin:22px 4px 8px;border-bottom:2px solid var(--a);padding-bottom:4px}
        .item{background:#fff;border:1px solid var(--line);border-radius:12px;padding:12px 14px;margin:8px 0}
        .row{display:flex;justify-content:space-between;align-items:baseline;gap:12px}
        h3{margin:0;font-size:1.05rem;font-weight:600}
        .price{font-weight:700;white-space:nowrap;color:var(--t)}
        .desc,.contents{margin:4px 0 0;color:var(--m);font-size:.92rem}
        .contents{color:var(--p)}
        .portions{list-style:none;margin:8px 0 0;padding:0}
        .portions li{display:flex;justify-content:space-between;padding:3px 0;border-top:1px dashed var(--line)}
        .out{opacity:.55}
        .badge{background:#B91C1C;color:#fff;border-radius:6px;font-size:.75rem;padding:2px 6px;vertical-align:middle;font-weight:600}
        .empty{text-align:center;color:var(--m);margin-top:40px}
        footer{text-align:center;color:var(--m);font-size:.85rem;padding:8px 0 24px}

        """;
}

/// <summary>
/// QR menüyü üretir ve müşterinin GitHub deposuna yazar (GitHub Pages / Cloudflare Pages oradan yayınlar).
/// Menü değişince 1 dakika bekler (art arda düzenlemeler tek yayın olsun), içerik değiştiyse gönderir.
/// </summary>
public sealed class QrMenuService(IServiceScopeFactory scopes, SettingsService settings, ILogger<QrMenuService> logger)
{
    // settings tablosunda; SettingsService.Defaults'ta OLMADIKLARI için genel ayar ekranından okunamaz/yazılamaz
    private const string KOwner = "QrMenu.Owner", KRepo = "QrMenu.Repo", KBranch = "QrMenu.Branch", KUrl = "QrMenu.PublicUrl",
        KAuto = "QrMenu.AutoPublish", KToken = "QrMenu.Token", KHash = "QrMenu.LastHash", KAt = "QrMenu.LastPublishedAt", KError = "QrMenu.LastError";
    private static readonly byte[] Entropy = "Hanci.QrMenu.v1"u8.ToArray();
    private static readonly HttpClient Http = CreateHttp();
    private readonly SemaphoreSlim _publishLock = new(1, 1);
    private long _dirtySince; // 0 = değişiklik yok; Ticks (UTC)

    public static readonly TimeSpan Debounce = TimeSpan.FromMinutes(1);

    /// <summary>Menü değişti: biraz sonra (otomatik yayın açıksa) yayınlanır.</summary>
    public void MenuChanged() => Interlocked.Exchange(ref _dirtySince, DateTime.UtcNow.Ticks);

    public bool DueForAutoPublish
    {
        get
        {
            var since = Interlocked.Read(ref _dirtySince);
            return since != 0 && DateTime.UtcNow - new DateTime(since, DateTimeKind.Utc) >= Debounce;
        }
    }

    // ---------- Ayarlar ----------

    private static async Task<Dictionary<string, string>> ReadAsync(HanciDbContext db, CancellationToken ct) =>
        await db.Settings.AsNoTracking().Where(s => s.Key.StartsWith("QrMenu.")).ToDictionaryAsync(s => s.Key, s => s.Value, ct);

    private static async Task WriteAsync(HanciDbContext db, IReadOnlyDictionary<string, string?> values, CancellationToken ct)
    {
        foreach (var (key, value) in values)
        {
            var row = await db.Settings.FindAsync([key], ct);
            if (value is null) { if (row is not null) db.Settings.Remove(row); }
            else if (row is null) db.Settings.Add(new Setting { Key = key, Value = value });
            else row.Value = value;
        }
        await db.SaveChangesAsync(ct);
    }

    public async Task<QrMenuSettingsDto> GetSettingsAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var v = await ReadAsync(scope.ServiceProvider.GetRequiredService<HanciDbContext>(), ct);
        return new QrMenuSettingsDto(
            v.GetValueOrDefault(KAuto) == "1",
            v.GetValueOrDefault(KOwner, ""), v.GetValueOrDefault(KRepo, ""), v.GetValueOrDefault(KBranch, "main"),
            v.GetValueOrDefault(KUrl, ""),
            !string.IsNullOrEmpty(v.GetValueOrDefault(KToken)),
            DateTimeOffset.TryParse(v.GetValueOrDefault(KAt), CultureInfo.InvariantCulture, DateTimeStyles.None, out var at) ? at : null,
            v.GetValueOrDefault(KError) is { Length: > 0 } e ? e : null);
    }

    private static readonly Regex OwnerRx = new(@"^[A-Za-z0-9](?:[A-Za-z0-9-]{0,38})$"),
        RepoRx = new(@"^[A-Za-z0-9._-]{1,100}$"), BranchRx = new(@"^[A-Za-z0-9._/-]{1,100}$");

    public async Task SaveSettingsAsync(SaveQrMenuRequest r, CancellationToken ct)
    {
        var owner = r.Owner.Trim(); var repo = r.Repo.Trim(); var branch = string.IsNullOrWhiteSpace(r.Branch) ? "main" : r.Branch.Trim();
        var url = r.PublicUrl.Trim();
        if (owner.Length > 0 && !OwnerRx.IsMatch(owner)) throw new BusinessException("GitHub kullanıcı adı geçersiz (harf, rakam ve tire).");
        if (repo.Length > 0 && (!RepoRx.IsMatch(repo) || repo is "." or "..")) throw new BusinessException("Depo adı geçersiz (harf, rakam, nokta, tire, alt çizgi).");
        if (!BranchRx.IsMatch(branch) || branch.Contains("..")) throw new BusinessException("Dal adı geçersiz.");
        if (url.Length > 0 && (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps))
            throw new BusinessException("Menü adresi https:// ile başlamalı (örn. https://lokantam.pages.dev).");
        if (r.Token is { Length: > 0 } t && (t.Trim().Length < 20 || t.Trim().Any(char.IsWhiteSpace)))
            throw new BusinessException("Erişim anahtarı eksik görünüyor; GitHub'da oluşturduğunuz anahtarın tamamını yapıştırın.");
        if (r.AutoPublish && (owner.Length == 0 || repo.Length == 0)) throw new BusinessException("Otomatik yayın için GitHub kullanıcı adı ve depo adı gerekli.");

        var values = new Dictionary<string, string?>
        {
            [KOwner] = owner, [KRepo] = repo, [KBranch] = branch, [KUrl] = url, [KAuto] = r.AutoPublish ? "1" : "0",
        };
        if (r.Token is not null) values[KToken] = r.Token.Length == 0 ? null : Protect(r.Token.Trim());
        // Hedef değişti: bir sonraki yayın, içerik aynı olsa da gönderilsin
        values[KHash] = null;

        await using var scope = scopes.CreateAsyncScope();
        await WriteAsync(scope.ServiceProvider.GetRequiredService<HanciDbContext>(), values, ct);
        if (r.AutoPublish) MenuChanged();
    }

    // Windows DPAPI (bilgisayara bağlı): veritabanı yedeği başka yere gitse de anahtar açılamaz
    private static string Protect(string token)
    {
        if (!OperatingSystem.IsWindows()) throw new BusinessException("Anahtar saklama yalnızca Windows'ta desteklenir.");
        return Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(token), Entropy, DataProtectionScope.LocalMachine));
    }

    private static string? Unprotect(string? stored)
    {
        if (string.IsNullOrEmpty(stored) || !OperatingSystem.IsWindows()) return null;
        try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(stored), Entropy, DataProtectionScope.LocalMachine)); }
        catch (Exception) { return null; } // yedekten başka bilgisayara taşınmış: anahtar yeniden girilmeli
    }

    // ---------- Sayfa ----------

    public async Task<string> BuildHtmlAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HanciDbContext>();
        var name = await settings.GetAsync(SettingKeys.RestaurantName, ct);

        var categories = await db.Categories.AsNoTracking().Where(c => c.DeletedAt == null && c.IsActive)
            .Select(c => new { c.Id, c.ParentId, c.Name, c.SortOrder }).ToListAsync(ct);
        var products = await db.Products.AsNoTracking().Where(p => p.DeletedAt == null && p.IsActive)
            .OrderBy(p => p.SortOrder).ThenBy(p => p.Name)
            .Select(p => new { p.Id, p.CategoryId, p.Name, p.Description, p.IsSoldOut }).ToListAsync(ct);
        var defaultList = await db.PriceLists.AsNoTracking().Where(l => l.IsDefault && l.DeletedAt == null).Select(l => (Guid?)l.Id).FirstOrDefaultAsync(ct);
        var portions = await db.ProductPortions.AsNoTracking().Where(p => p.DeletedAt == null && p.IsActive)
            .OrderBy(p => p.SortOrder).ThenBy(p => p.Name)
            .Select(p => new { p.Id, p.ProductId, p.Name, Price = p.Prices.Where(x => x.PriceListId == defaultList).Select(x => (decimal?)x.Price).FirstOrDefault() })
            .ToListAsync(ct);
        var combos = await db.ComboComponents.AsNoTracking().OrderBy(c => c.SortOrder)
            .Select(c => new { c.ComboProductId, Product = c.Product!.Name, Portion = c.Portion!.Name, PortionCount = c.Product.Portions.Count(x => x.DeletedAt == null && x.IsActive), c.Quantity })
            .ToListAsync(ct);

        var portionsOf = portions.Where(p => p.Price is not null).GroupBy(p => p.ProductId)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<(string, decimal)>)g.Select(p => (p.Name, p.Price!.Value)).ToList());
        var contentsOf = combos.GroupBy(c => c.ComboProductId).ToDictionary(g => g.Key, g => string.Join(", ", g.Select(c =>
            (c.Quantity != 1 ? c.Quantity.ToString("0.##", CultureInfo.GetCultureInfo("tr-TR")) + " × " : "") +
            c.Product + (c.PortionCount > 1 ? $" ({c.Portion})" : ""))));
        var byCategory = products.GroupBy(p => p.CategoryId).ToDictionary(g => g.Key, g => g.ToList());

        // Ağaç sırası: ana kategori, ardından alt kategorileri ("Ana › Alt"). Üstü pasif/silinmişse altı da görünmez.
        var result = new List<QrMenuCategory>();
        var children = categories.ToLookup(c => c.ParentId);
        void Walk(Guid? parentId, string prefix, int depth)
        {
            if (depth > 5) return;
            foreach (var c in children[parentId].OrderBy(c => c.SortOrder).ThenBy(c => c.Name))
            {
                var title = prefix.Length > 0 ? $"{prefix} › {c.Name}" : c.Name;
                var items = byCategory.GetValueOrDefault(c.Id)?
                    .Where(p => portionsOf.ContainsKey(p.Id))
                    .Select(p => new QrMenuProduct(p.Name, p.Description, portionsOf[p.Id], p.IsSoldOut, contentsOf.GetValueOrDefault(p.Id)))
                    .ToList() ?? [];
                result.Add(new QrMenuCategory(title, items));
                Walk(c.Id, title, depth + 1);
            }
        }
        Walk(null, "", 0);
        return QrMenuPage.Build(new QrMenuModel(name, result));
    }

    // ---------- Yayın ----------

    public async Task<QrMenuPublishResult> PublishAsync(bool force, CancellationToken ct)
    {
        await _publishLock.WaitAsync(ct);
        try
        {
            var startedDirty = Interlocked.Read(ref _dirtySince);
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<HanciDbContext>();
            var v = await ReadAsync(db, ct);
            string owner = v.GetValueOrDefault(KOwner, ""), repo = v.GetValueOrDefault(KRepo, ""), branch = v.GetValueOrDefault(KBranch, "main");
            if (owner.Length == 0 || repo.Length == 0) throw new BusinessException("Önce GitHub kullanıcı adını ve depo adını girip kaydedin.");
            var token = Unprotect(v.GetValueOrDefault(KToken));
            if (token is null)
                throw new BusinessException(string.IsNullOrEmpty(v.GetValueOrDefault(KToken))
                    ? "Erişim anahtarı kayıtlı değil. GitHub'da anahtar oluşturup yapıştırın ve kaydedin."
                    : "Kayıtlı anahtar bu bilgisayarda açılamadı (yedekten taşınmış olabilir). Anahtarı yeniden girin.");

            var html = await BuildHtmlAsync(ct);
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(html)));
            if (!force && hash == v.GetValueOrDefault(KHash))
            {
                Interlocked.CompareExchange(ref _dirtySince, 0, startedDirty);
                return new QrMenuPublishResult(false, true, "Menü son yayından beri değişmedi.");
            }

            string? error = null;
            try { await PutFileAsync(owner, repo, branch, "index.html", html, token, ct); }
            catch (BusinessException ex) { error = ex.Message; }
            catch (HttpRequestException ex) { error = "GitHub'a ulaşılamadı (internet bağlantısını kontrol edin): " + ex.Message; }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested) { error = "GitHub yanıt vermedi (zaman aşımı)."; }

            await WriteAsync(db, error is null
                ? new Dictionary<string, string?> { [KHash] = hash, [KAt] = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture), [KError] = null }
                : new Dictionary<string, string?> { [KError] = error }, ct);
            // Hata da olsa sürekli denemesin; bir sonraki menü değişikliğinde veya elle yeniden denenir
            Interlocked.CompareExchange(ref _dirtySince, 0, startedDirty);
            if (error is not null)
            {
                logger.LogWarning("QR menü yayınlanamadı: {Error}", error);
                throw new BusinessException(error);
            }
            logger.LogInformation("QR menü yayınlandı: {Owner}/{Repo}", owner, repo);
            return new QrMenuPublishResult(true, false, "Menü yayınlandı. Sayfanın güncellenmesi 1-2 dakika sürebilir.");
        }
        finally { _publishLock.Release(); }
    }

    private static async Task PutFileAsync(string owner, string repo, string branch, string path, string content, string token, CancellationToken ct)
    {
        var url = $"https://api.github.com/repos/{owner}/{repo}/contents/{path}";
        for (var attempt = 0; ; attempt++)
        {
            // Dosya varsa GitHub, üzerine yazmak için mevcut sürümün kimliğini (sha) ister
            string? sha = null;
            using (var get = new HttpRequestMessage(HttpMethod.Get, $"{url}?ref={Uri.EscapeDataString(branch)}"))
            {
                get.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                using var res = await Http.SendAsync(get, ct);
                if (res.StatusCode == HttpStatusCode.OK)
                {
                    using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
                    sha = doc.RootElement.TryGetProperty("sha", out var s) ? s.GetString() : null;
                }
                else if (res.StatusCode != HttpStatusCode.NotFound) throw Explain(res.StatusCode);
            }

            using var put = new HttpRequestMessage(HttpMethod.Put, url)
            {
                Content = JsonContent.Create(new Dictionary<string, string?>
                {
                    ["message"] = "Hancı: menü güncellendi",
                    ["content"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(content)),
                    ["branch"] = branch,
                    ["sha"] = sha,
                }),
            };
            put.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var putRes = await Http.SendAsync(put, ct);
            if (putRes.IsSuccessStatusCode) return;
            // Arada başka bir yazma olduysa (sha eskidi) bir kez daha dene
            if (attempt == 0 && putRes.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.UnprocessableEntity) continue;
            throw Explain(putRes.StatusCode);
        }
    }

    private static BusinessException Explain(HttpStatusCode code) => new(code switch
    {
        HttpStatusCode.Unauthorized => "GitHub anahtarı geçersiz veya süresi dolmuş. Yeni anahtar oluşturup girin.",
        HttpStatusCode.Forbidden => "Anahtarın bu depoya yazma izni yok. Anahtarı oluştururken bu depo için \"Contents: Read and write\" izni verin.",
        HttpStatusCode.NotFound => "Depo veya dal bulunamadı. Kullanıcı adını, depo adını, dal adını ve anahtarın bu depoyu görebildiğini kontrol edin.",
        HttpStatusCode.UnprocessableEntity or HttpStatusCode.Conflict => "GitHub dosyayı kabul etmedi; birkaç dakika sonra tekrar deneyin.",
        _ => $"GitHub isteği başarısız (kod {(int)code}).",
    });

    private static HttpClient CreateHttp()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Hanci", "1"));
        http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        http.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
        return http;
    }

    public async Task<bool> AutoPublishEnabledAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var v = await ReadAsync(scope.ServiceProvider.GetRequiredService<HanciDbContext>(), ct);
        return v.GetValueOrDefault(KAuto) == "1";
    }

    public void ClearDirty() => Interlocked.Exchange(ref _dirtySince, 0);
}

/// <summary>Menü değişikliklerini 1 dakika toplayıp QR menüyü yayınlar. Açılışta bir kez kontrol eder (tükendi bilgisi vb.).</summary>
public sealed class QrMenuWorker(QrMenuService qr, ILogger<QrMenuWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        qr.MenuChanged(); // açılışta: içerik aynıysa zaten gönderilmez
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await Task.Delay(TimeSpan.FromSeconds(15), stoppingToken); }
            catch (OperationCanceledException) { return; }
            if (!qr.DueForAutoPublish) continue;
            try
            {
                if (await qr.AutoPublishEnabledAsync(stoppingToken)) await qr.PublishAsync(false, stoppingToken);
                else qr.ClearDirty();
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (BusinessException) { /* PublishAsync hatayı kaydetti; ekranda görünür */ }
            catch (Exception ex) { logger.LogError(ex, "QR menü otomatik yayını başarısız"); qr.ClearDirty(); }
        }
    }
}
