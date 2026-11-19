namespace Catalog.Core;

/// <summary>Xác định loại dòng hàng khi nguồn không gửi cờ (itemPromo/isDscnItem/isNoteItem).</summary>
public static class LineClassifier
{
    public static void Apply(InvoiceHeader h)
    {
        foreach (var l in h.Lines)
        {
            if (l.KindFromSource && l.Kind is LineKind.Note or LineKind.Discount) continue;
            if (h.IsAdjustment) { l.Kind = LineKind.Adjust; continue; }
            if (l.KindFromSource) continue;
            l.Kind = Guess(l);
        }
    }

    public static LineKind Guess(InvoiceLine l)
    {
        var name = TextNormalizer.Basic(l.ItemName).ToLowerInvariant();
        if (name.Length == 0) return LineKind.Note;
        bool zero = l.UnitPriceVnd == 0 && l.AmountVnd == 0;
        if (l.AmountVnd < 0 || name.StartsWith("chiết khấu") || name.StartsWith("giảm giá") || name.StartsWith("giảm trừ"))
            return LineKind.Discount;
        if (TextNormalizer.HasPromoMarker(l.ItemName)) return LineKind.Promo;
        if (zero && l.Quantity > 0) return LineKind.Promo;
        if (zero) return LineKind.Note;
        return LineKind.Goods;
    }
}

public sealed class FilterResult
{
    public List<InvoiceHeader> Valid { get; set; } = new();
    public int Cancelled { get; set; }
    public int Replaced { get; set; }
    public int Adjustments { get; set; }
}

/// <summary>Bỏ hóa đơn hủy, hóa đơn đã bị thay thế; đánh dấu dòng của hóa đơn điều chỉnh.</summary>
public static class InvoiceFilter
{
    public static FilterResult Apply(IEnumerable<InvoiceHeader> all)
    {
        var list = all.ToList();
        var r = new FilterResult();
        var replaced = list.Where(h => h.Option == 4 && !string.IsNullOrEmpty(h.ReplacesKey))
                           .Select(h => h.ReplacesKey!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var h in list)
        {
            if (h.Cancelled) { r.Cancelled++; continue; }
            if (replaced.Contains(h.Key)) { r.Replaced++; continue; }
            if (!seen.Add(h.Direction + "|" + h.Key)) continue;          // trùng giữa các cửa sổ ngày
            if (h.IsAdjustment) r.Adjustments++;
            LineClassifier.Apply(h);
            r.Valid.Add(h);
        }
        return r;
    }
}

public sealed class GroupingResult
{
    public List<ItemGroup> Groups { get; set; } = new();
    public List<LineRef> Refs { get; set; } = new();
    public int TotalLines { get; set; }
    public int ExcludedLines { get; set; }
}

/// <summary>
/// Gom các dòng hàng thành nhóm mặt hàng duy nhất (tên sạch + ĐVT) kèm thống kê.
/// Đây là bước giảm dữ liệu chính: hàng nghìn dòng → vài trăm nhóm gửi AI.
/// </summary>
public static class ItemGrouper
{
    sealed class Acc
    {
        public string NameKey = "", Unit = "";
        public Dictionary<string, int> Display = new();
        public Dictionary<string, int> Raw = new();
        public HashSet<string> Codes = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> Invoices = new(), Partners = new();
        public List<decimal> Prices = new();
        public HashSet<decimal> Vat = new();
        public bool Sold, Purchased;
        public int Lines, Promo;
        public decimal Qty, Amount;
        public DateOnly First = DateOnly.MaxValue, Last = DateOnly.MinValue;
        public List<(string partner, Direction dir, decimal amount)> Refs = new();

        public void Merge(Acc o)
        {
            foreach (var kv in o.Display) Display[kv.Key] = Display.GetValueOrDefault(kv.Key) + kv.Value;
            foreach (var kv in o.Raw) Raw[kv.Key] = Raw.GetValueOrDefault(kv.Key) + kv.Value;
            Codes.UnionWith(o.Codes); Invoices.UnionWith(o.Invoices); Partners.UnionWith(o.Partners);
            Prices.AddRange(o.Prices); Vat.UnionWith(o.Vat);
            Sold |= o.Sold; Purchased |= o.Purchased; Lines += o.Lines; Promo += o.Promo; Qty += o.Qty; Amount += o.Amount;
            if (o.First < First) First = o.First;
            if (o.Last > Last) Last = o.Last;
            Refs.AddRange(o.Refs);
        }
    }

    public static GroupingResult Group(IReadOnlyList<InvoiceHeader> invoices)
    {
        var res = new GroupingResult();
        var acc = new Dictionary<string, Acc>();
        foreach (var h in invoices)
        {
            var partner = PartnerBuilder.KeyFor(h);
            foreach (var l in h.Lines)
            {
                res.TotalLines++;
                if (l.Kind is not (LineKind.Goods or LineKind.Promo)) { res.ExcludedLines++; continue; }
                var nameKey = TextNormalizer.Key(l.ItemName);
                if (nameKey.Length == 0) { res.ExcludedLines++; continue; }
                var unit = TextNormalizer.NormalizeUnit(l.Unit);
                var key = nameKey + "|" + unit;
                if (!acc.TryGetValue(key, out var a)) acc[key] = a = new Acc { NameKey = nameKey, Unit = unit };

                var display = TextNormalizer.CleanDisplay(l.ItemName);
                a.Display[display] = a.Display.GetValueOrDefault(display) + 1;
                var raw = TextNormalizer.Basic(l.ItemName);
                a.Raw[raw] = a.Raw.GetValueOrDefault(raw) + 1;
                if (!string.IsNullOrWhiteSpace(l.ItemCode)) a.Codes.Add(l.ItemCode.Trim());
                a.Invoices.Add(h.Direction + "|" + h.Key);
                a.Partners.Add(partner);
                if (l.Kind == LineKind.Promo) a.Promo++;
                else if (l.UnitPriceVnd > 0) a.Prices.Add(l.UnitPriceVnd);
                if (l.VatRate.HasValue) a.Vat.Add(l.VatRate.Value);
                if (h.Direction == Direction.Out) a.Sold = true; else a.Purchased = true;
                a.Lines++; a.Qty += l.Quantity; a.Amount += l.AmountVnd;
                if (h.Date < a.First) a.First = h.Date;
                if (h.Date > a.Last) a.Last = h.Date;
                a.Refs.Add((partner, h.Direction, l.AmountVnd));
            }
        }

        // Cùng tên nhưng 1 bên bỏ trống ĐVT → gộp vào nhóm có ĐVT (nếu chỉ có đúng 1 nhóm như vậy).
        foreach (var empty in acc.Values.Where(a => a.Unit.Length == 0).ToList())
        {
            var withUnit = acc.Values.Where(a => a.NameKey == empty.NameKey && a.Unit.Length > 0).ToList();
            if (withUnit.Count != 1) continue;
            withUnit[0].Merge(empty);
            acc.Remove(empty.NameKey + "|");
        }

        int i = 0;
        foreach (var a in acc.Values.OrderByDescending(a => a.Amount).ThenByDescending(a => a.Lines))
        {
            var id = "i" + (++i).ToString("000");
            var g = new ItemGroup
            {
                Id = id,
                Key = a.NameKey + "|" + a.Unit,
                DisplayName = a.Display.OrderByDescending(kv => kv.Value).First().Key,
                Unit = a.Unit,
                Codes = a.Codes.OrderBy(c => c).ToList(),
                Variants = a.Raw.OrderByDescending(kv => kv.Value).Take(8)
                                .Select(kv => new NameVariant { Name = kv.Key, Count = kv.Value }).ToList(),
                Sold = a.Sold,
                Purchased = a.Purchased,
                LineCount = a.Lines,
                InvoiceCount = a.Invoices.Count,
                PromoCount = a.Promo,
                PartnerCount = a.Partners.Count,
                TotalQty = a.Qty,
                TotalAmountVnd = a.Amount,
                MinPrice = a.Prices.Count > 0 ? a.Prices.Min() : 0,
                MaxPrice = a.Prices.Count > 0 ? a.Prices.Max() : 0,
                AvgPrice = a.Prices.Count > 0 ? Math.Round(a.Prices.Average(), 0) : 0,
                VatRates = a.Vat.OrderBy(v => v).ToList(),
                FirstDate = a.First,
                LastDate = a.Last,
            };
            res.Groups.Add(g);
            res.Refs.AddRange(a.Refs.Select(r => new LineRef { GroupId = id, PartnerKey = r.partner, Direction = r.dir, AmountVnd = r.amount }));
        }
        return res;
    }
}
