namespace AudioChoice.Api.Processing;

public sealed record TaxonomyMapping(
    Guid CategoryID,
    Guid GroupID,
    Guid EventID);

public static class ContentTaxonomy
{
    public static readonly IReadOnlyDictionary<string, TaxonomyMapping> Mappings =
        new Dictionary<string, TaxonomyMapping>(StringComparer.Ordinal)
        {
            // Seven real, independently-switchable categories, replacing the three-label
            // scheme that had collapsed several genuinely different kinds of content under
            // one switch (most visibly sexual_explicit_vulgar_scene, which covered the act
            // itself, vulgar dialogue delivered as an insult or joke, and fade-to-black/
            // aftermath language all under a single toggle). Reuses this scheme's existing
            // group slots where the old concept is a close match to the new one (dialogue
            // reclaims slot 1, references/humor reclaims slot 2, nudity keeps slot 3,
            // implied activity keeps slot 4, violence keeps slot 7), adds slot 10 for
            // sexualization (erotic/objectifying body description with no anatomical word
            // and no act -- a real gap in the old scheme, which had no label for this at
            // all), and keeps explicit acts on slot 9 since that is the direct successor to
            // sexual_explicit_vulgar_scene's own graphic/mechanical/depicted-act core, now
            // with the dialogue and implied/aftermath material that used to share that
            // single label split out into their own categories instead.
            ["sexual_dialogue"] = Map(1, 1),
            ["sexual_references_humor"] = Map(1, 2),
            // Legacy aliases for the two reclaimed slots above: an old sexual_suggestive_
            // dialogue or sexual_references event already stored in the database carries
            // these exact same group-1/group-2 GUIDs (that is what "reclaiming the slot"
            // means), so looking either legacy label up by name must resolve to the
            // identical mapping sexual_dialogue/sexual_references_humor now use, not throw.
            ["sexual_suggestive_dialogue"] = Map(1, 1),
            ["sexual_references"] = Map(1, 2),
            ["sexual_nudity"] = Map(1, 3),
            ["sexual_implied_activity"] = Map(1, 4),
            ["sexual_sexualization"] = Map(1, 10),
            ["sexual_violence"] = Map(1, 7),
            ["sexual_explicit_acts"] = Map(1, 9),
            // Legacy alias for the reclaimed group-9 slot: an old sexual_explicit_vulgar_
            // scene event already stored in the database carries this exact same GUID (that
            // is what "the direct successor, on the same slot" means -- see this Mappings
            // dictionary's own opening remarks), so looking that legacy label up by name
            // must resolve to the identical mapping sexual_explicit_acts now uses, not throw.
            ["sexual_explicit_vulgar_scene"] = Map(1, 9),

            // Legacy sexual_* groups, kept resolvable (never emitted again) so an old scan's
            // events under these still resolve to a real TaxonomyMapping rather than
            // throwing. Groups 5, 6, and 8 are not reused by any of the seven current
            // categories above -- only 1, 2, 3, 4, 7, 9 were reclaimed, and 10 is the one
            // genuinely new slot -- so these three keep their original group numbers rather
            // than colliding with a live label's GUID.
            ["sexual_explicit_activity"] = Map(1, 5),
            ["sexual_complete_scene"] = Map(1, 6),
            ["sexual_kissing"] = Map(1, 8),

            ["profanity_mild"] = Map(2, 1),
            ["profanity_strong"] = Map(2, 2),
            ["profanity_sexual"] = Map(2, 3),
            ["profanity_slur"] = Map(2, 4),
            ["violence_mild"] = Map(3, 1),
            ["violence_intense"] = Map(3, 2),
            ["violence_graphic"] = Map(3, 3),
            ["violence_torture"] = Map(3, 4),
            ["violence_death"] = Map(3, 5),
            ["violence_children"] = Map(3, 6),
            ["violence_animals"] = Map(3, 7),
            ["substance_alcohol_use"] = Map(4, 1),
            ["substance_intoxication"] = Map(4, 2),
            ["substance_drug_reference"] = Map(4, 3),
            ["substance_drug_use"] = Map(4, 4),
            ["substance_abuse_overdose"] = Map(4, 5),
            ["blasphemy_religious_profanity"] = Map(5, 1),
            ["blasphemy_statement"] = Map(5, 2),
            ["self_harm_reference"] = Map(6, 1),
            ["self_harm_suicidal_thoughts"] = Map(6, 2),
            ["self_harm_suicide_attempt"] = Map(6, 3),
            ["self_harm_depiction"] = Map(6, 4),

            // Compatibility with scans created by the initial prototype taxonomy.
            ["sexual_explicit"] = new(
                Guid.Parse("10000000-0000-0000-0000-000000000001"),
                Guid.Parse("11000000-0000-0000-0000-000000000001"),
                Guid.Parse("11100000-0000-0000-0000-000000000001")),
            ["sexual_implied"] = new(
                Guid.Parse("10000000-0000-0000-0000-000000000001"),
                Guid.Parse("11000000-0000-0000-0000-000000000002"),
                Guid.Parse("11100000-0000-0000-0000-000000000002")),
            ["profanity"] = new(
                Guid.Parse("20000000-0000-0000-0000-000000000001"),
                Guid.Parse("21000000-0000-0000-0000-000000000001"),
                Guid.Parse("21100000-0000-0000-0000-000000000001")),
            ["graphic_violence"] = new(
                Guid.Parse("30000000-0000-0000-0000-000000000001"),
                Guid.Parse("31000000-0000-0000-0000-000000000001"),
                Guid.Parse("31100000-0000-0000-0000-000000000001")),
            ["self_harm"] = new(
                Guid.Parse("40000000-0000-0000-0000-000000000001"),
                Guid.Parse("41000000-0000-0000-0000-000000000001"),
                Guid.Parse("41100000-0000-0000-0000-000000000001"))
        };

    /// <summary>
    /// The labels the app offers a listener a switch for, and that any detector -- model or
    /// deterministic -- is allowed to produce an event under.
    /// </summary>
    /// <remarks>
    /// The single source for the taxonomy contract's own "enforced" flag, which both mobile
    /// clients assert their switch tables against. Those were each written out by hand, so a
    /// label could be added to one and not the others -- and a label a detector emits that
    /// the taxonomy does not know is dropped, previously without a word in the log.
    ///
    /// Narrowed to sexual_* only, at the owner's explicit, permanent request: this deployment
    /// serves two accounts who only ever cared about sexual content, and profanity, violence,
    /// substance use, blasphemy, and self-harm are not filtered at all going forward -- not
    /// "deprioritized," genuinely removed. Every label that used to be enforced here moved to
    /// <see cref="LegacyLabels"/> instead of being deleted outright, so a scan result written
    /// before this change still resolves to a description rather than being dropped or
    /// crashing anything that looks the label up; nothing new is ever produced under them.
    /// </remarks>
    // "sexual_violence" (rape / sexual assault / coercion / abuse) belongs here and must
    // never be removed by a future edit that is really only trying to remove the separate,
    // non-sexual violence_* category below -- it is explicitly a sexual-content label
    // (category 1, same as every other sexual_* entry), not a violence label that happens to
    // share a word. Anything that falls under the sexual-content umbrella stays enforced.
    //
    // Redesigned at the owner's explicit request from the prior three-label scheme
    // (sexual_nudity, sexual_explicit_vulgar_scene, sexual_violence) into seven real,
    // independently-switchable categories -- not a renaming, a genuine re-split of what used
    // to be collapsed under sexual_explicit_vulgar_scene's single switch. The owner's own
    // stated reason: "make sure we have a filter for every possibility and make sure we
    // aren't just piling every possibility under just 2 [really 3] filter categories."
    //   - sexual_nudity: unchanged from before. ONLY a specific anatomical word naming
    //     intimate anatomy (genitalia, breasts, nipples, areolas, buttocks). A general
    //     reference to nakedness/undressing with no anatomical word used does not qualify.
    //   - sexual_sexualization: new. A body described erotically or admiringly -- curves,
    //     "the swell of her breasts," an objectifying or lingering gaze, sexualized clothing
    //     -- WITHOUT a specific anatomical word (which would instead be sexual_nudity) and
    //     without any act or positioning toward one (which would instead be
    //     sexual_explicit_acts). This did not exist as its own concept before; it used to be
    //     silently absorbed into whichever of the old three labels came closest, or missed
    //     entirely.
    //   - sexual_dialogue: reclaimed from sexual_suggestive_dialogue's old slot, broadened.
    //     Characters talking explicitly or crudely about sex -- dirty talk, propositions,
    //     recounting past sexual experiences, explicit requests -- regardless of delivery
    //     tone: seduction, insult, or joke all qualify if the content is actually sexual.
    //     This is where a line like "he'd rather fornicate with a razor elemental than sleep
    //     with you again," delivered as a jealous insult mid-fight, now lives -- it used to
    //     be folded into sexual_explicit_vulgar_scene specifically because that was the only
    //     label broad enough to catch it; now it has its own home.
    //   - sexual_references_humor: reclaimed from sexual_references' old slot. Lighter-touch
    //     than sexual_dialogue: jokes, innuendo, double entendres, and references to
    //     pornography, sexual devices, or prostitution/sex work AS a reference, not as
    //     graphic talk about an act. A place name or occupation mention with no actual sexual
    //     content ("the Penis Parade strip club," "a whore by the docks" naming someone's
    //     trade) stays allowed under this label's own rule the same way it always has --
    //     naming a thing is not sexual content about it.
    //   - sexual_implied_activity: reclaimed from its old slot, unchanged in substance.
    //     Fade-to-black, off-page sex, "they made love," and aftermath description that does
    //     not depict the act or either character's body.
    //   - sexual_explicit_acts: the direct successor to sexual_explicit_vulgar_scene's own
    //     graphic/mechanical/depicted-act core, now that dialogue and implied/aftermath
    //     material that used to share its single label have their own categories instead.
    //     Undressing with intent, physical positioning toward the act, and the act itself
    //     (intercourse, oral, manual, masturbation, devices, group) in any form, including
    //     depicted through sensation once it has clearly started. The ceiling for "still just
    //     tension" is unchanged: kissing, pulling a partner close, embracing, and straddling
    //     with nothing further stay allowed, same as before.
    //   - sexual_violence: broadened at the owner's explicit request beyond the prior
    //     "ongoing depicted act only" rule. Still covers rape and sexual assault as they are
    //     happening, but now also covers coercion, harassment, exploitation, trafficking, and
    //     threats of sexual violence even when referenced or described rather than depicted
    //     as an ongoing scene -- the owner's own list names these explicitly as things that
    //     must be caught, not merely the act itself.
    public static readonly IReadOnlyList<string> EnforcedLabels =
    [
        "sexual_nudity", "sexual_sexualization", "sexual_dialogue", "sexual_references_humor",
        "sexual_implied_activity", "sexual_explicit_acts", "sexual_violence"
    ];

    /// <summary>
    /// Of <see cref="EnforcedLabels"/>, the ones Luna's own prompt and response schema may
    /// actually propose.
    /// </summary>
    /// <remarks>
    /// Identical to <see cref="EnforcedLabels"/> now that profanity, violence, substance,
    /// blasphemy, and self-harm are no longer enforced at all -- the historical distinction
    /// (profanity matched deterministically rather than model-proposed) no longer has
    /// anything on the non-sexual side left to apply to. Kept as a separate list rather than
    /// collapsed into a direct alias so a future category added to <see cref="EnforcedLabels"/>
    /// that again needs the same deterministic-vs-model split has somewhere to express that.
    /// </remarks>
    public static readonly IReadOnlyList<string> ModelEmittableLabels = EnforcedLabels;

    /// <summary>Labels kept only so older scans still resolve; never emitted.</summary>
    /// <remarks>
    /// Everything in the previously-enforced profanity, violence, substance, blasphemy, and
    /// self-harm categories lives here now, alongside the pre-existing legacy entries, for the
    /// same reason: a scan made before this change may still have events under these labels,
    /// and those must keep resolving to a <see cref="CanonicalDescription"/> rather than being
    /// silently dropped. Nothing may ever emit a new event under any of these.
    /// </remarks>
    public static readonly IReadOnlyList<string> LegacyLabels =
    [
        "violence_mild", "violence_intense", "violence_death",
        "sexual_explicit", "sexual_implied", "profanity", "graphic_violence", "self_harm",
        "profanity_mild", "profanity_strong", "profanity_sexual", "profanity_slur",
        "violence_graphic", "violence_torture", "violence_children", "violence_animals",
        "substance_alcohol_use", "substance_intoxication", "substance_drug_reference",
        "substance_drug_use", "substance_abuse_overdose",
        "blasphemy_religious_profanity", "blasphemy_statement",
        "self_harm_reference", "self_harm_suicidal_thoughts",
        "self_harm_suicide_attempt", "self_harm_depiction",
        // Moved here when EnforcedLabels was narrowed to exactly three labels (see that
        // list's own remarks): a scan made under the prior eight-label rule may still carry
        // events under these, and those must keep resolving to a CanonicalDescription rather
        // than being dropped. Nothing may ever emit a new event under any of these again.
        "sexual_suggestive_dialogue", "sexual_references",
        "sexual_explicit_activity", "sexual_complete_scene", "sexual_kissing",
        // Moved here when EnforcedLabels was redesigned from three labels into the current
        // seven-category scheme (see that list's own remarks for the full account). A scan
        // made under the three-label rule may still carry events under this label, and
        // those must keep resolving to a CanonicalDescription rather than being dropped --
        // sexual_explicit_vulgar_scene used to cover the act itself, vulgar dialogue
        // delivered as an insult or joke, and fade-to-black/aftermath language all under one
        // switch, so an old event under this label could really have been any of
        // sexual_explicit_acts, sexual_dialogue, or sexual_implied_activity depending on
        // content this single label never distinguished. It is not silently reinterpreted
        // under the new scheme; a book scanned under the prior rule must be re-scanned to
        // actually resolve into the right new category.
        "sexual_explicit_vulgar_scene"
    ];

    /// <summary>
    /// What a listener is shown for an event of this label, absent a usable description from
    /// whatever detected it.
    /// </summary>
    /// <remarks>
    /// Lives beside the label's own identifiers because it is part of what the label means,
    /// not a detail of one detector. Two callers need the same answer: the analysis provider
    /// falls back to it when a model-written description is missing, too vague, or names the
    /// very content it is meant to hide; and the admin repair endpoint uses it so an event
    /// added by hand to fix a miss reads exactly like the scanned events around it.
    ///
    /// Every string here describes the <em>kind</em> of content and never the content itself,
    /// which is the whole point -- a filter that spells out what it removed has removed
    /// nothing.
    /// </remarks>
    public static string CanonicalDescription(string label) => label switch
    {
        // Current seven-category scheme.
        "sexual_dialogue" => "Explicit or vulgar sexual dialogue occurs",
        "sexual_references_humor" => "A sexual joke, reference, or innuendo occurs",
        "sexual_nudity" => "A character removes clothing or is described without clothing",
        "sexual_implied_activity" => "An intimate encounter is implied",
        "sexual_sexualization" => "A character's body is described in a sexualized way",
        "sexual_explicit_acts" => "A sexual act is described in explicit detail",
        "sexual_violence" => "Sexual violence or abuse is described",

        // Legacy labels, kept only so an older scan's events still resolve to a description.
        "sexual_suggestive_dialogue" => "Suggestive dialogue or innuendo occurs",
        "sexual_kissing" => "Characters kiss",
        "sexual_references" => "A sexual reference is made",
        "sexual_explicit_activity" => "Characters are described in an intimate encounter",
        "sexual_complete_scene" => "Characters are described in a sustained intimate encounter",
        "sexual_explicit_vulgar_scene" => "A sexual scene is described in explicit, graphic detail",
        "violence_graphic" => "Graphic violence described",
        "violence_torture" => "Torture described",
        "violence_children" => "Violence involving children described",
        "violence_animals" => "Violence involving animals described",
        "substance_alcohol_use" => "Alcohol use described",
        "substance_intoxication" => "Intoxication described",
        "substance_drug_reference" => "Drug reference detected",
        "substance_drug_use" => "Drug use described",
        "substance_abuse_overdose" => "Substance abuse or overdose described",
        "blasphemy_religious_profanity" => "Religious profanity detected",
        "blasphemy_statement" => "Blasphemous statement detected",
        "self_harm_reference" => "Self-harm reference detected",
        "self_harm_suicidal_thoughts" => "Suicidal thoughts described",
        "self_harm_suicide_attempt" => "Suicide attempt described",
        "self_harm_depiction" => "Self-harm depicted",
        _ => "Content event detected"
    };

    private static TaxonomyMapping Map(int category, int group) => new(
        Guid.Parse($"{category}0000000-0000-0000-0000-000000000001"),
        Guid.Parse($"{category}1000000-0000-0000-0000-{group:D12}"),
        Guid.Parse($"{category}1100000-0000-0000-0000-{group:D12}"));
}
