namespace Catalog.Core;

// ------------------------------------------------------------------------------------------------
// Hợp đồng giữa pipeline và "bộ não" AI. Có 2 bản cài đặt:
//   - HeuristicCatalogAi (Core): phân loại bằng luật, không cần key — để test toàn luồng.
//   - LlmCatalogAi (Catalog.Agents): 5 agent gọi LLM qua endpoint chuẩn OpenAI.
// DTO dùng tên snake_case khi (de)serialize để khớp tham số tool của LLM.
// ------------------------------------------------------------------------------------------------

public sealed class AiUsage
{
    readonly object _lock = new();
    public int Calls { get; private set; }
    public long PromptTokens { get; private set; }
    public long CompletionTokens { get; private set; }

    public void Add(int prompt, int completion)
    {
        lock (_lock) { Calls++; PromptTokens += prompt; CompletionTokens += completion; }
    }
}

public sealed class AiContext
{
    public Action<string> Log { get; init; } = _ => { };
    public AiUsage Usage { get; } = new();
    public CancellationToken Ct { get; init; }
    /// <summary>Quy tắc riêng của doanh nghiệp (Prompts/rules/{mst}.md) — ghép vào input của các agent, ưu tiên hơn quy tắc chung.</summary>
    public string? CompanyRules { get; init; }
    /// <summary>Thói quen chỉnh sửa của người dùng (PreferenceDigest) — chèn vào prompt mọi agent.</summary>
    public string? Preferences { get; init; }
    /// <summary>Bằng chứng thói quen riêng cho 1 nhóm mặt hàng (Zero-Mem: chỉ những dòng liên quan) — Agent 2 / Agent 3 dùng thay Preferences.</summary>
    public Func<IReadOnlyList<ItemGroup>, string?>? PreferencesFor { get; init; }
}

public sealed class CategoryDef
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string? ParentId { get; set; }
    public string? Description { get; set; }
    public string? ItemTypeHint { get; set; }
}

public sealed class CategorySkeleton
{
    public string BusinessSummary { get; set; } = "";
    public string MainItemType { get; set; } = "";
    public List<CategoryDef> Categories { get; set; } = new();
}

public sealed class ItemClassification
{
    public string Id { get; set; } = "";
    public bool IsProduct { get; set; } = true;
    public string CanonicalName { get; set; } = "";
    public string CategoryId { get; set; } = "";
    public string ItemType { get; set; } = "";
    public Dictionary<string, string?>? Attributes { get; set; }
    public double Confidence { get; set; }
    public string? Note { get; set; }
}

public sealed class NewCategoryProposal
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string? ParentId { get; set; }
    public string? Reason { get; set; }
}

public sealed class ClassificationBatch
{
    public List<ItemClassification> Items { get; set; } = new();
    public List<NewCategoryProposal> NewCategories { get; set; } = new();
}

public sealed class DedupeItem
{
    public ItemGroup Group { get; set; } = new();
    public ItemClassification Classification { get; set; } = new();
}

public sealed class DedupeCluster
{
    public string Id { get; set; } = "";
    public List<DedupeItem> Items { get; set; } = new();
}

public sealed class MergeDecision
{
    public string KeepId { get; set; } = "";
    public List<string> MergeIds { get; set; } = new();
    public string? Reason { get; set; }
}

public sealed class CategoryStat
{
    public string Id { get; set; } = "";
    public string? ParentId { get; set; }
    public string Name { get; set; } = "";
    public int Products { get; set; }
    public List<string> Samples { get; set; } = new();
}

public sealed class TaxonomyChange
{
    /// <summary>rename | merge | move</summary>
    public string Op { get; set; } = "";
    public string CategoryId { get; set; } = "";
    public string? NewName { get; set; }
    public string? TargetId { get; set; }
    public string? NewParentId { get; set; }
    public string? Reason { get; set; }
}

public sealed class PartnerClassification
{
    public string Key { get; set; } = "";
    public string Segment { get; set; } = "";
    public string? Industry { get; set; }
    public double Confidence { get; set; }
}

public interface ICatalogAi
{
    string Name { get; }
    Task<CategorySkeleton> BuildSkeletonAsync(CompanyProfile company, IReadOnlyList<ItemGroup> topItems, AiContext ctx);
    Task<ClassificationBatch> ClassifyAsync(CategorySkeleton skeleton, IReadOnlyList<ItemGroup> batch, AiContext ctx);
    Task<List<MergeDecision>> DedupeAsync(IReadOnlyList<DedupeCluster> clusters, AiContext ctx);
    Task<List<TaxonomyChange>> ReviewAsync(CategorySkeleton skeleton, IReadOnlyList<CategoryStat> tree, AiContext ctx);
    Task<List<PartnerClassification>> ClassifyPartnersAsync(CompanyProfile company, IReadOnlyList<Partner> partners, AiContext ctx);
}

public static class PartnerSegments
{
    public static readonly string[] All =
        { "doanh_nghiep", "chi_nhanh_dn", "ho_kinh_doanh", "co_quan_nha_nuoc", "don_vi_su_nghiep", "to_chuc_khac", "ca_nhan", "khong_ro" };

    public static string Label(string? s) => s switch
    {
        "doanh_nghiep" => "Doanh nghiệp",
        "chi_nhanh_dn" => "Chi nhánh doanh nghiệp",
        "ho_kinh_doanh" => "Hộ kinh doanh",
        "co_quan_nha_nuoc" => "Cơ quan nhà nước",
        "don_vi_su_nghiep" => "Đơn vị sự nghiệp",
        "to_chuc_khac" => "Tổ chức khác",
        "ca_nhan" => "Cá nhân",
        _ => "Chưa rõ",
    };
}
