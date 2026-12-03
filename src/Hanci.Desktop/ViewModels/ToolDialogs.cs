using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Hanci.Contracts;
using Hanci.Desktop.Services;

namespace Hanci.Desktop.ViewModels;

// ── Toplu fiyat güncelleme ───────────────────────────────────────

/// <summary>
/// Kategori (veya tüm menü) fiyatlarını yüzde ya da tutar olarak değiştirir.
/// Önce önizleme gösterilir; "Uygula" sadece önizlenen ayarlarla çalışır.
/// </summary>
public sealed partial class BulkPriceDialogViewModel : DialogViewModel
{
    private static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");
    private readonly ShellViewModel _shell;
    private BulkPriceRequest? _previewed;

    public BulkPriceDialogViewModel(ShellViewModel shell, IEnumerable<Option<Guid?>> categories, IEnumerable<Option<Guid>> priceLists, Guid? category, Guid? priceList)
    {
        _shell = shell;
        Title = "Toplu Fiyat Güncelleme";
        Categories = [new(null, "(tüm menü)"), .. categories];
        PriceLists = [.. priceLists];
        CategoryId = category;
        PriceListId = priceList ?? PriceLists.FirstOrDefault()?.Value ?? Guid.Empty;
    }

    public List<Option<Guid?>> Categories { get; }
    public List<Option<Guid>> PriceLists { get; }
    public List<Option<decimal>> RoundOptions { get; } = [new(0, "Yuvarlama yok"), new(0.5m, "0,50 ₺"), new(1, "1 ₺"), new(5, "5 ₺"), new(10, "10 ₺")];

    [ObservableProperty] public partial Guid? CategoryId { get; set; }
    [ObservableProperty] public partial Guid PriceListId { get; set; }
    [ObservableProperty] public partial bool IsPercent { get; set; } = true;
    [ObservableProperty] public partial string ValueText { get; set; } = "10";
    [ObservableProperty] public partial decimal RoundTo { get; set; } = 1;
    [ObservableProperty] public partial string? Summary { get; set; }
    [ObservableProperty] public partial string? Error { get; set; }
    public ObservableCollection<BulkPriceLine> Lines { get; } = [];
    public bool CanApply => _previewed is not null && _previewed == BuildRequest(apply: false);

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName is nameof(CategoryId) or nameof(PriceListId) or nameof(IsPercent) or nameof(ValueText) or nameof(RoundTo))
            base.OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs(nameof(CanApply)));
    }

    private BulkPriceRequest? BuildRequest(bool apply)
    {
        var text = ValueText.Replace("%", "").Replace("₺", "").Trim();
        if (!decimal.TryParse(text, NumberStyles.Number, Tr, out var value)) return null;
        return new BulkPriceRequest(CategoryId, PriceListId, IsPercent ? BulkPriceModeDto.Percent : BulkPriceModeDto.Amount, value, RoundTo, apply);
    }

    [RelayCommand]
    private Task PreviewAsync() => _shell.RunAsync(async () =>
    {
        Error = null;
        if (BuildRequest(false) is not { } request || request.Value == 0) { Error = "Değişim miktarını yazın (örn. 10 veya -5)."; return; }
        var result = await _shell.Session.Api.PostAsync<BulkPriceResult>("/api/admin/menu/bulk-price", request);
        Lines.Clear();
        foreach (var l in result.Lines) Lines.Add(l);
        Summary = result.Count == 0 ? "Bu seçimde fiyatı olan ürün yok."
            : $"{result.Count} fiyat değişecek. Kontrol edip \"Uygula\"ya basın.";
        _previewed = result.Count == 0 ? null : request;
        OnPropertyChanged(nameof(CanApply));
    });

    [RelayCommand]
    private Task ApplyAsync() => _shell.RunAsync(async () =>
    {
        if (!CanApply || _previewed is null) { Error = "Önce önizleyin."; return; }
        var result = await _shell.Session.Api.PostAsync<BulkPriceResult>("/api/admin/menu/bulk-price", _previewed with { Apply = true });
        _shell.Toast($"{result.Count} fiyat güncellendi.");
        Close(true);
    });
}

// ── Excel'den menü içe aktarma ───────────────────────────────────

/// <summary>Excel (.xlsx) veya CSV dosyasından kategori, ürün, porsiyon ve fiyat alır. Önce önizleme, sonra kayıt.</summary>
public sealed partial class MenuImportDialogViewModel : DialogViewModel
{
    private readonly ShellViewModel _shell;
    private List<MenuImportRow>? _rows;
    private List<string> _fileWarnings = [];

    public MenuImportDialogViewModel(ShellViewModel shell, IEnumerable<Option<Guid>> priceLists, Guid? priceList)
    {
        _shell = shell;
        Title = "Excel'den Menü Al";
        PriceLists = [.. priceLists];
        PriceListId = priceList ?? PriceLists.FirstOrDefault()?.Value ?? Guid.Empty;
    }

    public List<Option<Guid>> PriceLists { get; }
    [ObservableProperty] public partial Guid PriceListId { get; set; }
    [ObservableProperty] public partial string? FileName { get; set; }
    [ObservableProperty] public partial string? Summary { get; set; }
    [ObservableProperty] public partial bool CanApply { get; set; }
    public ObservableCollection<string> Warnings { get; } = [];

    partial void OnPriceListIdChanged(Guid value) => CanApply = false;

    [RelayCommand]
    private async Task SaveTemplateAsync()
    {
        var dialog = new Microsoft.Win32.SaveFileDialog { FileName = "hanci-menu-sablonu.csv", Filter = "Excel ile açılır CSV (*.csv)|*.csv" };
        if (dialog.ShowDialog() != true) return;
        try
        {
            await System.IO.File.WriteAllTextAsync(dialog.FileName, MenuFile.Template, new System.Text.UTF8Encoding(true));
            _shell.Toast("Şablon kaydedildi. Excel'de doldurup .xlsx veya .csv olarak kaydedin.");
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            await _shell.ShowMessageAsync("Şablon", $"Dosya yazılamadı: {ex.Message}");
        }
    }

    [RelayCommand]
    private async Task PickFileAsync()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "Excel veya CSV (*.xlsx;*.csv)|*.xlsx;*.csv" };
        if (dialog.ShowDialog() != true) return;
        try
        {
            var (rows, warnings) = MenuFile.Read(dialog.FileName);
            _rows = rows;
            _fileWarnings = warnings;
            FileName = System.IO.Path.GetFileName(dialog.FileName);
        }
        catch (Exception ex) when (ex is System.IO.IOException or System.IO.InvalidDataException or System.Xml.XmlException or UnauthorizedAccessException)
        {
            _rows = null;
            await _shell.ShowMessageAsync("Dosya okunamadı", $"{ex.Message}\n\nDosya Excel'de açıksa kapatıp tekrar deneyin.");
            return;
        }
        await PreviewAsync();
    }

    [RelayCommand]
    private Task PreviewAsync() => Run(apply: false);

    [RelayCommand]
    private Task ApplyAsync() => Run(apply: true);

    private Task Run(bool apply) => _shell.RunAsync(async () =>
    {
        if (_rows is null) { Summary = "Önce dosya seçin."; return; }
        if (_rows.Count == 0) { Summary = "Dosyada ürün satırı bulunamadı."; return; }
        var result = await _shell.Session.Api.PostAsync<MenuImportResult>("/api/admin/menu/import", new MenuImportRequest(_rows, PriceListId, apply));
        Warnings.Clear();
        foreach (var w in _fileWarnings.Concat(result.Warnings)) Warnings.Add(w);
        var counts = $"{result.NewCategories} yeni kategori, {result.NewProducts} yeni ürün, {result.NewPortions} yeni porsiyon, {result.PriceChanges} fiyat değişikliği, {result.Unchanged} değişmeyen";
        if (apply)
        {
            _shell.Toast($"Menü alındı: {counts}.", seconds: 8);
            Close(true);
            return;
        }
        Summary = $"{_rows.Count} satır okundu: {counts}.";
        CanApply = result.NewCategories + result.NewProducts + result.NewPortions + result.PriceChanges > 0;
    });
}

/// <summary>Menü dosyası okuyucu: .xlsx (ek kütüphane olmadan, ilk sayfa) ve .csv (; veya , ayraçlı).</summary>
public static class MenuFile
{
    public const string Template =
        "Kategori;Ürün;Porsiyon;Fiyat;KDV;Hazırlık Yeri;Açıklama\r\n" +
        "Çorbalar;Mercimek Çorbası;Normal;90;10;Mutfak;Limon ve ekmekle\r\n" +
        "Izgaralar;Adana Kebap;Normal;320;10;Mutfak;\r\n" +
        "Izgaralar;Adana Kebap;1,5 Porsiyon;450;10;Mutfak;\r\n" +
        "İçecekler;Ayran;;35;10;Bar;\r\n";

    private static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");

    public static (List<MenuImportRow> Rows, List<string> Warnings) Read(string path)
    {
        var table = path.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase) ? ReadXlsx(path) : ReadCsv(path);
        return ToRows(table);
    }

    private static string Key(string header) => header.Trim().ToLower(Tr)
        .Replace('ı', 'i').Replace('ü', 'u').Replace('ö', 'o').Replace('ç', 'c').Replace('ş', 's').Replace('ğ', 'g');

    internal static (List<MenuImportRow>, List<string>) ToRows(List<string[]> table)
    {
        var rows = new List<MenuImportRow>();
        var warnings = new List<string>();
        if (table.Count == 0) return (rows, warnings);

        // Başlık satırı varsa sütunlar adından bulunur; yoksa şablondaki sıra varsayılır.
        int cat = 0, prod = 1, portion = 2, price = 3, vat = 4, station = 5, desc = 6, start = 0;
        var header = table[0].Select(Key).ToArray();
        int Find(params string[] names) => Array.FindIndex(header, h => names.Any(n => h.StartsWith(n, StringComparison.Ordinal)));
        if (Find("kategori") >= 0 && Find("fiyat") >= 0)
        {
            cat = Find("kategori"); prod = Find("urun", "ad"); portion = Find("porsiyon"); price = Find("fiyat");
            vat = Find("kdv"); station = Find("hazirl", "istasyon", "mutfak/bar"); desc = Find("aciklama");
            start = 1;
            if (prod < 0) { warnings.Add("\"Ürün\" sütunu bulunamadı."); return (rows, warnings); }
        }

        string Cell(string[] r, int i) => i >= 0 && i < r.Length ? r[i].Trim() : "";
        for (var n = start; n < table.Count; n++)
        {
            var r = table[n];
            if (r.All(string.IsNullOrWhiteSpace)) continue;
            var rowNo = n + 1;
            if (!TryMoney(Cell(r, price), out var p))
            {
                warnings.Add($"Satır {rowNo}: fiyat okunamadı (\"{Cell(r, price)}\"), atlandı.");
                continue;
            }
            decimal? v = TryMoney(Cell(r, vat).Replace("%", ""), out var vv) ? vv : null;
            rows.Add(new MenuImportRow(rowNo, Cell(r, cat), Cell(r, prod), NullIfEmpty(Cell(r, portion)), p, v,
                NullIfEmpty(Cell(r, station)), NullIfEmpty(Cell(r, desc))));
        }
        return (rows, warnings);
    }

    private static string? NullIfEmpty(string s) => s.Length == 0 ? null : s;

    /// <summary>"1.250,50", "1250,5", "1250.5", "₺90" hepsi okunur.</summary>
    internal static bool TryMoney(string text, out decimal value)
    {
        value = 0;
        var s = text.Replace("₺", "").Replace("TL", "", StringComparison.OrdinalIgnoreCase).Replace(" ", "").Trim();
        if (s.Length == 0) return false;
        if (s.Contains(',')) return decimal.TryParse(s, NumberStyles.Number, Tr, out value);
        // Excel sayıları "145.5" gibi gelir; "1.250" binlik ayraçlı da olabilir
        if (s.Count(c => c == '.') == 1 && s.Split('.')[1].Length != 3)
            return decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out value);
        return decimal.TryParse(s, NumberStyles.Number, Tr, out value);
    }

    private static List<string[]> ReadCsv(string path)
    {
        var lines = System.IO.File.ReadAllLines(path, System.Text.Encoding.UTF8);
        var sep = lines.FirstOrDefault(l => l.Length > 0) is { } first && first.Count(c => c == ';') >= first.Count(c => c == ',') ? ';' : ',';
        return lines.Select(l => SplitCsv(l, sep)).ToList();
    }

    private static string[] SplitCsv(string line, char sep)
    {
        var cells = new List<string>();
        var sb = new System.Text.StringBuilder();
        var quoted = false;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (quoted)
            {
                if (c == '"' && i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; }
                else if (c == '"') quoted = false;
                else sb.Append(c);
            }
            else if (c == '"') quoted = true;
            else if (c == sep) { cells.Add(sb.ToString()); sb.Clear(); }
            else sb.Append(c);
        }
        cells.Add(sb.ToString());
        return [.. cells];
    }

    private static List<string[]> ReadXlsx(string path)
    {
        using var zip = System.IO.Compression.ZipFile.OpenRead(path);
        System.Xml.Linq.XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        var shared = new List<string>();
        if (zip.GetEntry("xl/sharedStrings.xml") is { } ss)
        {
            using var s = ss.Open();
            shared.AddRange(System.Xml.Linq.XDocument.Load(s).Root!.Elements(ns + "si")
                .Select(si => string.Concat(si.Descendants(ns + "t").Select(t => t.Value))));
        }
        var sheet = zip.GetEntry("xl/worksheets/sheet1.xml")
            ?? zip.Entries.Where(e => e.FullName.StartsWith("xl/worksheets/", StringComparison.Ordinal) && e.FullName.EndsWith(".xml", StringComparison.Ordinal))
                .OrderBy(e => e.FullName, StringComparer.Ordinal).FirstOrDefault()
            ?? throw new System.IO.InvalidDataException("Excel dosyasında sayfa bulunamadı.");
        using var stream = sheet.Open();
        var rows = new List<string[]>();
        foreach (var row in System.Xml.Linq.XDocument.Load(stream).Descendants(ns + "row"))
        {
            var cells = new SortedDictionary<int, string>();
            var next = 0;
            foreach (var c in row.Elements(ns + "c"))
            {
                var col = ColumnIndex((string?)c.Attribute("r")) ?? next;
                next = col + 1;
                var type = (string?)c.Attribute("t");
                var v = (string?)c.Element(ns + "v");
                cells[col] = type switch
                {
                    "s" when int.TryParse(v, out var i) && i < shared.Count => shared[i],
                    "inlineStr" => string.Concat(c.Descendants(ns + "t").Select(t => t.Value)),
                    _ => v ?? "",
                };
            }
            var rowNo = (int?)row.Attribute("r") ?? rows.Count + 1;
            while (rows.Count < rowNo - 1) rows.Add([]); // boş satırlar: satır numaraları Excel'le aynı kalsın
            rows.Add(cells.Count == 0 ? [] : Enumerable.Range(0, cells.Keys.Max() + 1).Select(i => cells.GetValueOrDefault(i, "")).ToArray());
        }
        return rows;
    }

    private static int? ColumnIndex(string? reference)
    {
        if (string.IsNullOrEmpty(reference)) return null;
        var n = 0;
        foreach (var ch in reference.TakeWhile(char.IsLetter)) n = n * 26 + (char.ToUpperInvariant(ch) - 'A' + 1);
        return n == 0 ? null : n - 1;
    }
}

// ── Müşteri cari hesabı ve puanı ─────────────────────────────────

/// <summary>Veresiye bakiyesi, limit, tahsilat, elle düzeltme ve hareket listesi.</summary>
public sealed partial class CustomerAccountDialogViewModel : DialogViewModel
{
    private readonly ShellViewModel _shell;
    private ApiClient Api => _shell.Session.Api;

    private CustomerAccountDialogViewModel(ShellViewModel shell, CustomerAccountDto account)
    {
        _shell = shell;
        Account = account;
        Title = $"Hesap: {account.Name}";
    }

    public static async Task ShowAsync(ShellViewModel shell, Guid customerId)
    {
        CustomerAccountDto? account = null;
        if (!await shell.RunAsync(async () => account = await shell.Session.Api.GetAsync<CustomerAccountDto>($"/api/customers/{customerId}/account"))) return;
        await shell.ShowAsync<object>(new CustomerAccountDialogViewModel(shell, account!));
    }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Rows), nameof(PhoneText), nameof(AvailableText))]
    public partial CustomerAccountDto Account { get; set; }

    public string PhoneText => Account.Phone.Length == 10 ? "0" + Account.Phone : Account.Phone;
    public string AvailableText => Account.CreditLimit <= 0 ? "Veresiye limiti yok (veresiye kapalı)"
        : $"Limit {Account.CreditLimit:N2} ₺ · kullanılabilir {Math.Max(0, Account.CreditLimit - Account.AccountBalance):N2} ₺";
    public bool CanManage => _shell.Session.Can(Permissions.ManageCustomerAccounts);

    public IEnumerable<AccountRow> Rows => Account.Transactions.Select(t => new AccountRow(t));

    [RelayCommand]
    private Task CollectAsync() => _shell.RunAsync(async () =>
    {
        if (Account.AccountBalance <= 0) { _shell.Toast("Müşterinin borcu yok."); return; }
        var methods = (await Api.GetAsync<List<AdminPaymentMethod>>("/api/payment-methods"))
            .Where(m => m.Kind is PaymentKindDto.Cash or PaymentKindDto.Card).ToList();
        if (methods.Count == 0) { await _shell.ShowMessageAsync("Tahsilat", "Nakit veya kart ödeme tipi tanımlı değil."); return; }
        var amount = await _shell.ShowAsync<decimal?>(new NumberDialogViewModel("Tahsilat", $"Borç: {Account.AccountBalance:N2} ₺. Alınan tutar:", Account.AccountBalance, true));
        if (amount is not { } a || a <= 0) return;
        var methodId = methods.Count == 1 ? methods[0].Id
            : await _shell.ShowAsync<Guid?>(new ChoiceDialogViewModel("Nasıl ödendi?", methods.Select(m => new Choice(m.Name, m.Id))));
        if (methodId is not { } mid) return;
        Account = await Api.PostAsync<CustomerAccountDto>($"/api/customers/{Account.CustomerId}/collect", new CollectionRequest(a, mid, null));
        _shell.Toast($"{a:N2} ₺ tahsil edildi. Kalan borç: {Account.AccountBalance:N2} ₺");
    });

    [RelayCommand]
    private Task SetLimitAsync() => _shell.RunAsync(async () =>
    {
        var limit = await _shell.ShowAsync<decimal?>(new NumberDialogViewModel("Veresiye Limiti", "En fazla ne kadar borçlanabilir? (0 = veresiye kapalı)", Account.CreditLimit, true, [0, 500, 1000, 2500, 5000]));
        if (limit is not { } l) return;
        Account = await Api.PostAsync<CustomerAccountDto>($"/api/customers/{Account.CustomerId}/credit-limit", new CreditLimitRequest(l));
        _shell.Toast("Limit kaydedildi.");
    });

    [RelayCommand]
    private Task AdjustAsync() => _shell.RunAsync(async () =>
    {
        var kind = await _shell.ShowAsync<string>(new ChoiceDialogViewModel("Elle Düzeltme",
        [
            new("Borç ekle", "debt+", "Eski veresiye defterinden aktarma"), new("Borç düş", "debt-", "Hatalı kayıt, silinen borç"),
            new("Puan ekle", "pts+"), new("Puan düş", "pts-"),
        ]));
        if (kind is null) return;
        var amount = await _shell.ShowAsync<decimal?>(new NumberDialogViewModel("Elle Düzeltme", "Tutar / puan", null, true));
        if (amount is not { } a || a <= 0) return;
        var note = await _shell.ShowAsync<string>(new TextDialogViewModel("Elle Düzeltme", "Açıklama (kayıtta görünür)", ["Eski defterden aktarma", "Hatalı kayıt düzeltme", "Hediye puan"]));
        if (note is null) return;
        var ledger = kind.StartsWith("pts", StringComparison.Ordinal) ? CustomerLedgerDto.Points : CustomerLedgerDto.Account;
        Account = await Api.PostAsync<CustomerAccountDto>($"/api/customers/{Account.CustomerId}/adjust",
            new AccountAdjustmentRequest(ledger, kind.EndsWith('-') ? -a : a, note));
        _shell.Toast("Düzeltme kaydedildi.");
    });

    [RelayCommand] private void CloseDialog() => Close(new object());
}

public sealed class AccountRow(CustomerTransactionDto t)
{
    public DateTimeOffset At => t.CreatedAt;
    public string Kind => (t.Ledger, t.Type) switch
    {
        (_, CustomerTransactionTypeDto.Sale) => "Veresiye satış",
        (_, CustomerTransactionTypeDto.Collection) => "Tahsilat",
        (_, CustomerTransactionTypeDto.PointsEarned) => "Puan kazandı",
        (_, CustomerTransactionTypeDto.PointsSpent) => "Puanla ödedi",
        (CustomerLedgerDto.Points, CustomerTransactionTypeDto.Reversal) => "Puan iptali",
        (_, CustomerTransactionTypeDto.Reversal) => "İptal",
        (CustomerLedgerDto.Points, _) => "Puan düzeltme",
        _ => "Borç düzeltme",
    };
    public string AmountText => t.Ledger == CustomerLedgerDto.Points
        ? $"{(t.Amount > 0 ? "+" : "")}{t.Amount:N2} puan"
        : $"{(t.Amount > 0 ? "+" : "")}{t.Amount:N2} ₺";
    public bool IsPositive => t.Amount > 0;
    public string Detail => string.Join(" · ", new[]
    {
        t.CheckNo is { } n ? $"Adisyon #{n}" : null, t.MethodName, t.Note, t.UserName,
    }.Where(s => !string.IsNullOrWhiteSpace(s)));
}
