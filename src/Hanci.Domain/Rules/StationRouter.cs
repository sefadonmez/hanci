using Hanci.Domain.Entities;

namespace Hanci.Domain.Rules;

/// <summary>
/// Bir ürünün hangi hazırlama yerine (Mutfak, Bar...) gideceğini bulur:
/// önce ürünün kendi ayarı, yoksa kategorisi, yoksa üst kategorileri. Hiçbiri yoksa hiçbir yere gitmez (su, ekmek).
/// </summary>
public static class StationRouter
{
    public static Guid? Resolve(Product product, IReadOnlyDictionary<Guid, Category> categories)
    {
        if (product.PreparationStationId is { } own) return own;

        var visited = new HashSet<Guid>();
        Guid? categoryId = product.CategoryId;
        while (categoryId is { } id && visited.Add(id) && categories.TryGetValue(id, out var category))
        {
            if (category.PreparationStationId is { } station) return station;
            categoryId = category.ParentId;
        }
        return null;
    }
}
