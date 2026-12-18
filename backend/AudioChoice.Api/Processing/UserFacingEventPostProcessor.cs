using System.Security.Cryptography;
using System.Text;
using AudioChoice.Api.Contracts;

namespace AudioChoice.Api.Processing;

/// <summary>
/// Reduces the number of controls presented to listeners without discarding the
/// underlying detections or their playback ranges.
/// </summary>
public static class UserFacingEventPostProcessor
{
    private const double NearbyEventGapSeconds = 5;

    public static IReadOnlyList<ScanEvent> Process(IReadOnlyList<ScanEvent> events)
    {
        // Substance-aggregation (alcohol/drug sub-events merged into one control) and the
        // profanity/substance category exclusion below both only ever mattered for
        // categories that are now permanently out of scope (see
        // ContentTaxonomy.EnforcedLabels remarks) -- this deployment filters sexual content
        // only, so a fresh scan can never produce a profanity_*/substance_* event for either
        // step to act on. Removed rather than left as dead branches that only fire on an
        // old scan's legacy events, which this method does not otherwise special-case.
        var deduplicated = Deduplicate(events);

        var replacements = new Dictionary<Guid, ScanEvent>();
        foreach (var group in deduplicated.GroupBy(item => item.CategoryID))
        {
            var ordered = group.OrderBy(item => item.StartTime).ToArray();
            var cluster = new List<ScanEvent>();
            var clusterEnd = double.MinValue;

            void Flush()
            {
                if (cluster.Count < 2)
                {
                    cluster.Clear();
                    return;
                }

                var start = cluster.Min(item => item.StartTime);
                var end = cluster.Max(item => item.EndTime);
                var key = Hash($"control|nearby|{group.Key:N}|{start:F1}|{end:F1}");
                var display = ClusterDisplay(group.Key, cluster);
                foreach (var item in cluster)
                {
                    replacements[item.Id] = item with
                    {
                        AggregateKey = key,
                        AggregateDisplay = display
                    };
                }
                cluster.Clear();
            }

            foreach (var item in ordered)
            {
                if (cluster.Count > 0 && item.StartTime > clusterEnd + NearbyEventGapSeconds)
                    Flush();
                cluster.Add(item);
                clusterEnd = Math.Max(clusterEnd, item.EndTime);
            }
            Flush();
        }

        return deduplicated
            .Select(item => replacements.GetValueOrDefault(item.Id, item))
            .OrderBy(item => item.StartTime)
            .ToArray();
    }

    /// <summary>
    /// Collapses findings that describe the same moment with the same control.
    /// </summary>
    /// <remarks>
    /// The first pass legitimately reports one passage several ways -- "a character kisses
    /// another character", "... on the mouth", "... on the mouth." -- and each phrasing became
    /// its own event. Identical category, group, event and playback range means one control
    /// over one range, so the extra copies changed nothing a listener could act on while
    /// inflating the filter count the app displays (a real book showed three identical
    /// "Characters kiss" entries for a single four-second line, and roughly a third of one
    /// audit's sexual-content events were redundant this way).
    ///
    /// Only exact duplicates are collapsed. Two events sharing a range but sitting in
    /// different groups -- a kiss and the suggestive dialogue around it -- remain separate,
    /// because they are separate toggles and a listener may want one without the other.
    ///
    /// The survivor is chosen by highest confidence, then by StableKey ordinal so the choice
    /// is deterministic: a rescan of the same recording must keep the same key, or a
    /// listener's saved per-event preference would silently detach from its event.
    /// </remarks>
    private static ScanEvent[] Deduplicate(IReadOnlyList<ScanEvent> events) => events
        .GroupBy(item => (
            item.CategoryID,
            item.GroupID,
            item.EventID,
            Start: Math.Round(item.StartTime, 2),
            End: Math.Round(item.EndTime, 2)))
        .Select(group => group
            .OrderByDescending(item => item.Confidence)
            .ThenBy(item => item.StableKey, StringComparer.Ordinal)
            .First())
        .ToArray();

    // Keyed on sexual_nudity purely to read off the shared Sexual Content category GUID
    // (category 1) -- any live category-1 label works identically for this. Previously keyed
    // on sexual_references, which is correct here too (same category), but became a legacy-
    // only label under the seven-category redesign and is no longer guaranteed to exist as a
    // concept a future reader expects to find "live"; sexual_nudity has been live and
    // unchanged across every taxonomy revision this deployment has made.
    private static string ClusterDisplay(Guid categoryID, IReadOnlyList<ScanEvent> cluster) =>
        categoryID == ContentTaxonomy.Mappings["sexual_nudity"].CategoryID
            ? SexualClusterDisplay(cluster)
            : "Several related content events occur in one passage";

    private static string SexualClusterDisplay(IReadOnlyList<ScanEvent> cluster)
    {
        var groups = cluster.Select(item => item.GroupID).ToHashSet();
        // Current seven-category scheme's own groups.
        var nudity = ContentTaxonomy.Mappings["sexual_nudity"].GroupID;
        var sexualization = ContentTaxonomy.Mappings["sexual_sexualization"].GroupID;
        var dialogue = ContentTaxonomy.Mappings["sexual_dialogue"].GroupID;
        var referencesHumor = ContentTaxonomy.Mappings["sexual_references_humor"].GroupID;
        var impliedActivity = ContentTaxonomy.Mappings["sexual_implied_activity"].GroupID;
        var explicitActs = ContentTaxonomy.Mappings["sexual_explicit_acts"].GroupID;
        // Legacy groups, so a cluster mixing an old scan's events with nothing newer still
        // gets a sensible combined display rather than falling through to the generic one.
        var implied = ContentTaxonomy.Mappings["sexual_implied_activity"].GroupID;
        var explicitActivity = ContentTaxonomy.Mappings["sexual_explicit_activity"].GroupID;
        var completeScene = ContentTaxonomy.Mappings["sexual_complete_scene"].GroupID;
        var references = ContentTaxonomy.Mappings["sexual_references"].GroupID;
        var suggestiveDialogue = ContentTaxonomy.Mappings["sexual_suggestive_dialogue"].GroupID;
        var kissing = ContentTaxonomy.Mappings["sexual_kissing"].GroupID;

        if (groups.Contains(nudity) && (groups.Contains(explicitActs) ||
                groups.Contains(explicitActivity) || groups.Contains(completeScene)))
            return "A character removes clothing during an intimate encounter";
        if (groups.Contains(nudity))
            return "A character removes clothing or is described without clothing";
        if (groups.Contains(explicitActs))
            return "A sexual act is described in explicit detail";
        if (groups.Contains(completeScene))
            return "Characters are described in a sustained intimate encounter";
        if (groups.Contains(explicitActivity))
            return "Characters are described in an intimate encounter";
        if (groups.Contains(impliedActivity) || groups.Contains(implied))
            return "An intimate encounter is implied";
        if (groups.Contains(sexualization))
            return "A character's body is described in a sexualized way";
        if (groups.Contains(kissing) && (groups.Contains(dialogue) || groups.Contains(suggestiveDialogue)))
            return "Characters kiss during a suggestive moment";
        if (groups.Contains(kissing))
            return "Characters kiss";
        if (groups.Contains(dialogue))
            return "Explicit or vulgar sexual dialogue occurs";
        if ((groups.Contains(referencesHumor) || groups.Contains(references)) &&
                (groups.Contains(dialogue) || groups.Contains(suggestiveDialogue)))
            return "Suggestive dialogue and sexual references occur";
        if (groups.Contains(suggestiveDialogue))
            return "Suggestive dialogue occurs";
        return "A sexual joke, reference, or innuendo occurs";
    }

    private static string Hash(string value) => Convert.ToHexString(
        SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
}
