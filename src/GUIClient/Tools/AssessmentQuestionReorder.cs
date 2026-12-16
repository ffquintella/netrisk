using System.Collections.Generic;
using System.Linq;

namespace GUIClient.Tools;

/// <summary>A question that sits at a page and a position on that page.</summary>
public interface IPlacedQuestion
{
    int Page { get; set; }
    int Order { get; set; }
}

/// <summary>
/// The rule behind the builder's up/down buttons. A question swaps with its neighbour on the same page; at the first
/// or last place of a page it crosses to the adjacent page (last place of the previous one, first place of the next)
/// instead of doing nothing, which is what made the buttons look dead.
/// </summary>
public static class AssessmentQuestionReorder
{
    /// <summary>Moves <paramref name="item"/> one step and renumbers the pages touched. Returns the questions whose page or order changed.</summary>
    public static IReadOnlyList<T> Move<T>(IEnumerable<T> all, T item, int direction) where T : class, IPlacedQuestion
    {
        var changed = new List<T>();
        var sorted = all.OrderBy(q => q.Page).ThenBy(q => q.Order).ToList();
        if (direction == 0 || !sorted.Contains(item)) return changed;

        var before = sorted.ToDictionary(q => q, q => (q.Page, q.Order));
        var samePage = sorted.Where(q => q.Page == item.Page).ToList();
        var idx = samePage.IndexOf(item);
        var target = idx + direction;

        if (target >= 0 && target < samePage.Count)
        {
            (samePage[idx], samePage[target]) = (samePage[target], samePage[idx]);
            Renumber(samePage);
        }
        else
        {
            var neighbourPage = direction < 0
                ? sorted.Where(q => q.Page < item.Page).Select(q => q.Page).DefaultIfEmpty(0).Max()
                : sorted.Where(q => q.Page > item.Page).Select(q => q.Page).DefaultIfEmpty(0).Min();
            if (neighbourPage == 0) return changed;

            var source = samePage.Where(q => !ReferenceEquals(q, item)).ToList();
            var destination = sorted.Where(q => q.Page == neighbourPage).ToList();
            item.Page = neighbourPage;
            if (direction < 0) destination.Add(item); else destination.Insert(0, item);
            Renumber(source);
            Renumber(destination);
        }

        foreach (var q in sorted)
            if (before[q] != (q.Page, q.Order)) changed.Add(q);
        return changed;
    }

    private static void Renumber<T>(List<T> page) where T : class, IPlacedQuestion
    {
        for (var i = 0; i < page.Count; i++) page[i].Order = i;
    }
}
