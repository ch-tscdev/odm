namespace Odm.SharedKernel.Transfer;

/// <summary>Requirement checks across sections (pure, without database).</summary>
public static class TransferPlanner
{
    public const string MissingRequirement = "missingRequirement";

    /// <summary>Same names regardless of order and case (e.g. target groups of a policy).</summary>
    public static bool SameNames(IEnumerable<string> a, IEnumerable<string> b) =>
        a.Select(Normalize).ToHashSet().SetEquals(b.Select(Normalize));

    private static string Normalize(string name) => name.Trim().ToLowerInvariant();

    /// <summary>Objects by lower-case name (the first one wins should a name exist twice in different case).</summary>
    public static Dictionary<string, T> ByName<T>(IEnumerable<T> items, Func<T, string> name) =>
        items.GroupBy(i => Normalize(name(i))).ToDictionary(g => g.Key, g => g.First());

    /// <summary>
    /// Blocks entries that need an object which is neither in the bundle nor on this instance.
    /// </summary>
    public static IReadOnlyList<TransferPreviewEntry> CheckRequirements(
        IReadOnlyList<TransferPreviewEntry> entries, IReadOnlySet<string> existingKeys)
    {
        var inBundle = entries.Select(e => TransferRef.KeyOf(e.Kind, e.Name)).ToHashSet();
        return entries.Select(entry =>
        {
            var missing = entry.Requires
                .Where(r => !inBundle.Contains(r.Key) && !existingKeys.Contains(r.Key))
                .Select(r => new TransferNote(MissingRequirement, $"{r.Kind}:{r.Name}"))
                .ToList();
            return missing.Count == 0
                ? entry
                : entry with { State = TransferState.Blocked, Problems = [.. entry.Problems, .. missing] };
        }).ToList();
    }

    /// <summary>
    /// Which of the selected entries can be imported: not blocked, and every requirement either exists on this instance
    /// or is imported as well (repeated until stable, so a rejected entry also rejects the entries that need it).
    /// </summary>
    public static (IReadOnlySet<string> Accepted, IReadOnlyList<TransferResultEntry> Rejected) ResolveSelection(
        IReadOnlyList<TransferPreviewEntry> entries, IEnumerable<string> selectedKeys, IReadOnlySet<string> existingKeys)
    {
        var byKey = entries.ToDictionary(e => TransferRef.KeyOf(e.Kind, e.Name));
        var accepted = selectedKeys.Where(byKey.ContainsKey).ToHashSet();
        var rejected = new List<TransferResultEntry>();

        foreach (var key in accepted.ToList())
        {
            var entry = byKey[key];
            if (entry.State == TransferState.Blocked)
            {
                accepted.Remove(key);
                rejected.Add(new TransferResultEntry(entry.Kind, entry.Name, TransferOutcomes.Failed,
                    string.Join("; ", entry.Problems.Select(p => p.Detail is null ? p.Code : $"{p.Code}: {p.Detail}"))));
            }
        }

        bool changed;
        do
        {
            changed = false;
            foreach (var key in accepted.ToList())
            {
                var entry = byKey[key];
                var missing = entry.Requires.FirstOrDefault(r => !existingKeys.Contains(r.Key) && !accepted.Contains(r.Key));
                if (missing is null)
                {
                    continue;
                }

                accepted.Remove(key);
                rejected.Add(new TransferResultEntry(entry.Kind, entry.Name, TransferOutcomes.Failed,
                    $"{MissingRequirement}: {missing.Kind}:{missing.Name}"));
                changed = true;
            }
        } while (changed);

        return (accepted, rejected);
    }
}
