using AudioChoice.Api.Contracts;

namespace AudioChoice.Api.Processing;

public sealed class OpenAIProcessingOptions
{
    public bool WorkerEnabled { get; init; }
    /// <summary>Either "openai" or "faster-whisper". The latter is intended for the isolated GPU worker.</summary>
    public string TranscriptionProvider { get; init; } = "openai";
    /// <summary>Local endpoint used by the faster-whisper GPU service.</summary>
    public string FasterWhisperEndpoint { get; init; } = "http://127.0.0.1:8001/";
    public int FasterWhisperTimeoutSeconds { get; init; } = 600;
    public int TranscriptionWorkers { get; init; } = 3;
    public int TranscriptionConcurrencyPerWorker { get; init; } = 2;
    public int TranscriptionMaximumRetries { get; init; } = 3;
    public int ScanWorkerConcurrency { get; init; } = 1;
    // Lowered from 12/12/12 back to 6/6/6 after directly reproducing a real production
    // failure on two separate, unrelated books (Fourth Wing, Red Rising), each run entirely
    // alone with no other scan job in flight: vLLM's own request log showed "Running: 12"
    // with "Waiting: 1, Deferred: 1" recurring throughout a single solo book's own content
    // analysis, meaning one book's own three concurrent stages (this content-analysis pass,
    // plus scene verification and escalation, each independently allowed up to 12 at once)
    // was alone enough to saturate vLLM's own --max-num-seqs 12 ceiling with zero headroom
    // left for anything else -- including this same job's own context-overflow retries,
    // which then had to queue behind, and be preempted by, its own sibling requests. Every
    // preempted/deferred request's reported "input tokens" count then climbed by a fixed
    // +257 on every subsequent retry (49537 -> 49794 -> 50051 -> ...) until exhausting all
    // 10 context-overflow retries -- impossible for a real prompt token count, since the
    // request body sent on every retry is byte-for-byte identical except for max_tokens
    // itself. Qwen3.6 is a hybrid Mamba/attention architecture (see this server's own
    // startup log padding mamba page size against attention block size); changing
    // max_tokens changes how many KV-cache blocks a request reserves, and preemption under
    // queue pressure on a hybrid architecture is a known trigger for exactly this kind of
    // token-accounting drift. The prior 12/12/12 value was raised against KV cache usage
    // measured with none of Luna's second sexual-content vote, Terra, or Sol actually
    // overlapping in time the way they do once a whole book's batches are in flight
    // together -- that measurement no longer describes what this pipeline actually asks of
    // vLLM at once. 6 leaves each of these three stages, even if all three overlap on the
    // same book at once, room to stay under vLLM's own 12-request ceiling with margin for
    // this job's own retries, rather than exactly matching it with none.
    // Kept in step with deploy/lambda/docker-compose.yml's own explicit overrides for the
    // Lambda scanner container -- the compose environment values always take precedence
    // over these when both are present, so both must move together.
    public int ContentAnalysisConcurrency { get; init; } = 6;
    public int SceneVerificationConcurrency { get; init; } = 6;
    public int SceneEscalationConcurrency { get; init; } = 6;
    public string FasterWhisperModel { get; init; } = "large-v3-turbo";
    public string FasterWhisperFallbackModel { get; init; } = "large-v3";
    /// <summary>
    /// API key for Google's OpenAI-compatible Gemini endpoint. See
    /// <see cref="GeminiModelClient"/> for why that endpoint is used instead of Gemini's
    /// native API.
    /// </summary>
    public string GeminiApiKey { get; init; } = string.Empty;
    public string GeminiBaseURL { get; init; } =
        "https://generativelanguage.googleapis.com/v1beta/openai/";
    /// <summary>API key for DeepInfra's OpenAI-compatible chat completions API.</summary>
    public string DeepInfraApiKey { get; init; } = string.Empty;
    public string DeepInfraBaseURL { get; init; } = "https://api.deepinfra.com/v1/";
    /// <summary>
    /// Uses cheap local transcript cues to select the narrative windows sent to Luna.
    /// Keep disabled for established production workers until the isolated lane has
    /// completed its comparison run.
    /// </summary>
    public bool LocalCandidateFunnelEnabled { get; init; }
    /// <summary>
    /// Run the complete transcript through the Lambda-hosted high-recall cue scanner
    /// and send only its sexual-content candidate windows to Terra. This avoids using
    /// the general OpenAI model as the initial pass.
    /// </summary>
    public bool LambdaFirstPassEnabled { get; init; }
    public string ApiKey { get; init; } = string.Empty;
    public string BaseURL { get; init; } = "https://api.openai.com/v1/";
    public string TranscriptionModel { get; init; } = "whisper-1";
    /// <summary>
    /// Applies to every Luna/Terra/Sol request made through OpenAIResponsesModelClient.
    /// </summary>
    /// <remarks>
    /// Left unset this client used HttpClient's 100-second platform default, which a long scan
    /// batch (tens of thousands of input tokens, on the largest windows in a full-book Luna
    /// pass) can outlast under real load -- and a timeout throws before any HTTP status code
    /// is received, so the retry loop below it never saw the failure at all. A rescan that had
    /// already spent most of an hour on transcription and 90% of its analysis was lost to a
    /// single slow response on the home stretch, with nothing to retry against.
    ///
    /// Raised from 300 after a real production job (ACOTAR Part 1 reanalysis, right after the
    /// FP8 model swap and VllmMaxTokens' 8000-to-16000 raise) failed outright: the same Terra
    /// verification candidate timed out at exactly 300 seconds on 7 consecutive attempts before
    /// exhausting MaximumRetries. This request is sent at temperature 0, so an identical retry
    /// of a genuinely slow answer takes the same ~300+ seconds every time -- MaximumRetries
    /// cannot rescue a request whose real generation time exceeds the timeout, only a longer
    /// timeout can. Measured against real H100 FP8 throughput under this pipeline's own
    /// concurrency (~50 tokens/s per concurrent request, two requests sharing the GPU): a
    /// response using most of VllmMaxTokens' 16000-token budget can legitimately take
    /// 300-500+ seconds, which the prior 300-second ceiling did not leave room for.
    /// </remarks>
    public int AnalysisRequestTimeoutSeconds { get; init; } = 600;
    /// <summary>
    /// Which service the three analysis models are reached through: "openai" or "bedrock".
    /// </summary>
    /// <remarks>
    /// Separate from the model names on purpose. The tier names below say which model does
    /// which job; this says who is asked. That split is what lets a tier move to a different
    /// vendor by configuration, and it is why the checkpoint cache keys on the model name --
    /// answers from one model are never reused for another.
    /// </remarks>
    /// <summary>
    /// The lane a scan is queued on when the request does not ask for one.
    /// </summary>
    /// <remarks>
    /// Was hardcoded to the Azure lane, which transcribes through OpenAI. That lane also
    /// cannot finish an audiobook: its deployment still carries a paid-test ceiling of 300
    /// seconds and one chunk, so anything longer than five minutes throws. Pointing the
    /// default at the GPU lane removes the last use of OpenAI from scanning and moves every
    /// scan onto a worker that can actually complete one.
    ///
    /// Configuration rather than a code change, so a lane can be redirected while a host is
    /// down without a deploy.
    /// </remarks>
    public string DefaultProcessingLane { get; init; } = ScanProcessingLanes.IOSBetaLambda;

    public string AnalysisProvider { get; init; } = "openai";

    /// <summary>
    /// Which AWS region Bedrock is called in. Empty means the SDK resolves it as Polly's
    /// client already does, from the environment or the instance's own configuration.
    /// </summary>
    public string BedrockRegion { get; init; } = string.Empty;

    /// <summary>
    /// Base URL for a self-hosted vLLM server's OpenAI-compatible API, used when a tier names
    /// a model <see cref="RoutingAnalysisModelClient.IsVllmModel"/> recognizes as local rather
    /// than OpenAI or Bedrock.
    /// </summary>
    public string VllmEndpoint { get; init; } = "http://127.0.0.1:8002/v1/";

    /// <summary>
    /// Bearer token for the vLLM server, if it requires one. Empty means no Authorization
    /// header is sent -- the expected case for a same-host or same-VPC deployment with no
    /// public exposure.
    /// </summary>
    public string VllmApiKey { get; init; } = string.Empty;

    /// <summary>
    /// Generous on purpose: a locally-hosted reasoning model (e.g. Qwen3.6) may emit a long
    /// visible "thinking" block before its actual JSON answer, and this pipeline's own
    /// evaluation hit real truncation failures at a default token budget that looked
    /// generous for a non-reasoning model. See VllmModelClient.ExtractJsonObject's remarks.
    ///
    /// Raised from 8000 after a real production batch (a dense, heavily sexual-content
    /// passage) deterministically hit this exact ceiling on every retry -- the model's own
    /// visible reasoning plus a long list of individually-labeled events for the passage
    /// consistently exceeded 8000 tokens before finishing its JSON answer, cutting it off at
    /// the identical character position across at least six independent attempts, which is
    /// what proved this was a real budget shortfall and not a transient serving hiccup.
    /// The H100 host's much larger KV cache headroom (see docker-compose.yml's own remarks)
    /// makes a bigger per-request budget affordable in a way it was not on the prior A100.
    /// </summary>
    public int VllmMaxTokens { get; init; } = 16000;

    public string AnalysisModel { get; init; } = "gpt-5.6-luna";
    public string SceneVerificationModel { get; init; } = "gpt-5.6-terra";
    public string SceneEscalationModel { get; init; } = "gpt-5.6-sol";

    /// <summary>
    /// The model that confirms whether proposed violence actually describes injury.
    /// </summary>
    /// <remarks>
    /// Its own setting rather than the scene verifier's. Reusing that one coupled two unrelated
    /// judgements: moving the sexual-scene stages to OpenAI silently moved violence with them,
    /// and violence verification went from rejecting 61% of proposals to confirming 237 of 237.
    /// The two tiers answer different questions and the best model for each is not the same one.
    ///
    /// Empty means fall back to the scene verifier, so a configuration that predates this setting
    /// keeps working.
    /// </remarks>
    public string ViolenceVerificationModel { get; init; } = string.Empty;

    /// <summary>
    /// The Terra confidence at or above which an accepted scene finalizes directly, skipping
    /// Sol entirely.
    /// </summary>
    /// <remarks>
    /// Previously every Terra-accepted scene, regardless of confidence, was re-paid-for at
    /// Sol -- "double-paying on the easy path" per the backend filtering checklist. Terra's
    /// own prompt already requires both evidence booleans and at least 0.85 confidence before
    /// it may accept a scene at all, so an accepted scene is never a guess; a genuinely
    /// ambiguous or borderline one is what <c>needsEscalation</c> exists to flag, and that
    /// path is untouched. Set above 0.85 -- deliberately higher than the minimum Terra's own
    /// prompt already enforces for "accepted" -- so only Terra's clearest calls skip the
    /// second pass; anything less certain, including an accepted scene that only barely
    /// cleared 0.85, still gets Sol's review.
    /// </remarks>
    public double SolEscalationConfidenceThreshold { get; init; } = .95;

    /// <summary>The violence verifier, or the scene verifier when none is set.</summary>
    public string EffectiveViolenceVerificationModel =>
        string.IsNullOrWhiteSpace(ViolenceVerificationModel)
            ? SceneVerificationModel
            : ViolenceVerificationModel;
    // Bumped for the concurrency/word-snap/sentence-boundary overhaul: word-snapped scene
    // boundaries (replacing flat second-based padding and clamps), sentence-boundary scene
    // merging (replacing the flat 45s gap), a Terra entry gate excluding lone weak
    // singletons, Sol dispatch gated to only ambiguous/low-confidence Terra results, and
    // Luna no longer proposing profanity labels. Results are stored per edition and scanner
    // version, so this writes new rows rather than overwriting results from the prior
    // pipeline.
    //
    // Bumped again to add the sexual_violence category: its own taxonomy group, its own
    // Luna definition (mutually exclusive with the consensual scene ladder), and its own
    // Terra/Sol verification lane with a consent-specific evidence requirement. A scan made
    // under the prior version never had a chance to report sexual_violence at all, so it
    // must not be presented as though it had.
    //
    // Bumped again for the sexual-content keyword safety net (AddUncoveredSexualCandidates):
    // a scan made under the prior version never ran the high-recall keyword windows against
    // Luna's own coverage gaps, so it may be missing a scene the safety net would have
    // caught. A cached scan_result from before this change must not be presented as though
    // it already had that second chance.
    //
    // Bumped again: a real listener report confirmed a confirmed complete-scene event's own
    // boundary was landing after real content had already started playing -- the refinement
    // instruction asked the verifier for "the activity or its immediate unmistakable
    // lead-in," which was read narrowly enough to skip the actual kissing/buildup that leads
    // into a scene. A scan under the prior version must not be presented as though its
    // boundaries already reflected the wider reading.
    //
    // Bumped again: an escalated sexual-content candidate's outcome is now a three-vote
    // majority (Terra plus two independent Sol calls) rather than a single Sol call
    // overriding Terra outright, guarding against the same-passage-different-verdict
    // variance a real rescan exposed on this pipeline. A scan made under the prior version
    // had only one Sol opinion behind an escalated result, not a majority.
    // Bumped again for the switch to a self-hosted vLLM model (Qwen3.6-27B) as the
    // analysis transport. The classification policy this file enforces is unchanged --
    // only which model answers Luna/Terra/Sol's prompts changed -- but the model itself is a
    // different one, evaluated separately (see scripts/eval/ground_truth_scenes.json) rather
    // than assumed to answer identically to OpenAI's GPT-5.6 family on every passage. A
    // result written under the prior version came from a different model entirely, and must
    // never be presented as though this one had produced it.
    //
    // Bumped again for two prompt fixes made to the local model's own classification
    // policy (see OpenAIContentAnalysisProvider's BaseAnalysisPromptVersion/
    // SceneVerificationVersion remarks): a result finalized under the prior version could
    // silently mix a stale, pre-fix checkpoint with a fresh, post-fix one for two
    // overlapping candidates of the same real scene, since the checkpoint keys those
    // constants feed did not change when the prompts did. This version bump is itself the
    // fix for that miss, not just documentation of it.
    //
    // Bumped again for SceneEventPostProcessor's cross-window backward extension (see its
    // own remarks): a confirmed scene's boundary now extends earlier through the unbroken
    // chain of a preceding overlapping window's own individually-labeled buildup events,
    // closing a real ~14-second listener-reported gap where a scene's true start (seen only
    // by an earlier window that never itself proposed a complete scene) was missing from
    // every finalized result before this fix. This runs fresh on every scan regardless of
    // checkpoint state, so no checkpoint version needed changing for correctness -- this
    // bump exists to attribute results correctly, the same as every prior one here.
    //
    // Bumped again for the model swap from QuantTrio/Qwen3.6-27B-AWQ (INT4) to
    // Qwen/Qwen3.6-27B-FP8, and for the first pass's own new second-opinion double-check on
    // sexual-content-bearing batches (see OpenAIContentAnalysisProvider's
    // MergeSexualContentEvents remarks): both are real quality changes to the answers a
    // scan can produce, and a result written under the prior version came from a more
    // heavily quantized model with no protection against a single-call ladder
    // under-report -- it must not be presented as though this version had produced it.
    //
    // Bumped again for the sexual_kissing taxonomy addition: kissing beyond a brief peck is
    // now its own switch, split out of sexual_suggestive_dialogue. A result written under
    // the prior version graded every kiss as suggestive dialogue regardless of intensity,
    // per a real listener report that a kissing scene should not be tied to the same switch
    // as flirtatious conversation.
    //
    // Bumped again: disabled Qwen3.6's default reasoning ("thinking") mode on every
    // request, to fix real production turnaround -- individual verification calls were
    // measured at 300-500+ seconds each purely on the model's own invisible reasoning
    // trace. A result produced under the prior version came from a model that reasoned
    // before every answer; this version did not, which is a real change to how each
    // decision was reached even though the output schema is unchanged.
    //
    // Bumped again: removed a JSON Schema maxLength bound on safeDescription that vLLM's
    // guided-decoding backend was silently failing to enforce, corrupting output for any
    // candidate whose natural description ran past 80 characters. A result written under
    // the prior version may be missing a candidate this bug caused to fail outright, or may
    // reflect a checkpoint saved after a lucky retry rather than the model's real answer.
    //
    // Bumped again together with BaseAnalysisPromptVersion: sexual_kissing's own instructions
    // said a peck on the cheek or forehead does not reach that rung, but named only those two
    // locations and left "sustained" kisses elsewhere on the body ambiguous. A real audit of
    // a completed scan (Red Rising) found 5 of 23 sexual_kissing events were kisses on the
    // cheek, brow, or nose with no kiss on the mouth at all -- flagged despite the existing
    // instruction, not because of a gap in it, but because it did not say kissing anywhere
    // other than the mouth is categorically excluded regardless of how the narration
    // describes it. The instruction now names every body location this pipeline has actually
    // seen wrongly flagged and states plainly that a kiss elsewhere on the body is not sexual
    // content at all, rather than leaving that conclusion to be inferred from two examples.
    //
    // Bumped again for two fixes found by auditing a completed scan (11-22-63) against its own
    // per-word transcript. Word snapping was already exact -- 106 of 107 sexual-content events
    // landed on a word boundary to the hundredth of a second -- so both fixes are about what
    // surrounds that, not the timing itself.
    //
    // First, identical findings are now collapsed. The first pass reports one passage several
    // ways ("a character kisses another character", "... on the mouth", "... on the mouth.")
    // and each phrasing became its own event, so a single four-second line produced three
    // identical "Characters kiss" controls and roughly a third of that book's sexual-content
    // events were redundant. A result written under the prior version carries those copies.
    //
    // Second, transcript seam de-duplication no longer requires the two copies to read
    // identically. Whisper re-punctuates the overlap between chunks, so "Ditto, kind sir." and
    // "me. Ditto, kind sir." were kept as two lines and their word timings interleaved,
    // leaving "me. Ditto, Ditto, kind kind sir. sir." in the transcript. That doubled region is
    // what put the one remaining audited boundary 0.36s off its word, and it was also being
    // sent to the model twice. A transcript saved under the prior version still contains those
    // doubled words, so a rescan alone does not fix an affected recording -- it needs
    // re-transcribing.
    //
    // Bumped again together with BaseAnalysisPromptVersion: the first pass's anatomy carve-out
    // exempted "a body part named in passing" and then listed only exempt examples, so it never
    // said where the exemption stops -- and intimate anatomy described as bare or uncovered fell
    // under it and returned no event, even though sexual_nudity's own rung is defined for exactly
    // that. "The badge pinned to her breast" and "her bare breast and nipples" were judged the
    // same way. A scan made under the prior version never had the chance to report the second as
    // nudity, so its results must not be presented as though it had.
    //
    // Bumped again together with BaseAnalysisPromptVersion and SceneVerificationVersion, for the
    // two accuracy fixes measured against the 35-case ground-truth set on the production host
    // (30/33 scored before): a startTime lower bound, since the buildup-inclusive rule reached back
    // into dialogue and anchored two scenes 36s and 79s early, and a self-harm rubric, since that
    // group has no verification pass and had no written rubric, so a passage about captured
    // resistance members using suicide capsules was reported as a self-harm reference. A scan made
    // under the prior version had neither correction and must not be presented as though it had.
    //
    // Bumped again together with BaseAnalysisPromptVersion, at the owner's request to catch more
    // sexual references and innuendo rather than only explicit statements: expanded
    // sexual_suggestive_dialogue's own definition with concrete euphemism/double-entendre examples,
    // told the model not to under-score confidence purely for being implied rather than explicit,
    // and lowered MinimumEventConfidence from 0.55 to 0.45 to match. This is a deliberate recall
    // increase for the sexual-content categories specifically, and will surface more
    // sexual_suggestive_dialogue (and, modestly, other sexual-rung) events than before on books
    // that rely on implication rather than explicit language. A scan made under the prior version
    // never had this wider definition or this floor and must not be presented as though it had.
    //
    // Bumped again together with BaseAnalysisPromptVersion, at the owner's request, for three
    // carve-outs narrowing the same rung: crude/vulgar language used for rivalry, insult, or
    // combat rather than sex (e.g. a boss-fight taunt) stays unflagged; that same wording flips
    // back to this rung once it actually sexualizes a specific person rather than describing a
    // fight or contest; and naming a character's occupation, including sex work, is treated like
    // naming any other job rather than sexual content, unless the passage goes on to actually
    // linger on it sexually. A scan made under the prior version never had these carve-outs and
    // may have over-reported exactly these three patterns.
    //
    // Bumped again together with BaseAnalysisPromptVersion, at the owner's explicit request, for
    // a lower reporting bar when a woman is the subject of a crude remark rather than a mutual
    // participant in one: the rivalry exemption above no longer applies to a joke, taunt, or
    // comment that uses a woman as its subject or punchline, regardless of how the surrounding
    // dialogue frames it, and an ambiguous case is resolved toward reporting it. A scan made
    // under the prior version applied that exemption too broadly to this pattern.
    //
    // Bumped again together with BaseAnalysisPromptVersion, at the owner's explicit request, to
    // extend the lower bar for women beyond just the rivalry exemption: any remark, innuendo,
    // banter, body-part comment, or mention of nudity concerning a woman now reports at
    // sexual_suggestive_dialogue or higher even when mild, while plain stated admiration with
    // nothing more said about her body stays unflagged. A scan made under the prior version
    // would miss milder instances of exactly this pattern.
    //
    // Bumped again together with BaseAnalysisPromptVersion, at the owner's explicit, permanent
    // request: this deployment now scans for sexual content only. ContentTaxonomy.EnforcedLabels
    // narrowed to the eight sexual_* labels (profanity, violence, substance use, blasphemy, and
    // self-harm moved to LegacyLabels so an old scan's events still resolve, but nothing new is
    // ever produced under them), the prompt's non-sexual rubric sections were removed, the
    // graphic-violence second-pass verifier was deleted outright, and the deterministic
    // profanity/category-cue detectors were stopped from running. sexual_violence (rape/sexual
    // assault) is unaffected -- it is one of the eight sexual_* labels, not a violence label, and
    // stays fully enforced. A scan made under the prior version may carry events in categories
    // this deployment no longer reports at all, and must not be presented as though a fresh scan
    // under this version would report the same thing.
    //
    // Bumped again together with BaseAnalysisPromptVersion and the keyword safety net's own
    // SceneCueRegex (DeterministicContentDetector.cs): a real completed scan (Stephen King's
    // IT) missed a passage naming "blowjob"/"blow job" and "clit" outright. See
    // BaseAnalysisPromptVersion's own remarks for the full fix. A scan made under the prior
    // version must be re-scanned to pick this up -- it is not retroactive.
    //
    // Bumped again for SceneCueRegex's substantial widening (anatomy slang, every common
    // name for oral/anal sex, arousal/foreplay language, literary fade-to-sex phrasing) --
    // the keyword safety net is a real part of what this scanner version covers, and a wider
    // net on this rescan can surface a candidate a narrower net's version never would have.
    //
    // Bumped again together with BaseAnalysisPromptVersion: two structural recall fixes, not
    // keyword changes -- ExcludeLoneWeakSingletons' dense-cluster threshold (3 to 2) and
    // NeedsSolReview's rejection-escalation rule (every rejection, not only keyword-safety-
    // net ones, now gets a Sol second opinion). See BaseAnalysisPromptVersion's own remarks
    // for the full reasoning. A scan made under the prior version applied the old, narrower
    // rules and must be re-scanned to pick this up.
    //
    // Bumped again together with BaseAnalysisPromptVersion: sexual_references' prompt
    // definition was rewritten to actually distinguish itself from
    // sexual_suggestive_dialogue, and a keyword-safety-net candidate that fails Terra/Sol's
    // scene bar now falls back to a lighter label instead of vanishing with no event at all.
    // See BaseAnalysisPromptVersion's own remarks for the full reasoning. A scan made under
    // the prior version applied the old prompt wording and the old all-or-nothing scene
    // outcome, and must be re-scanned to pick this up.
    //
    // Bumped again together with BaseAnalysisPromptVersion: a real boundary bug in the
    // keyword-safety-net fallback above, found on a live rescan of this deployment's own
    // test book immediately after shipping it, produced dozens of multi-minute "suggestive
    // dialogue" events for what was really one line each. A scan made under the prior
    // version has these oversized events and must be re-scanned to correct them.
    //
    // Bumped again together with BaseAnalysisPromptVersion: a real listener report on a
    // Carl's Doomsday Scenario scan found the keyword-fallback skip starting measurably
    // after the cue phrase had already begun playing, because the fallback was boundaried
    // to the matched transcript SEGMENT, not the matched WORDS within it. See
    // BaseAnalysisPromptVersion's own remarks for the full fix. A scan made under the prior
    // version has this boundary bug and must be re-scanned to correct it.
    //
    // Bumped to 8.0 together with BaseAnalysisPromptVersion, ContentTaxonomy.EnforcedLabels,
    // and MinimumEventConfidence, at the owner's explicit, permanent request: the eight
    // sexual_* labels narrowed to exactly three (sexual_nudity, the newly-added
    // sexual_explicit_vulgar_scene, sexual_violence). This is not cosmetic -- BuildInput's
    // own prompt text was fully rewritten to match, after a real production scan
    // (A Court of Thorns and Roses Part 2, a genuinely new edition import) proved that
    // narrowing ContentTaxonomy.EnforcedLabels alone was not enough: the response schema's
    // enum was already correctly built from the narrowed ModelEmittableLabels, but the old
    // prompt prose still taught and asked for all eight labels in thousands of words of
    // detailed rubric, and the model kept using the old labels anyway (27
    // sexual_suggestive_dialogue events on that real scan) -- the schema's enum restriction
    // did not override a prompt that still explicitly asked for the old vocabulary. A scan
    // made under any prior version was produced by a materially different prompt and rule
    // and must be re-scanned, not merely re-filtered by taxonomy, to reflect the new rule.
    // Overridable via config (AudioChoice:OpenAI:ScannerVersion) so a parallel test worker
    // (see ScanProcessingLanes.BedrockQwenTest's own remarks) can report a scanner_version
    // that is obviously distinct from production's own default below -- comparing results
    // across two scan_results rows for the same edition only works if their scanner_version
    // values are not identical, and a hardcoded default here left no way to achieve that
    // without hand-editing the shared default for a worker that will likely be torn down.
    //
    // Bumped to 8.1 together with BaseAnalysisPromptVersion (see that constant's own remarks
    // for the fade-to-black/crude-dialogue worked examples) and a real fix to
    // AddUncoveredSexualCandidates' "already covered" check: a real production miss on ACOTAR
    // Part 1 (a dramatized audiobook) showed a single narrow sexual_nudity word-level hit
    // ("along her breasts") silently suppressing the keyword safety net for the ~30-second
    // radius around it, which swallowed a genuine multi-minute sexual_explicit_vulgar_scene
    // (grinding, biting, "moaning my name") that extended well past that radius -- the scanner
    // reported only the single nudity word and missed the entire surrounding scene. The
    // coverage check now only treats scene-capable labels (sexual_complete_scene legacy,
    // sexual_explicit_vulgar_scene, sexual_violence) as proof a window has already been
    // reviewed; sexual_nudity never receives its own scene-boundary review and must never be
    // treated as coverage for a passage around it again. Also fixed DeterministicContentDetector
    // .SceneCueRegex's "between (her/his/their) legs" phrase to also match first-person
    // "between my legs" -- the exact wording in the same missed ACOTAR passage, and common in
    // first-person narration generally. A scan made under the prior version may be missing a
    // real scene a nearby nudity hit silently absorbed, or missing a first-person "between my
    // legs" cue outright; both require a re-scan to correct, not merely a re-filter.
    public string ScannerVersion { get; init; } = "9.3-vampire-feeding-vs-sexual-biting";
    /// <summary>Only jobs in this lane may be claimed by this worker instance.</summary>
    public string ProcessingLane { get; init; } = ScanProcessingLanes.AzureOpenAI;
    /// <summary>
    /// The lowest confidence that may reach a listener as a filter event.
    /// </summary>
    /// <remarks>
    /// The analysis prompt already tells the model to omit anything below this floor, but that
    /// was advisory: nothing enforced it, and no confidence threshold existed anywhere outside
    /// the sexual-scene verifier. Enforcing the number the prompt already states means a
    /// low-confidence guess cannot be presented with the same authority as a firm detection.
    ///
    /// Exact profanity word matches are exempt, because matching a literal word involves no
    /// judgement and is reported at full confidence.
    ///
    /// Lowered from 0.55 to 0.45 together with sexual_suggestive_dialogue's own prompt
    /// expansion (see OpenAIContentAnalysisProvider.BuildInput's innuendo/euphemism remarks):
    /// a passage whose sexual intent is only implied is, by its nature, a passage the model is
    /// less certain about than one that states something outright -- a 0.55 floor was
    /// systematically excluding exactly the subtler, innuendo-level cues this rung exists to
    /// catch, independent of whether the model recognized them at all. The prompt was also
    /// changed to tell the model not to under-score confidence purely because a passage is
    /// implied rather than explicit, so this floor and that instruction move together.
    ///
    /// Raised from 0.45 to 0.6 when the taxonomy narrowed to three labels (see
    /// ScannerVersion's own remarks): that 0.45 floor existed specifically to catch subtle,
    /// implied, innuendo-level sexual_suggestive_dialogue, a label that no longer exists at
    /// all under the new rule. The three remaining labels (sexual_nudity,
    /// sexual_explicit_vulgar_scene, sexual_violence) are all meant to be a genuinely high,
    /// unambiguous bar by design -- a low-confidence guess at any of them is exactly the
    /// kind of over-reporting the new, narrower rule exists to avoid, not something worth
    /// keeping a low floor to still catch.
    /// </remarks>
    public double MinimumEventConfidence { get; init; } = .6;
    public int MaximumRetries { get; init; } = 3;
    public int MaximumJobAttempts { get; init; } = 3;
    // Lowered from 100 after a real production batch of exactly 100 segments measured over
    // 49,500 input tokens against a self-hosted model's 65,536-token context window --
    // this pipeline was originally sized against OpenAI's own 1M-token context (see
    // ComputeAnalysisBatchRanges' remarks), where 100 dense segments was never close to a
    // real constraint. That specific batch never converged: its reported input-token count
    // climbed on every retry (a real, reproducible vLLM/xgrammar accounting behavior under
    // this pipeline's own request shape, confirmed by direct production investigation, not
    // a transient fluke), so no amount of shrinking max_tokens alone could recover it, and
    // it kept failing the whole job outright rather than silently skipping content -- the
    // one failure mode this pipeline's own design (see MaximumSceneEscalationRequestsPerJob's
    // remarks on "the job was stopped rather than scanning part of the audiobook") treats as
    // unacceptable. 60 keeps even an unusually dense, long-dialogue passage comfortably under
    // half the context window, so a real overflow becomes rare rather than a recurring risk
    // for exactly the passages most worth scanning carefully.
    public int MaximumSegmentsPerAnalysisRequest { get; init; } = 60;
    /// <summary>
    /// The furthest a Terra context window may expand outward on each side once it reaches
    /// a sentence boundary. See OpenAIContentAnalysisProvider.MaximumContextExpansionSeconds'
    /// own remarks for why this needed to become configurable rather than staying a fixed
    /// constant: it is a second, independent place a large prompt can form, separate from
    /// MaximumSegmentsPerAnalysisRequest above, and a model with a smaller context window
    /// needs both shrunk together.
    /// </summary>
    public double MaximumContextExpansionSeconds { get; init; } = 60;
    public int MaximumSceneVerificationRequestsPerJob { get; init; } = 50;
    // The strict sexual-content lane escalates every plausible scene candidate.
    // Keep the overall job ceiling bounded by the existing 50-candidate safety cap.
    public int MaximumSceneEscalationRequestsPerJob { get; init; } = 50;
    public int MaximumChunksPerJob { get; init; } = 500;
    public int MaximumTranscriptSegmentsPerJob { get; init; } = 100_000;
    // Moved in step with Ffmpeg's MaximumInputDurationSeconds, 30 hours -> 37 -> 50. This is the
    // separate paid-processing-stage ceiling, and it has to match: it would otherwise reject a file
    // mid-scan that the earlier ffmpeg pre-processing check had already admitted, which wastes the
    // transcription already paid for.
    //
    // Both values are also set in appsettings.json, and configuration wins over these defaults --
    // so changing only the default here has no effect on a deployed build. See the remarks on
    // FfmpegAudioChunkerOptions.MaximumInputDurationSeconds for why 50 hours.
    public double MaximumAudioDurationSeconds { get; init; } = 180_000;
}
