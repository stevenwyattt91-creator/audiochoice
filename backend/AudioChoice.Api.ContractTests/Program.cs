using System.Text;
using System.Text.Json;
using AudioChoice.Api.Contracts;
using AudioChoice.Api.Processing;
using AudioChoice.Api.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

var googleAuth = new ExternalAuthOptions
{
    GoogleClientID = "android-web-client, ios-client,android-web-client"
};
Assert(
    googleAuth.GoogleClientIDs.SequenceEqual(["android-web-client", "ios-client"]),
    "Multiple Google token audiences were not parsed and deduplicated.");

var catalog = new InMemoryScanCatalog();
var fingerprint = new BookFingerprint(
    1,
    "ABC123",
    4,
    60,
    "m4b",
    "Test Book",
    "AudioChoice",
    null,
    null,
    "standard",
    null,
    null);

var result = new ScanResult(
    Array.Empty<ScanEvent>(),
    DateTimeOffset.UtcNow,
    "1.0");

var alcoholMapping = ContentTaxonomy.Mappings["substance_alcohol_use"];
var intoxicationMapping = ContentTaxonomy.Mappings["substance_intoxication"];
var drugMapping = ContentTaxonomy.Mappings["substance_drug_use"];
var graphicViolenceMapping = ContentTaxonomy.Mappings["violence_graphic"];
var sexualReferenceMapping = ContentTaxonomy.Mappings["sexual_references_humor"];
var sexualNudityMapping = ContentTaxonomy.Mappings["sexual_nudity"];
var condensedControls = UserFacingEventPostProcessor.Process([
    new ScanEvent(Guid.NewGuid(), 1, 2, alcoholMapping.CategoryID, alcoholMapping.GroupID,
        alcoholMapping.EventID, 1),
    new ScanEvent(Guid.NewGuid(), 3, 4, intoxicationMapping.CategoryID, intoxicationMapping.GroupID,
        intoxicationMapping.EventID, 1),
    new ScanEvent(Guid.NewGuid(), 5, 6, drugMapping.CategoryID, drugMapping.GroupID,
        drugMapping.EventID, 1),
    new ScanEvent(Guid.NewGuid(), 10, 12, graphicViolenceMapping.CategoryID,
        graphicViolenceMapping.GroupID, graphicViolenceMapping.EventID, 1),
    new ScanEvent(Guid.NewGuid(), 16, 20, graphicViolenceMapping.CategoryID,
        graphicViolenceMapping.GroupID, graphicViolenceMapping.EventID, 1),
    new ScanEvent(Guid.NewGuid(), 30, 31, sexualReferenceMapping.CategoryID,
        sexualReferenceMapping.GroupID, sexualReferenceMapping.EventID, 1),
    new ScanEvent(Guid.NewGuid(), 30, 32, sexualNudityMapping.CategoryID,
        sexualNudityMapping.GroupID, sexualNudityMapping.EventID, 1)
]);
Assert(condensedControls.Count == 7, "User-facing aggregation discarded raw event ranges.");
// Substance-specific aggregation (merging alcohol and drug sub-events into two separate
// controls) was removed when this deployment was permanently narrowed to sexual content only
// (see ContentTaxonomy.EnforcedLabels and UserFacingEventPostProcessor's own remarks).
// Legacy substance_* events from a scan made before that change still exist and still share
// one category, so the generic nearby-event clustering below now groups all three into a
// single control instead of two type-specific ones -- that is current, intended behavior,
// not a regression, and this still exercises that an old scan's legacy events cluster
// sensibly rather than crashing or being dropped.
Assert(condensedControls.Where(item => item.CategoryID == alcoholMapping.CategoryID)
    .Select(item => item.AggregateKey).Distinct().Count() == 1,
    "Nearby legacy substance events were not grouped into one control.");
Assert(condensedControls.Where(item => item.CategoryID == graphicViolenceMapping.CategoryID)
    .Select(item => item.AggregateKey).Distinct().Count() == 1,
    "Nearby violence events were not grouped into one control.");
Assert(condensedControls.Where(item => item.CategoryID == sexualReferenceMapping.CategoryID)
    .Select(item => item.AggregateKey).Distinct().Count() == 1,
    "Simultaneous sexual-content events were not grouped into one control.");
Assert(condensedControls.First(item => item.AggregateKey is not null &&
        item.CategoryID == sexualReferenceMapping.CategoryID).AggregateDisplay ==
    "A character removes clothing or is described without clothing",
    "Grouped sexual controls did not retain a useful, clean explanation.");
Assert(OpenAIContentAnalysisProvider.SafeDescriptionForEvent(
        "sexual_explicit_acts", "A character squeezes a partner's breast.") ==
    "A sexual act is described in explicit detail",
    "Graphic sexual detail reached the user-facing description.");
Assert(OpenAIContentAnalysisProvider.SafeDescriptionForEvent(
        "violence_graphic", "A severed, bloodied head is displayed.") ==
    "Graphic violence described",
    "Graphic violence detail reached the user-facing description.");
Assert(OpenAIContentAnalysisProvider.SafeDescriptionForEvent(
        "self_harm_suicidal_thoughts", "A character considers slitting their throat.") ==
    "Suicidal thoughts described",
    "A self-harm method reached the user-facing description.");

// Real production failure (Empire of the Vampire): the seven-category prompt sometimes asks
// the model for a full crude line in profanityWord rather than a single word -- e.g. "Miss
// Beatrice used to get her butthole bleached and her lady garden lasered," -- and CensorWord
// preserved that string's full length while only masking interior characters, overrunning
// scan_events.aggregate_display's own varchar(100) column and failing the whole job's final
// database write with no earlier chance to catch it.
{
    var longCrudeLine =
        "Miss Beatrice used to get her butthole bleached and her lady garden lasered, " +
        "every single week without fail, rain or shine, war or peace, for forty straight years.";
    Assert(longCrudeLine.Length > 100,
        "Test fixture itself must exceed the database column's own limit to exercise this bug.");
    var censored = OpenAIContentAnalysisProvider.CensorWord(longCrudeLine);
    Assert(
        censored is not null && censored.Length <= 100,
        $"CensorWord produced a {censored?.Length ?? 0}-character result from a " +
        $"{longCrudeLine.Length}-character profanityWord -- this is the exact real " +
        "production failure (Empire of the Vampire) that overran aggregate_display's own " +
        "varchar(100) column and failed a whole scan job's final database write.");

    // A short, ordinary word still censors exactly as before -- this fix must not change
    // behavior for the overwhelmingly common case it was never actually broken for.
    Assert(
        OpenAIContentAnalysisProvider.CensorWord("damn") == "d**n",
        "An ordinary short word's censoring changed unexpectedly.");
    Assert(
        OpenAIContentAnalysisProvider.CensorWord(null) is null,
        "A null profanityWord did not resolve to a null aggregate display.");
}

catalog.SaveResult(fingerprint, result);
Assert(catalog.FindResult(fingerprint) == result, "Fingerprint lookup failed.");
Assert(catalog.RecoverableJobs().Count == 0, "Completed-only catalog reported recoverable jobs.");

var fourthWingPart1 = new BookFingerprint(
    1,
    "3d37a3c485debd42249bc939deed657505d18c939bd43c00dae99e10800916e",
    449954471,
    28800,
    "m4a",
    "Fourth Wing",
    "Rebecca Yarros",
    "The Empyrean",
    1,
    "Dramatized Adaptation",
    null,
    null);
Assert(
    EditionTitleFormatter.Format(fourthWingPart1) == "Fourth Wing (Part 1 of 2) (Dramatized Adaptation)",
    "Fourth Wing Part 1 fallback title was not canonicalized.");

// The other half of the release, repaired by migration 026. It arrived titled plainly, and
// what has to hold is that the structured columns alone produce the full name.
Assert(
    EditionTitleFormatter.Format("Fourth Wing", "Dramatized Adaptation", 2, 2)
        == "Fourth Wing (Part 2 of 2) (Dramatized Adaptation)",
    "Fourth Wing Part 2 did not render from its part and edition columns.");
// That migration also writes the finished title into the row. Formatting has to be idempotent
// or the wording would be appended a second time every time the entry is displayed.
Assert(
    EditionTitleFormatter.Format(
        "Fourth Wing (Part 2 of 2) (Dramatized Adaptation)", "Dramatized Adaptation", 2, 2)
        == "Fourth Wing (Part 2 of 2) (Dramatized Adaptation)",
    "Re-formatting a stored Part 2 title doubled its part or edition wording.");

// The known-work catalogue: one canonical name for every way a file's own tags or
// filename might spell it, replacing what used to be a single hardcoded sha256 check.
Assert(
    KnownWorkCatalog.FindByIdentifier("9798890551030")?.CanonicalTitle == "Fourth Wing",
    "A known ASIN did not resolve to its work.");
Assert(
    KnownWorkCatalog.FindByIdentifier("978-9890551030") is null,
    "An unrelated identifier resolved to a known work.");
Assert(
    KnownWorkCatalog.FindByTitle("A Court of Thorns and Roses [Dramatized Adaptation] (Part 1 of 2)")
        ?.CanonicalTitle == "A Court of Thorns and Roses",
    "A title with part and edition wording did not resolve by title.");
Assert(
    KnownWorkCatalog.FindByTitle(
        "ACourtofThornsandRosesDramatizedAdaptationACourtofThornsandRosesBook1 ep7 (Part 1 of 2)")
        ?.CanonicalTitle == "A Court of Thorns and Roses",
    "A run-together EPUB-derived title did not resolve to its known work.");
Assert(
    KnownWorkCatalog.FindByTitle("A Court of Mist and Fury: A Court of Thorns and Roses, Book 2 (Part 2 of 2)")
        ?.CanonicalTitle == "A Court of Mist and Fury",
    "A series-qualified title resolved to the wrong book in its own series.");
Assert(
    KnownWorkCatalog.FindByTitle("Some Entirely Unrelated Audiobook") is null,
    "An unrelated title matched a known work.");

Assert(
    EditionTitleFormatter.Format(new BookFingerprint(
        1, new string('e', 64), 1_000, 21_846.68, "m4a",
        "1 A Court of Thorns and Roses [Dramatized Adaptation] (Dramatized) (Part 1 of 2) "
            + "(Dramatized Adaptation)",
        "Sarah J. Maas", null, null, null, null, null))
        == "A Court of Thorns and Roses (Part 1 of 2) (Dramatized Adaptation)",
    "A messy real-world ACOTAR title was not normalized to its canonical name.");
Assert(
    EditionTitleFormatter.Format(new BookFingerprint(
        1, new string('f', 64), 1_000, 21_107.5, "m4b",
        "A Court of Thorns and Roses (2 of 2)", "Sarah J. Maas", null, null, null, null, null))
        == "A Court of Thorns and Roses (Part 2 of 2) (Dramatized Adaptation)",
    "An abbreviated '(2 of 2)' title was not resolved to the known work's part and total.");
Assert(
    EditionTitleFormatter.Format(new BookFingerprint(
        1, new string('g', 64), 1_000, 93_855, "audio",
        "King Sorrow", "Joe Hill", "King Sorrow", null, null, null, null),
        productIdentifier: "B0DSCGNTXS")
        == "King Sorrow",
    "A known single-part work gained part wording it does not have.");

// A scan with no author tag but a title specific enough to name a known book must not be
// withheld from Explore for exactly the reason the title already answers.
var acotarNoAuthor = new BookFingerprint(
    1, new string('h', 64), 1_000, 21_846.68, "m4b",
    "ACourtofThornsandRosesDramatizedAdaptationACourtofThornsandRosesBook1 ep7 (Part 1 of 2)",
    null, null, null, null, null, null);
Assert(
    ExploreCatalog.IsPublishable(acotarNoAuthor),
    "A known work with no author tag was withheld as if its title had been guessed.");
Assert(
    ExploreCatalog.Create(acotarNoAuthor, result).Author == "Sarah J. Maas",
    "A known work's author was not supplied for a catalogue entry whose own tag was blank.");
Assert(
    !ExploreCatalog.IsPublishable(acotarNoAuthor with
    {
        WorkTitle = "Some Entirely Unrelated Audiobook With A Real Title But No Author",
    }),
    "An unknown book with no author tag was published; the author gate must still apply "
        + "to titles KnownWorkCatalog cannot vouch for.");

// End to end: the exact messy real-world titles seen live on staging, once canonicalized
// by the title formatter, must collapse into one Explore entry rather than several -- this
// is what makes the fix visible to a listener without a database migration, since
// Deduplicate groups on the formatted title and runs at read time on every request.
var messyAcotarPart2Variant1 = new BookFingerprint(
    1, new string('i', 64), 1_000, 21_107.5, "m4b",
    "A Court of Thorns and Roses (2 of 2)", "Sarah J. Maas", null, null, null, null, null);
var messyAcotarPart2Variant2 = new BookFingerprint(
    1, new string('j', 64), 1_000, 21_107.537, "m4a",
    "A Court of Thorns and Roses: A Court of Thorns and Roses, Book 1 (Part 2 of 2) (Dramatized)",
    "Sarah J. Maas", null, null, null, null, null);
var messyAcotarResult = new ScanResult(
    [new ScanEvent(Guid.NewGuid(), 1, 2, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 1)],
    DateTimeOffset.UtcNow, "test");
var mergedAcotarView = ExploreCatalog.Deduplicate([
    ExploreCatalog.Create(messyAcotarPart2Variant1, messyAcotarResult),
    ExploreCatalog.Create(messyAcotarPart2Variant2, messyAcotarResult),
]);
Assert(
    mergedAcotarView.Count == 1,
    "Two messy real-world spellings of the same ACOTAR part did not collapse into one "
        + "Explore entry once their titles were canonicalized.");
Assert(
    mergedAcotarView[0].Title == "A Court of Thorns and Roses (Part 2 of 2) (Dramatized Adaptation)",
    "The surviving merged ACOTAR entry did not carry the canonical title.");

// The real drift measured off Explore's own catalogue: two copies of one recording, same
// canonical title after formatting, whose reported runtimes still differ by a fraction of a
// percent because one is a re-encode of the other. These used to survive as separate rows
// even after their titles converged, because the merge tolerance was a flat two seconds.
var fourthWingCopy1 = new BookFingerprint(
    1, new string('k', 64), 449_954_471, 28_800, "audio",
    "Fourth Wing (Part 1 of 2) (Dramatized Adaptation)", "Rebecca Yarros",
    "The Empyrean", 1, "Dramatized Adaptation", 1, 2);
var fourthWingCopy2 = new BookFingerprint(
    1, new string('l', 64), 450_760_050, 28_350.682, "m4a",
    "Fourth Wing (Part 1 of 2) (Dramatized Adaptation)", "Rebecca Yarros",
    "Fourth Wing", null, "Dramatized Adaptation", 1, 2);
// This real pair drifts 1.56%, past the 0.2% re-encoding tolerance, so it is deliberately
// left unmerged here for the evidence-based admin duplicate tool (chapter structure, not a
// runtime guess) to resolve with actual proof rather than being folded in on a coincidence.
Assert(
    ExploreCatalog.Deduplicate([
        ExploreCatalog.Create(fourthWingCopy1, messyAcotarResult),
        ExploreCatalog.Create(fourthWingCopy2, messyAcotarResult),
    ]).Count == 2,
    "Two Fourth Wing copies 1.56% apart merged on runtime alone; that drift is too large to "
        + "be re-encoding noise and this pair should be left for evidence-based matching.");

var funnyStoryCopy1 = new BookFingerprint(
    1, new string('m', 64), 1_000, 40_982.854, "audio/x-m4a",
    "Funny Story", "Emily Henry", null, null, null, null, null);
var funnyStoryCopy2 = new BookFingerprint(
    1, new string('n', 64), 1_000, 40_995.7, "application/octet-stream",
    "Funny Story", "Emily Henry", null, null, null, null, null);
Assert(
    ExploreCatalog.Deduplicate([
        ExploreCatalog.Create(funnyStoryCopy1, messyAcotarResult),
        ExploreCatalog.Create(funnyStoryCopy2, messyAcotarResult),
    ]).Count == 1,
    "Two real-world copies of Funny Story, 12.8 seconds apart on an 11-hour runtime, did "
        + "not merge.");

var persistenceFolder = Path.Combine(
    Path.GetTempPath(),
    $"audiochoice-catalog-{Guid.NewGuid()}");
Directory.CreateDirectory(persistenceFolder);
try
{
    var persistencePath = Path.Combine(persistenceFolder, "catalog.json");
    new InMemoryScanCatalog(persistencePath).SaveResult(fingerprint, result);
    var reloadedCatalog = new InMemoryScanCatalog(persistencePath);
    Assert(
        reloadedCatalog.FindResult(fingerprint)?.ScannerVersion == result.ScannerVersion,
        "Persistent scan result did not survive catalog reload.");
}
finally
{
    Directory.Delete(persistenceFolder, true);
}

var accountFolder = Path.Combine(Path.GetTempPath(), $"audiochoice-accounts-{Guid.NewGuid()}");
try
{
    var accountPath = Path.Combine(accountFolder, "accounts.json");
    var accounts = new FileAccountStore(accountPath);
    var registration = accounts.Register(new RegisterRequest("reader@example.com", "correct-horse-battery-staple", "Reader"));
    Assert(registration is not null, "Email registration failed.");
    Assert(accounts.Authenticate(registration!.Response.AccessToken)?.Email == "reader@example.com", "Session authentication failed.");
    Assert(accounts.VerifyEmail(registration.Verification.Token), "Email verification failed.");
    Assert(!accounts.VerifyEmail(registration.Verification.Token), "Email verification token was reusable.");
    Assert(accounts.Login(new LoginRequest("reader@example.com", "wrong-password-value")) is null, "Incorrect password was accepted.");
    Assert(new FileAccountStore(accountPath).Login(new LoginRequest("reader@example.com", "correct-horse-battery-staple")) is not null, "Account did not survive reload.");
    var reset = accounts.CreatePasswordReset("reader@example.com");
    Assert(reset is not null, "Password reset token was not created.");
    Assert(accounts.ResetPassword(reset!.Token, "new-correct-horse-battery-staple"), "Password reset failed.");
    Assert(!accounts.ResetPassword(reset.Token, "another-correct-horse-battery-staple"), "Password reset token was reusable.");
    Assert(accounts.Authenticate(registration.Response.AccessToken) is null, "Password reset did not invalidate the old session.");
    Assert(accounts.Login(new LoginRequest("reader@example.com", "correct-horse-battery-staple")) is null, "Old password remained valid.");
    var newSession = accounts.Login(new LoginRequest("reader@example.com", "new-correct-horse-battery-staple"));
    Assert(newSession is not null, "New password was not accepted.");
    accounts.Logout(newSession!.AccessToken);
    Assert(accounts.Authenticate(newSession.AccessToken) is null, "Logged-out session remained active.");
}
finally
{
    if (Directory.Exists(accountFolder)) Directory.Delete(accountFolder, true);
}

var libraryFolder = Path.Combine(Path.GetTempPath(), $"audiochoice-library-{Guid.NewGuid()}");
try
{
    var libraryPath = Path.Combine(libraryFolder, "library.json");
    var library = new FileUserLibraryStore(libraryPath);
    var firstUser = Guid.NewGuid();
    var secondUser = Guid.NewGuid();
    var book = library.Upsert(firstUser, new LibraryBookUpsertRequest(
        fingerprint, "Test Book", "AudioChoice", "Narrator", null));
    Assert(library.List(firstUser).Single().ID == book.ID, "Library book was not stored.");
    Assert(library.List(secondUser).Count == 0, "Library data leaked to another user.");

    var progressed = library.UpdateProgress(
        firstUser, book.ID, new PlaybackProgressRequest(123.5, false));
    Assert(progressed?.PlaybackPositionSeconds == 123.5, "Playback progress was not saved.");
    Assert(library.UpdateProgress(
        secondUser, book.ID, new PlaybackProgressRequest(999, false)) is null,
        "Another user changed playback progress.");

    var bookmark = library.AddBookmark(
        firstUser, book.ID, new BookmarkCreateRequest(120, "Important", "A note"));
    Assert(bookmark is not null, "Bookmark was not saved.");
    Assert(library.ListBookmarks(secondUser, book.ID) is null, "Bookmarks leaked to another user.");
    Assert(!library.DeleteBookmark(secondUser, bookmark!.ID), "Another user deleted a bookmark.");
    Assert(new FileUserLibraryStore(libraryPath).List(firstUser).Single()
        .PlaybackPositionSeconds == 123.5, "Library state did not survive reload.");
}
finally
{
    if (Directory.Exists(libraryFolder)) Directory.Delete(libraryFolder, true);
}

var authorizationRequest = new CloudUploadAuthorizationRequest(
    fingerprint,
    "test.m4b",
    "audio/mp4",
    4);

var scanOwner = Guid.NewGuid();
var upload = catalog.CreateUpload(
    scanOwner,
    authorizationRequest,
    DateTimeOffset.UtcNow.AddMinutes(15),
    "token");

var expiredUpload = catalog.CreateUpload(
    scanOwner,
    authorizationRequest,
    DateTimeOffset.UtcNow.AddMinutes(-1),
    "expired-token");
Assert(
    catalog.ExpiredUploads(DateTimeOffset.UtcNow).Any(value => value.ID == expiredUpload.ID),
    "Expired upload was not offered for cleanup.");
Assert(catalog.MarkUploadDeleted(expiredUpload.ID), "Expired upload was not marked deleted.");

Assert(
    catalog.CreateJob(scanOwner, upload.ID, fingerprint) is null,
    "An incomplete upload created a scan job.");

Assert(
    catalog.MarkUploaded(upload.ID, "/private/test.audio"),
    "Upload completion was not recorded.");

Assert(
    catalog.CreateJob(Guid.NewGuid(), upload.ID, fingerprint) is null,
    "Another user created a scan job for an upload they do not own.");

var job = catalog.CreateJob(scanOwner, upload.ID, fingerprint);
Assert(job?.Status == CloudScanStatus.Queued, "Queued job creation failed.");
Assert(catalog.FindJob(job!.ID) == job, "Job lookup failed.");
Assert(catalog.CanAccessJob(job.ID, scanOwner), "Scan owner could not access the job.");

var follower = Guid.NewGuid();
var followerUpload = catalog.CreateUpload(
    follower, authorizationRequest, DateTimeOffset.UtcNow.AddMinutes(15), "follower-token");
Assert(catalog.MarkUploaded(followerUpload.ID, "/private/follower.audio"),
    "Follower upload completion was not recorded.");
var sharedJob = catalog.CreateJob(follower, followerUpload.ID, fingerprint);
Assert(sharedJob?.ID == job.ID, "Duplicate work was created for the same fingerprint.");
Assert(catalog.CanAccessJob(job.ID, follower), "Scan follower could not access the shared job.");
Assert(!catalog.CanAccessJob(job.ID, Guid.NewGuid()), "Unrelated user could access the scan job.");

Assert(
    catalog.SetJobStatus(job.ID, CloudScanStatus.Processing),
    "Processing status was not saved.");

Assert(
    catalog.CompleteJob(job.ID, result),
    "Completed scan result was not saved.");

Assert(
    catalog.FindJob(job.ID)?.Status == CloudScanStatus.Completed,
    "Completed job status lookup failed.");

var queue = new ScanJobQueue();
Assert(queue.TryQueue(job.ID), "Scan job was not queued.");
Assert(!queue.TryQueue(job.ID), "Duplicate scan job was queued.");
Assert(await queue.Dequeue(CancellationToken.None) == job.ID, "Wrong scan job dequeued.");
queue.Renew(job.ID);
queue.Complete(job.ID);

var transcriptStore = new CapturingTranscriptStore();
var pipeline = new ScanPipeline(
    new FakeAudioChunker(),
    new FakeTranscriptionProvider(),
    new FakeAnalysisProvider(),
    transcriptStore,
    new OpenAIProcessingOptions());

var pipelineResult = await pipeline.Process(
    upload with { IsUploaded = true, StoredPath = "/private/test.audio" },
    null,
    CancellationToken.None);

Assert(
    transcriptStore.Transcript?.Segments.Single().StartTime == 10,
    "Chunk timestamp offset was not applied.");
// Whisper's word timings are relative to the chunk it transcribed, exactly like the segment
// they sit inside. Only the segment bounds used to be shifted to absolute audiobook time,
// which left every word in a chunk after the first pointing at the wrong place in the audio
// once flattened out of its segment by TranscriptWordLocator, DeterministicContentDetector,
// or ReaderAlignment.
Assert(
    transcriptStore.Transcript?.Segments.Single().Words?.Single().StartTime == 10,
    "Chunk timestamp offset was not applied to word-level timings.");
Assert(
    transcriptStore.SaveCount == 2 && transcriptStore.Transcript?.IsComplete == true,
    "Partial and completed transcript checkpoints were not saved.");
Assert(
    pipelineResult.ScannerVersion == "contract-test",
    "Pipeline scanner version was not returned.");

// The materialized path (what ScanWorker actually runs against real uploads) offsets each
// chunk's segments to absolute audiobook time separately from the streaming path above.
// This must apply to word-level timings too, or every word past the first chunk resolves to
// the wrong position once flattened out of its segment by TranscriptWordLocator,
// DeterministicContentDetector, or ReaderAlignment.
var materializedTranscriptStore = new CapturingTranscriptStore();
var materializedPipeline = new ScanPipeline(
    new TwoChunkMaterializedAudioChunker(),
    new ChunkRelativeTranscriptionProvider(),
    new FakeAnalysisProvider(),
    materializedTranscriptStore,
    new OpenAIProcessingOptions { TranscriptionWorkers = 1, TranscriptionConcurrencyPerWorker = 1 },
    new ConcurrentChunkTranscriber(
        new ChunkRelativeTranscriptionProvider(),
        new OpenAIProcessingOptions { TranscriptionWorkers = 1, TranscriptionConcurrencyPerWorker = 1 },
        NullLogger<ConcurrentChunkTranscriber>.Instance));

await materializedPipeline.Process(
    upload with { IsUploaded = true, StoredPath = "/private/materialized-test.audio" },
    null,
    CancellationToken.None);

var materializedSegments = materializedTranscriptStore.Transcript!.Segments
    .OrderBy(segment => segment.StartTime)
    .ToArray();
Assert(
    materializedSegments.Length == 2,
    "Materialized pipeline did not produce one segment per chunk.");
Assert(
    materializedSegments[0].StartTime == 1 && materializedSegments[0].Words?.Single().StartTime == 1,
    "First chunk's segment/word timing should already be near-absolute with no meaningful offset.");
Assert(
    materializedSegments[1].StartTime == 601,
    "Materialized pipeline did not offset the second chunk's segment to absolute time.");
Assert(
    materializedSegments[1].Words?.Single().StartTime == 601 &&
    materializedSegments[1].Words?.Single().EndTime == 602,
    "Materialized pipeline did not offset the second chunk's word timings to absolute time; " +
    "they were left relative to the chunk, which is where they resolve to the wrong audio position.");

// A real production regression this covers: a saved transcript written before this
// pipeline requested word-level timing has every segment's Words null.
// OpenAIContentAnalysisProvider.AnchorToTranscript requires word timing to confirm a
// model-proposed event's quote actually exists in the transcript before admitting it --
// with none available, that check can never succeed, so a real rescan of a word-less
// transcript silently discarded every sexual/violence/substance/blasphemy/self-harm event
// one at a time while deterministic profanity (which never anchors against words) sailed
// through untouched, producing a "successful" scan containing only profanity. The fix
// under test: a saved transcript with no word timing at all must be treated the same as a
// missing one -- forced through a real re-transcription rather than reused as-is.
{
    var wordlessTranscript = new PrivateTranscript(
        "1.0", "en", "old-transcriber-before-word-timing", DateTimeOffset.UtcNow,
        [new TranscriptSegment(0, 5, "some narration with no word timing at all", Words: null)],
        IsComplete: true);
    var wordlessStore = new CapturingTranscriptStore(wordlessTranscript);
    var reTranscribingPipeline = new ScanPipeline(
        new FakeAudioChunker(),
        new FakeTranscriptionProvider(),
        new FakeAnalysisProvider(),
        wordlessStore,
        new OpenAIProcessingOptions());

    await reTranscribingPipeline.Process(
        upload with { IsUploaded = true, StoredPath = "/private/wordless-test.audio" },
        null,
        CancellationToken.None);

    Assert(
        wordlessStore.Transcript?.TranscriptionModel == "fake-transcriber",
        "A saved transcript with no word-level timing was reused as-is instead of being " +
        "re-transcribed -- this is the exact gap that let a real rescan silently discard " +
        "every non-profanity event and report a misleadingly successful, profanity-only " +
        "result.");
    Assert(
        wordlessStore.Transcript?.Segments.Count > 0 &&
        wordlessStore.Transcript.Segments.All(segment => segment.Words?.Count > 0),
        "Re-transcribing a word-less saved transcript did not produce word-level timing.");
}

// The companion failure mode: a word-less saved transcript whose original audio upload has
// already been cleaned up (see TemporaryAudioCleanupService) cannot be silently recovered by
// a rescan at all. This must fail loudly with an actionable message telling whoever queued
// the rescan to re-upload the original file -- not the generic "neither a transcript nor an
// upload" message a genuinely first-time scan gets, and not a silent fallback to the
// word-less data that caused the original bug.
{
    var wordlessTranscript = new PrivateTranscript(
        "1.0", "en", "old-transcriber-before-word-timing", DateTimeOffset.UtcNow,
        [new TranscriptSegment(0, 5, "some narration with no word timing at all", Words: null)],
        IsComplete: true);
    var noAudioPipeline = new ScanPipeline(
        new FakeAudioChunker(),
        new FakeTranscriptionProvider(),
        new FakeAnalysisProvider(),
        new CapturingTranscriptStore(wordlessTranscript),
        new OpenAIProcessingOptions());

    var threw = false;
    try
    {
        await noAudioPipeline.Process(
            upload with { IsUploaded = false, StoredPath = null },
            null,
            CancellationToken.None);
    }
    catch (InvalidOperationException error)
    {
        threw = true;
        Assert(
            error.Message.Contains("Re-upload the original audio file"),
            "A word-less transcript with no recoverable audio did not explain that the " +
            "original file needs to be re-uploaded. Message: " + error.Message);
    }
    Assert(threw, "A word-less saved transcript with no audio to re-transcribe from did not " +
        "fail loudly.");
}

var temporaryAudio = Path.GetTempFileName();
var chunkPaths = new List<string>();
var chunks = new List<AudioChunk>();

try
{
    var chunker = new FfmpegAudioChunker(
        new FakeProcessRunner(1201),
        new FfmpegAudioChunkerOptions
        {
            ChunkDurationSeconds = 600,
            OverlapSeconds = 2
        });

    await foreach (var chunk in chunker.CreateChunks(
        temporaryAudio,
        CancellationToken.None))
    {
        Assert(File.Exists(chunk.FilePath), "Chunk was deleted before consumption.");
        chunks.Add(chunk);
        chunkPaths.Add(chunk.FilePath);
    }
}
finally
{
    File.Delete(temporaryAudio);
}

Assert(chunks.Count == 3, "FFmpeg chunk count was incorrect.");
Assert(chunks[1].StartTime == 598, "Chunk overlap was not applied.");
Assert(chunks[2].EndTime == 1201, "Final chunk exceeded audiobook duration.");
Assert(chunkPaths.All(path => !File.Exists(path)), "Temporary chunks were not deleted.");

Assert(
    ContentTaxonomy.Mappings["profanity"].EventID ==
        Guid.Parse("21100000-0000-0000-0000-000000000001"),
    "Backend taxonomy IDs changed unexpectedly.");

var completeSceneMapping = ContentTaxonomy.Mappings["sexual_explicit_acts"];
var joinedSceneEvents = SceneEventPostProcessor.Process(
    [
        new ScanEvent(Guid.NewGuid(), 100, 180, completeSceneMapping.CategoryID,
            completeSceneMapping.GroupID, completeSceneMapping.EventID, .91, "scene-a"),
        new ScanEvent(Guid.NewGuid(), 165, 260, completeSceneMapping.CategoryID,
            completeSceneMapping.GroupID, completeSceneMapping.EventID, .95, "scene-b")
    ],
    [new TranscriptSegment(0, 600, "Test transcript")]);
Assert(joinedSceneEvents.Count == 1, "Overlapping sexual scene ranges were not joined.");
// No flat padding either side any more: with no word timing supplied here (a transcript
// saved before word timings existed), the merge falls back to the cluster's own raw range
// rather than inventing a pad. The word-snapped case, where a real boundary moves to the
// nearest actual word instead of a flat number of seconds, is exercised separately below.
Assert(joinedSceneEvents[0].StartTime == 100 && joinedSceneEvents[0].EndTime == 260,
    "A joined sexual scene with no transcript word timing available did not fall back to " +
    "its own unpadded raw range.");
Assert(joinedSceneEvents[0].SafeDescription == "Sustained sexual activity",
    "Sexual scene safe description fallback was not applied.");

// The word-snapped case: a merged scene's boundary moves to the transcript's own nearest
// word rather than a flat number of seconds, and does so independently on each side.
var snapWordedSegment = new TranscriptSegment(0, 600, "words around the scene", new[]
{
    new TranscriptWord("Before", 96.0, 96.8),
    new TranscriptWord("the", 96.8, 97.0),
    new TranscriptWord("scene", 97.0, 99.4), // spans the raw start of 100
    new TranscriptWord("begins.", 99.4, 100.6),
    new TranscriptWord("Afterward", 259.0, 261.5), // spans the raw end of 260
    new TranscriptWord("she", 261.5, 262.0),
    new TranscriptWord("left.", 262.0, 262.6),
});
var snappedSceneEvents = SceneEventPostProcessor.Process(
    [
        new ScanEvent(Guid.NewGuid(), 100, 180, completeSceneMapping.CategoryID,
            completeSceneMapping.GroupID, completeSceneMapping.EventID, .91, "snap-scene-a"),
        new ScanEvent(Guid.NewGuid(), 165, 260, completeSceneMapping.CategoryID,
            completeSceneMapping.GroupID, completeSceneMapping.EventID, .95, "snap-scene-b")
    ],
    [snapWordedSegment]);
Assert(snappedSceneEvents.Count == 1, "Overlapping sexual scene ranges were not joined.");
// Nearest word start to the raw 100 is "begins."'s own start (99.4); nearest word end to
// the raw 260 is "Afterward"'s own end (261.5).
Assert(
    snappedSceneEvents[0].StartTime == 99.4 && snappedSceneEvents[0].EndTime == 261.5,
    $"A merged scene's boundary did not snap to the transcript's own nearest word on each " +
    $"side (got {snappedSceneEvents[0].StartTime}-{snappedSceneEvents[0].EndTime}).");

// Sentence-boundary merge: replaces a flat 45-second gap. Two candidates close in time but
// separated by a complete, ordinary sentence must NOT merge -- this is the exact fault a
// tester reported, two brief encounters swallowed into one long skip because they happened
// to fall within a flat time window of each other.
var cleanSentenceBetween = SceneEventPostProcessor.Process(
    [
        new ScanEvent(Guid.NewGuid(), 80, 110, completeSceneMapping.CategoryID,
            completeSceneMapping.GroupID, completeSceneMapping.EventID, .91, "sentence-scene-a",
            "Sustained intimate encounter"),
        new ScanEvent(Guid.NewGuid(), 120, 140, completeSceneMapping.CategoryID,
            completeSceneMapping.GroupID, completeSceneMapping.EventID, .95, "sentence-scene-b",
            "Sustained intimate encounter")
    ],
    [new TranscriptSegment(0, 200, "surrounding narration"),
        new TranscriptSegment(110, 120, "He left the room. Morning came quickly.")]);
Assert(cleanSentenceBetween.Count == 2,
    "Two scene candidates separated by a complete, unrelated sentence were merged into one " +
    "skip despite being only ten seconds apart -- a flat time gap is driving the result " +
    "instead of the transcript's own content.");

// The same two candidates with only a trailing fragment between them -- no terminator at
// all -- must still merge, because nothing in the gap is a complete sentence of its own.
var fragmentBetween = SceneEventPostProcessor.Process(
    [
        new ScanEvent(Guid.NewGuid(), 80, 110, completeSceneMapping.CategoryID,
            completeSceneMapping.GroupID, completeSceneMapping.EventID, .91, "fragment-scene-a",
            "Sustained intimate encounter"),
        new ScanEvent(Guid.NewGuid(), 120, 140, completeSceneMapping.CategoryID,
            completeSceneMapping.GroupID, completeSceneMapping.EventID, .95, "fragment-scene-b",
            "Sustained intimate encounter")
    ],
    [new TranscriptSegment(0, 200, "surrounding narration"),
        new TranscriptSegment(110, 120, "and then, breathless--")]);
Assert(fragmentBetween.Count == 1,
    "Two scene candidates separated only by a trailing fragment with no sentence end were " +
    "not merged, even though nothing complete separates them.");

// Two candidates with no gap at all (back to back or overlapping) merge regardless -- there
// is no transcript text between them to contain a sentence in the first place.
var adjacentCandidates = SceneEventPostProcessor.Process(
    [
        new ScanEvent(Guid.NewGuid(), 100, 120, completeSceneMapping.CategoryID,
            completeSceneMapping.GroupID, completeSceneMapping.EventID, .91, "adjacent-scene-a",
            "Brief intimate encounter"),
        new ScanEvent(Guid.NewGuid(), 120, 140, completeSceneMapping.CategoryID,
            completeSceneMapping.GroupID, completeSceneMapping.EventID, .95, "adjacent-scene-b",
            "Sustained intimate encounter")
    ],
    [new TranscriptSegment(0, 200, "continuous narration throughout")]);
Assert(adjacentCandidates.Count == 1,
    "Two immediately adjacent scene candidates with no transcript text between them were " +
    "not merged.");

// A sentence ending in an abbreviation or initial ("Mr. Adams") must not be mistaken for a
// sentence break, or ordinary prose would fragment scenes that should stay merged.
var abbreviationBetween = SceneEventPostProcessor.Process(
    [
        new ScanEvent(Guid.NewGuid(), 80, 110, completeSceneMapping.CategoryID,
            completeSceneMapping.GroupID, completeSceneMapping.EventID, .91, "abbrev-scene-a",
            "Sustained intimate encounter"),
        new ScanEvent(Guid.NewGuid(), 120, 140, completeSceneMapping.CategoryID,
            completeSceneMapping.GroupID, completeSceneMapping.EventID, .95, "abbrev-scene-b",
            "Sustained intimate encounter")
    ],
    [new TranscriptSegment(0, 200, "surrounding narration"),
        new TranscriptSegment(110, 120, "Mr. Adams knocked")]);
Assert(abbreviationBetween.Count == 1,
    "An abbreviation's full stop between two scene candidates was mistaken for a genuine " +
    "sentence end, splitting a merge that should have held.");

// Terra's model-input context window: sized by sentence structure, never a flat number of
// seconds, and this window must never become a stored boundary -- only used to decide what
// text the model reads.
{
    var contextSegments = new[]
    {
        new TranscriptSegment(0, 10, "Long before this, they had argued in the kitchen."),
        new TranscriptSegment(10, 35, "That had nothing at all to do with what came after."),
        new TranscriptSegment(35, 45, "She crossed the room toward him"), // no terminator: mid-thought
        new TranscriptSegment(45, 55, "and kissed him without a word."),
        new TranscriptSegment(55, 65, "Later they lay together, breathing slowly."),
        new TranscriptSegment(65, 95, "Morning came much later, well after the ordinary day began."),
        new TranscriptSegment(95, 105, "He made coffee while she dressed."),
    };

    // The candidate spans 40-60, inside the "she crossed the room... breathing slowly"
    // passage. Backward, the nearest sentence boundary ("...argued in the kitchen.",
    // 0-10) sits 30+ seconds away -- past the minimum floor -- so the window stops there
    // rather than reading further back into unrelated narration still further out.
    // Forward, "Morning came..." (65-95) is the nearest sentence boundary past the floor,
    // so the window stops there rather than continuing into the coffee line.
    var context = OpenAIContentAnalysisProvider.SentenceBoundedContext(40, 60, contextSegments);
    Assert(
        context.Count > 0 && context[0].StartTime == 10,
        $"Terra's context window did not stop expanding backward at the nearest sentence " +
        $"boundary past the minimum floor (started at {context.FirstOrDefault()?.StartTime}).");
    Assert(
        context[^1].EndTime == 95,
        $"Terra's context window did not stop expanding forward at the nearest sentence " +
        $"boundary past the minimum floor (ended at {context[^1].EndTime}).");

    // A real production miss (Empire of the Vampire): a single short, complete sentence
    // immediately adjacent to the flagged span -- "her breath coming quicker as I slipped
    // to my knees." -- stopped the window after reading almost nothing on that side,
    // handing Terra a two-line fragment with none of the scene's own escalation visible on
    // either edge. A sentence boundary within the minimum floor of the candidate must not
    // stop expansion; the window must keep going until it reaches one past the floor (or
    // the outer cap), so a single short sentence right at the edge cannot defeat the whole
    // point of expanding for context.
    var shortAdjacentSentence = new[]
    {
        new TranscriptSegment(0, 10, "The buildup had been going on for a while now."),
        new TranscriptSegment(10, 20, "Tension had been rising between them for a while."),
        new TranscriptSegment(60, 65, "She breathed quicker now."), // complete sentence, 5s before candidate
        new TranscriptSegment(65, 75, "He ran his hands slowly along her skin"), // candidate
        new TranscriptSegment(75, 80, "as she arched against him."), // complete sentence, 5s after candidate
        new TranscriptSegment(80, 110, "Everything that happened next stayed between only the two of them."),
        new TranscriptSegment(110, 150, "Much later, morning arrived, bright and ordinary and ending the moment for good."),
    };
    var minimalFragment = OpenAIContentAnalysisProvider.SentenceBoundedContext(65, 75, shortAdjacentSentence);
    Assert(
        minimalFragment.Count > 3,
        $"A single short sentence immediately adjacent to the candidate defeated the " +
        $"minimum context floor, handing Terra a bare fragment ({minimalFragment.Count} " +
        "segment(s)) with none of the surrounding scene visible -- the real production " +
        "miss this fix exists to correct.");

    // A candidate whose surrounding text has no sentence terminator at all within the cap
    // must still stop at the cap rather than reading indefinitely.
    var unpunctuated = Enumerable.Range(0, 20)
        .Select(i => new TranscriptSegment(i * 10, i * 10 + 10, $"word{i} continues without end"))
        .ToArray();
    var cappedContext = OpenAIContentAnalysisProvider.SentenceBoundedContext(95, 105, unpunctuated);
    Assert(
        cappedContext[0].StartTime >= 95 - 60 && cappedContext[^1].EndTime <= 105 + 60,
        "An unpunctuated passage's context window expanded past its capped ceiling.");
    Assert(
        cappedContext[0].StartTime > 95 - 60 - 10 && cappedContext[^1].EndTime < 105 + 60 + 10,
        "An unpunctuated passage's context window did not reach its capped ceiling at all.");
}

// Sol's own boundary rule: a quote-confirmed start, a claimed end no earlier than that
// start, then up to one second of allowance on each side snapped to the nearest actual word.
{
    var solWords = new TranscriptSegment(
        500, 512, "She paused, then leaned in and kissed him slowly by the fire.", new[]
        {
            new TranscriptWord("She", 500.0, 500.3),
            new TranscriptWord("paused,", 500.3, 500.8),
            new TranscriptWord("then", 500.8, 501.0),
            new TranscriptWord("leaned", 501.0, 501.4),
            new TranscriptWord("in", 501.4, 501.6),
            new TranscriptWord("and", 501.6, 501.8),
            new TranscriptWord("kissed", 501.8, 502.3),
            new TranscriptWord("him", 502.3, 502.5),
            new TranscriptWord("slowly", 502.5, 503.0),
            new TranscriptWord("by", 503.0, 503.2),
            new TranscriptWord("the", 503.2, 503.4),
            new TranscriptWord("fire.", 503.4, 503.9),
        });

    // A slightly imprecise proposed timestamp still resolves to the exact confirmed word
    // boundary, expanded by at most one second and snapped to the nearest real word.
    var resolved = OpenAIContentAnalysisProvider.ResolveConfirmedSceneBoundary(
        501.0, 502.6, [solWords]);
    Assert(
        resolved.Start == 500.8, // one second back from 501.0 reaches "then" (500.8-501.0)
        $"Sol's confirmed start did not expand by up to one second and snap to the nearest " +
        $"word (got {resolved.Start}).");
    Assert(
        resolved.End == 503.0, // one second forward from 502.6 reaches "slowly"'s own end (503.0)
        $"Sol's confirmed end did not expand by up to one second and snap to the nearest " +
        $"word (got {resolved.End}).");

    // A claimed end earlier than the confirmed start must never produce an inverted range.
    var invertedGuard = OpenAIContentAnalysisProvider.ResolveConfirmedSceneBoundary(
        502.3, 500.0, [solWords]);
    Assert(
        invertedGuard.End >= invertedGuard.Start,
        "A claimed end earlier than the confirmed start produced an inverted final range.");

    // The full decision, including rejection: a quote that actually exists in the
    // transcript confirms and finalizes; an empty quote, or one that does not appear
    // anywhere in the supplied transcript, is rejected outright rather than falling back
    // to some other range -- a finalized boundary this pipeline cannot confirm must not
    // reach a listener presented as confirmed.
    var confirmedByQuote = OpenAIContentAnalysisProvider.TryConfirmSceneBoundary(
        "leaned in and kissed him", 502.6, [solWords]);
    Assert(
        confirmedByQuote is not null,
        "A quote that genuinely exists in the transcript was not confirmed.");

    var rejectedForNoQuote = OpenAIContentAnalysisProvider.TryConfirmSceneBoundary(
        "", 502.6, [solWords]);
    Assert(
        rejectedForNoQuote is null,
        "An escalation with no supporting quote at all was confirmed instead of rejected.");

    var rejectedForFabricatedQuote = OpenAIContentAnalysisProvider.TryConfirmSceneBoundary(
        "words that never appear in this transcript at all", 502.6, [solWords]);
    Assert(
        rejectedForFabricatedQuote is null,
        "A quote absent from the transcript entirely was confirmed instead of rejected -- " +
        "this is exactly the fabricated-evidence case the rejection exists to catch.");
}

// Luna batching: reduced overlap and paragraph/sentence-aligned boundaries instead of a
// fixed segment count.
{
    // A transcript with a clear sentence break near the fixed target boundary: the batch
    // should land on that break rather than the arbitrary fixed count.
    var sentenceAlignedSegments = Enumerable.Range(0, 20)
        .Select(i => new TranscriptSegment(
            i * 10, i * 10 + 10,
            i == 7 ? "And that was the end of it." : $"Segment {i} continues the story"))
        .ToArray();
    var alignedRanges = OpenAIContentAnalysisProvider.ComputeAnalysisBatchRanges(
        sentenceAlignedSegments, batchSize: 10);
    Assert(
        alignedRanges.Count > 0 && alignedRanges[0].EndExclusive == 8,
        $"The first batch did not land on the nearby sentence boundary at segment index 7 " +
        $"(got EndExclusive={alignedRanges.FirstOrDefault().EndExclusive}).");

    // Total coverage: every segment must still be covered by at least one batch, even with
    // natural-break adjustment.
    var maxCovered = alignedRanges.Max(range => range.EndExclusive);
    Assert(
        maxCovered == sentenceAlignedSegments.Length,
        $"Paragraph-aligned batching left segments uncovered (covered up to {maxCovered} of " +
        $"{sentenceAlignedSegments.Length}).");

    // Reduced overlap: two consecutive batches over a long, unpunctuated transcript (so no
    // natural break shifts the boundary) share close to 15% of a batch, not 50%.
    var unpunctuatedSegments = Enumerable.Range(0, 40)
        .Select(i => new TranscriptSegment(i * 10, i * 10 + 10, $"word{i} continues without end"))
        .ToArray();
    var unpunctuatedRanges = OpenAIContentAnalysisProvider.ComputeAnalysisBatchRanges(
        unpunctuatedSegments, batchSize: 10);
    Assert(unpunctuatedRanges.Count >= 2, "Expected at least two batches over 40 segments.");
    var firstBatchOverlap = unpunctuatedRanges[0].EndExclusive - unpunctuatedRanges[1].StartIndex;
    Assert(
        firstBatchOverlap is >= 0 and <= 3,
        $"Batch overlap was {firstBatchOverlap} segments against a batch size of 10, which is " +
        "no longer close to the intended 15% (roughly 1-2 segments), not the old 50%.");

    // Empty transcript produces no batches rather than throwing.
    Assert(
        OpenAIContentAnalysisProvider.ComputeAnalysisBatchRanges([], batchSize: 10).Count == 0,
        "An empty transcript produced a batch range instead of none.");
}

// First-pass sexual-content double-check: a real production regression. The same batch,
// sent unchanged, escalated a passage to sexual_implied_activity on one run and stayed at
// sexual_suggestive_dialogue -- the ladder's lowest rung -- on a re-run, from ordinary
// model sampling variance on a genuinely close call. HasSexualContentEvent decides whether
// a batch needs the second, independent call at all; MergeSexualContentEvents combines the
// two answers as a union once it does.
{
    // A batch with no sexual-content label at all does not need the second call.
    var nonSexualPayload = new OpenAIContentAnalysisProvider.AnalysisPayload([
        new OpenAIContentAnalysisProvider.ClassifiedEvent(
            "violence_graphic", 10, 20, 0.9, "Graphic violence described", null, "quote")
    ]);
    Assert(
        !OpenAIContentAnalysisProvider.HasSexualContentEvent(nonSexualPayload),
        "A batch with no sexual-content label was flagged as needing the second first-pass call.");

    // A batch with even one sexual-content label, at any rung, does.
    var sexualPayload = new OpenAIContentAnalysisProvider.AnalysisPayload([
        new OpenAIContentAnalysisProvider.ClassifiedEvent(
            "sexual_suggestive_dialogue", 10, 20, 0.85, "Suggestive dialogue occurs", null, "quote")
    ]);
    Assert(
        OpenAIContentAnalysisProvider.HasSexualContentEvent(sexualPayload),
        "A batch with a sexual-content label was not flagged as needing the second first-pass call.");

    // The real regression this fix closes: the first call only reaches the ladder's lowest
    // rung for a passage; the second, independent call correctly escalates the identical
    // passage. The merge must keep the escalation, not just the first call's own answer.
    var firstCallUnderReports = new OpenAIContentAnalysisProvider.AnalysisPayload([
        new OpenAIContentAnalysisProvider.ClassifiedEvent(
            "sexual_suggestive_dialogue", 19948.4, 19951.4,
            0.85, "A character bites another's neck", null, "and bit my neck")
    ]);
    var secondCallEscalates = new OpenAIContentAnalysisProvider.AnalysisPayload([
        new OpenAIContentAnalysisProvider.ClassifiedEvent(
            "sexual_suggestive_dialogue", 19948.4, 19951.4,
            0.85, "A character bites another's neck", null, "and bit my neck"),
        new OpenAIContentAnalysisProvider.ClassifiedEvent(
            "sexual_implied_activity", 20001.8, 20003.4,
            0.9, "A character grinds against another", null, "grind my hips against his")
    ]);
    var merged = OpenAIContentAnalysisProvider.MergeSexualContentEvents(
        firstCallUnderReports, secondCallEscalates);
    // Both calls' sexual-content events are kept, including the suggestive event both
    // calls agreed on -- deduplication by StableKey happens later, in Analyze() itself,
    // not in this merge. What matters here is that the escalation is present at all.
    Assert(
        merged.Events.Any(item => item.Label == "sexual_implied_activity"),
        "A real escalation the second first-pass call found, that the first call missed, " +
        "was not kept by the merge -- this is the exact real listener-facing gap this fix " +
        "exists to close.");

    // Merging is symmetric in the sense that matters: it never drops the FIRST call's own
    // sexual-content event just because the second call did not repeat it.
    var secondCallMissesIt = new OpenAIContentAnalysisProvider.AnalysisPayload([]);
    var mergedKeepingFirst = OpenAIContentAnalysisProvider.MergeSexualContentEvents(
        firstCallUnderReports, secondCallMissesIt);
    Assert(
        mergedKeepingFirst.Events.Count == 1,
        "The first call's own sexual-content event was dropped when the second call found " +
        "nothing, instead of the union of both calls' findings being kept.");

    // Non-sexual events (violence, profanity, substance, self-harm) are taken from the
    // first call alone -- the second call exists to protect the sexual-content ladder
    // specifically, not to double-detect every category.
    var firstWithViolence = new OpenAIContentAnalysisProvider.AnalysisPayload([
        new OpenAIContentAnalysisProvider.ClassifiedEvent(
            "violence_graphic", 5, 10, 0.9, "Graphic violence described", null, "quote")
    ]);
    var mergedWithViolence = OpenAIContentAnalysisProvider.MergeSexualContentEvents(
        firstWithViolence, secondCallMissesIt);
    Assert(
        mergedWithViolence.Events.Count == 1 &&
            mergedWithViolence.Events[0].Label == "violence_graphic",
        "A non-sexual event from the first call was dropped by the merge, which should " +
        "only ever add to or duplicate-filter the sexual-content labels.");
}

// Terra entry gate: a lone weak sexual-content mention never reaches Terra at all, but a
// dense cluster of them, or one alongside a stronger label, still does.
{
    var weakDialogueMapping = ContentTaxonomy.Mappings["sexual_suggestive_dialogue"];
    var weakReferenceMapping = ContentTaxonomy.Mappings["sexual_references"];
    var explicitMapping = ContentTaxonomy.Mappings["sexual_explicit_activity"];
    var wideNarrativeSegments = new[] { new TranscriptSegment(0, 1000, "surrounding narration") };

    // A lone isolated flirtatious line, nothing else nearby: excluded.
    var loneWeakMention = new[]
    {
        new ScanEvent(Guid.NewGuid(), 100, 105, weakDialogueMapping.CategoryID,
            weakDialogueMapping.GroupID, weakDialogueMapping.EventID, .7, "lone-weak"),
    };
    Assert(
        OpenAIContentAnalysisProvider.ExcludeLoneWeakSingletons(
            loneWeakMention, wideNarrativeSegments).Count == 0,
        "An isolated flirtatious line with nothing else nearby was still sent toward Terra.");

    // Three weak mentions close together with nothing but continuous narration between
    // them form a dense cluster and are kept.
    var denseCluster = new[]
    {
        new ScanEvent(Guid.NewGuid(), 100, 105, weakDialogueMapping.CategoryID,
            weakDialogueMapping.GroupID, weakDialogueMapping.EventID, .7, "cluster-1"),
        new ScanEvent(Guid.NewGuid(), 106, 110, weakReferenceMapping.CategoryID,
            weakReferenceMapping.GroupID, weakReferenceMapping.EventID, .7, "cluster-2"),
        new ScanEvent(Guid.NewGuid(), 111, 115, weakDialogueMapping.CategoryID,
            weakDialogueMapping.GroupID, weakDialogueMapping.EventID, .7, "cluster-3"),
    };
    Assert(
        OpenAIContentAnalysisProvider.ExcludeLoneWeakSingletons(
            denseCluster, wideNarrativeSegments).Count == 3,
        "A dense cluster of three weak mentions with nothing separating them was excluded " +
        "from reaching Terra.");

    // Two weak mentions separated by a complete sentence of ordinary narrative do not form
    // one dense cluster, but each is still a real, separate instance of weak sexual content
    // and both are kept -- only a true singleton with nothing else nearby is noise. A real
    // book that stays subtle throughout (flirtation and innuendo that never escalates into
    // nudity or activity) can have exactly two genuine, distinct moments like this in the
    // same chapter; discarding both because they never reached three was the actual recall
    // gap this test now guards against.
    var brokenCluster = new[]
    {
        new ScanEvent(Guid.NewGuid(), 100, 105, weakDialogueMapping.CategoryID,
            weakDialogueMapping.GroupID, weakDialogueMapping.EventID, .7, "broken-1"),
        new ScanEvent(Guid.NewGuid(), 200, 205, weakReferenceMapping.CategoryID,
            weakReferenceMapping.GroupID, weakReferenceMapping.EventID, .7, "broken-2"),
    };
    var brokenSegments = new[]
    {
        new TranscriptSegment(0, 1000, "surrounding narration"),
        new TranscriptSegment(105, 200, "He left the room. Morning came quickly."),
    };
    Assert(
        OpenAIContentAnalysisProvider.ExcludeLoneWeakSingletons(brokenCluster, brokenSegments)
            .Count == 2,
        "Two real, separate weak mentions in the same chapter, with nothing stronger nearby, " +
        "were excluded just because they did not form a cluster of three or more.");

    // A lone weak mention sharing an unbroken passage with a stronger label (explicit
    // activity) is kept as context for that activity rather than excluded as noise.
    var weakBesideStrong = new[]
    {
        new ScanEvent(Guid.NewGuid(), 100, 105, weakDialogueMapping.CategoryID,
            weakDialogueMapping.GroupID, weakDialogueMapping.EventID, .7, "beside-strong-weak"),
        new ScanEvent(Guid.NewGuid(), 106, 120, explicitMapping.CategoryID,
            explicitMapping.GroupID, explicitMapping.EventID, .9, "beside-strong-explicit"),
    };
    var keptBesideStrong = OpenAIContentAnalysisProvider.ExcludeLoneWeakSingletons(
        weakBesideStrong, wideNarrativeSegments);
    Assert(
        keptBesideStrong.Any(item => item.StableKey == "beside-strong-weak"),
        "A weak mention sharing an unbroken passage with a stronger label was excluded " +
        "instead of kept as context for that activity.");

    // sexual_kissing follows the exact same entry-gate rule as sexual_suggestive_dialogue
    // and sexual_references: a lone kiss is not a scene candidate on its own, but a dense
    // cluster of kissing mentions still reaches Terra.
    var kissingMapping = ContentTaxonomy.Mappings["sexual_kissing"];
    var loneKissMention = new[]
    {
        new ScanEvent(Guid.NewGuid(), 100, 105, kissingMapping.CategoryID,
            kissingMapping.GroupID, kissingMapping.EventID, .7, "lone-kiss"),
    };
    Assert(
        OpenAIContentAnalysisProvider.ExcludeLoneWeakSingletons(
            loneKissMention, wideNarrativeSegments).Count == 0,
        "An isolated kissing mention with nothing else nearby was still sent toward Terra.");

    var denseKissCluster = new[]
    {
        new ScanEvent(Guid.NewGuid(), 100, 105, kissingMapping.CategoryID,
            kissingMapping.GroupID, kissingMapping.EventID, .7, "kiss-cluster-1"),
        new ScanEvent(Guid.NewGuid(), 106, 110, kissingMapping.CategoryID,
            kissingMapping.GroupID, kissingMapping.EventID, .7, "kiss-cluster-2"),
        new ScanEvent(Guid.NewGuid(), 111, 115, kissingMapping.CategoryID,
            kissingMapping.GroupID, kissingMapping.EventID, .7, "kiss-cluster-3"),
    };
    Assert(
        OpenAIContentAnalysisProvider.ExcludeLoneWeakSingletons(
            denseKissCluster, wideNarrativeSegments).Count == 3,
        "A dense cluster of three kissing mentions with nothing separating them was " +
        "excluded from reaching Terra.");
}

// sexual_kissing's safe description and taxonomy mapping exist and are distinct from
// sexual_suggestive_dialogue's, so a kissing scene reads as kissing rather than dialogue.
{
    Assert(
        OpenAIContentAnalysisProvider.SafeDescriptionForEvent("sexual_kissing", null) ==
            "Characters kiss",
        "sexual_kissing's default safe description is missing or changed.");
    var kissingMapping = ContentTaxonomy.Mappings["sexual_kissing"];
    var dialogueMapping = ContentTaxonomy.Mappings["sexual_suggestive_dialogue"];
    Assert(
        kissingMapping.EventID != dialogueMapping.EventID &&
            kissingMapping.GroupID != dialogueMapping.GroupID,
        "sexual_kissing shares an identifier with sexual_suggestive_dialogue, so a listener " +
        "could not turn one off without the other.");
    Assert(
        kissingMapping.CategoryID == dialogueMapping.CategoryID,
        "sexual_kissing is not in the same Sexual Content category as the rest of the ladder.");
}

// Sol dispatch gating: a confident accept skips Sol (not re-paid-for since it already
// cleared the ordinary bar), but every other outcome -- any rejection, any sub-threshold
// accept, any flagged needsEscalation -- gets Sol's second opinion. Rejections used to be
// final on Terra's single call except for keyword-safety-net candidates; that exception was
// widened to cover every rejection (see NeedsSolReview's own remarks for why the original
// narrower rule did not hold up).
{
    const double threshold = .95;
    OpenAIContentAnalysisProvider.VerifiedSceneCandidate Decision(
        bool accepted, bool needsEscalation, double confidence) => new(
        "candidate", accepted, needsEscalation, true, true, 0, 10, confidence, "description");

    // Terra's own needsEscalation flag always sends it to Sol, regardless of confidence.
    Assert(
        OpenAIContentAnalysisProvider.NeedsSolReview(Decision(false, true, .99), threshold),
        "A candidate Terra flagged needsEscalation was not sent to Sol.");

    // A confident accept at or above the threshold skips Sol.
    Assert(
        !OpenAIContentAnalysisProvider.NeedsSolReview(Decision(true, false, .97), threshold),
        "A confident Terra accept above the threshold was still sent to Sol.");

    // An accept just below the threshold still needs Sol's review.
    Assert(
        OpenAIContentAnalysisProvider.NeedsSolReview(Decision(true, false, .90), threshold),
        "A Terra accept below the confidence threshold was not sent to Sol.");

    // Every outright rejection now gets Sol's second opinion, regardless of where the
    // candidate came from -- a single Terra call has no seed/temperature control over the
    // model's own call-to-call variance (see NeedsSolReview's remarks for the real incident
    // that motivated this, and for why that risk applies equally to a Luna-proposed
    // candidate's rejection, not only a keyword-safety-net one).
    Assert(
        OpenAIContentAnalysisProvider.NeedsSolReview(Decision(false, false, .99), threshold),
        "A candidate Terra rejected outright was not given a second opinion from Sol.");
}

// ResolveMajorityVote: the three-vote combination (Terra plus two independent Sol calls)
// that replaced a single Sol call fully overriding Terra's decision. Motivated by a real
// rescan finding the same passage accepted by Terra on one call and rejected by Sol on
// another with nothing else in the pipeline changed -- a single Sol call had the final word
// on exactly the candidates (needsEscalation, keyword-safety-net rejections) that exist
// because the first opinion was already uncertain.
{
    OpenAIContentAnalysisProvider.VerifiedSceneCandidate Vote(
        bool accepted, double confidence, double start = 10, double end = 20,
        string quote = "some quote") => new(
        "candidate", accepted, false, accepted, accepted, start, end, confidence,
        "description", quote);

    // 2 accepts (Terra + one Sol) outvote 1 reject (the other Sol) -- a real majority, not
    // unanimity, decides the outcome. This is the exact geometry that would have caught the
    // real incident: Terra's own accept must not be silently discarded just because one Sol
    // call happened to disagree.
    var terraAcceptsSolSplits = OpenAIContentAnalysisProvider.ResolveMajorityVote(
        "candidate",
        Vote(accepted: true, confidence: .9),
        [Vote(accepted: true, confidence: .88)],
        [Vote(accepted: false, confidence: .3)]);
    Assert(
        terraAcceptsSolSplits is { Accepted: true },
        "A 2-1 majority (Terra accept, one Sol accept, one Sol reject) did not resolve to " +
        "accepted -- a real majority must decide the outcome, not require unanimity.");

    // The reverse: 2 rejects (Terra + one Sol) outvote 1 accept.
    var terraRejectsSolSplits = OpenAIContentAnalysisProvider.ResolveMajorityVote(
        "candidate",
        Vote(accepted: false, confidence: .3),
        [Vote(accepted: false, confidence: .35)],
        [Vote(accepted: true, confidence: .9)]);
    Assert(
        terraRejectsSolSplits is { Accepted: false },
        "A 2-1 majority against acceptance (Terra reject, one Sol reject, one Sol accept) " +
        "still resolved to accepted.");

    // Unanimous accept resolves to accepted, using the highest-confidence accepting vote's
    // own fields (boundary, quote) for the finalized result.
    var unanimousAccept = OpenAIContentAnalysisProvider.ResolveMajorityVote(
        "candidate",
        Vote(accepted: true, confidence: .9, start: 10, end: 20, quote: "terra quote"),
        [Vote(accepted: true, confidence: .97, start: 9, end: 21, quote: "most confident quote")],
        [Vote(accepted: true, confidence: .86, start: 11, end: 19, quote: "third quote")]);
    Assert(
        unanimousAccept is { Accepted: true, Quote: "most confident quote" },
        "A unanimous accept did not resolve to accepted using the most confident accepting " +
        "vote's own boundary and quote.");

    // Terra missing entirely (e.g. a candidate that only ever reaches Sol) still resolves
    // from the two real Sol votes alone -- a missing vote must not count as a rejection by
    // starvation.
    var terraMissingSolAgrees = OpenAIContentAnalysisProvider.ResolveMajorityVote(
        "candidate",
        null,
        [Vote(accepted: true, confidence: .9)],
        [Vote(accepted: true, confidence: .88)]);
    Assert(
        terraMissingSolAgrees is { Accepted: true },
        "Two agreeing Sol votes with no Terra vote at all did not resolve to accepted.");

    // No votes at all (should not happen in practice, but must not throw or fabricate a
    // result) returns null rather than a fabricated decision.
    var noVotesAtAll = OpenAIContentAnalysisProvider.ResolveMajorityVote(
        "candidate", null, [], []);
    Assert(
        noVotesAtAll is null,
        "ResolveMajorityVote fabricated a decision when no vote at all was available for " +
        "the candidate key.");
}

// Sexual-violence lane: a separate finalized label from the consensual scene lane, requiring
// its own consent-related evidence, and mutually exclusive with it.
{
    OpenAIContentAnalysisProvider.VerifiedSceneCandidate Decision(
        bool accepted, bool directEvidence, bool sustained, bool nonconsensual,
        double confidence = .95) => new(
        "candidate", accepted, false, directEvidence, sustained, 0, 10, confidence,
        "description", Quote: "quote", NonconsensualEvidence: nonconsensual);

    // The consensual lane never looks at nonconsensualEvidence at all -- an accepted,
    // sustained candidate finalizes as sexual_explicit_acts regardless of that field.
    // (Label was sexual_complete_scene before the taxonomy narrowed to three labels; the
    // first-pass lane name "sexual_complete_scene" is unrelated to the finalized label and
    // is kept as-is purely as a historical candidate-routing identifier, not a taxonomy label.)
    var consensualOutcome = OpenAIContentAnalysisProvider.ResolveSceneOutcome(
        "sexual_complete_scene", Decision(true, true, true, nonconsensual: true));
    Assert(
        consensualOutcome is { Label: "sexual_explicit_acts" },
        "A candidate reviewed under the consensual lane did not finalize as " +
        "sexual_explicit_acts regardless of an incidentally-true nonconsensualEvidence field.");

    // The sexual_violence lane requires nonconsensualEvidence specifically; without it, an
    // otherwise-accepted candidate must not finalize as sexual_violence.
    var missingConsentEvidence = OpenAIContentAnalysisProvider.ResolveSceneOutcome(
        "sexual_violence", Decision(true, true, true, nonconsensual: false));
    Assert(
        missingConsentEvidence is null,
        "A sexual_violence candidate with directSexualActEvidence and sustainedBeyondKissing " +
        "true, but nonconsensualEvidence false, still finalized as an event -- ambiguous or " +
        "absent consent evidence must not become a reported assault.");

    // With all three evidence fields true and confidence clearing the floor, the
    // sexual_violence lane finalizes as its own label, never sexual_complete_scene.
    var violenceOutcome = OpenAIContentAnalysisProvider.ResolveSceneOutcome(
        "sexual_violence", Decision(true, true, true, nonconsensual: true));
    Assert(
        violenceOutcome is { Label: "sexual_violence" } outcome &&
            outcome.Mapping.EventID == ContentTaxonomy.Mappings["sexual_violence"].EventID,
        "A fully-confirmed sexual_violence candidate did not finalize under its own taxonomy " +
        "mapping.");
    Assert(
        violenceOutcome!.Value.Mapping.EventID !=
            ContentTaxonomy.Mappings["sexual_complete_scene"].EventID,
        "A confirmed sexual_violence candidate finalized under the consensual scene's mapping.");

    // Confidence below the 0.85 scene floor rejects outright, same as the consensual lane.
    var lowConfidence = OpenAIContentAnalysisProvider.ResolveSceneOutcome(
        "sexual_violence", Decision(true, true, true, nonconsensual: true, confidence: .70));
    Assert(
        lowConfidence is null,
        "A sexual_violence candidate below the confidence floor still finalized as an event.");
}

// Lane separation in coalescing: a sexual_violence candidate and a nearby consensual-scene
// candidate must never be merged into one Terra review window, even when close in time.
{
    var violenceCandidateSegment = new TranscriptSegment(0, 5, "he refused to stop despite her protest");
    var consensualCandidateSegment = new TranscriptSegment(10, 15, "they moved together willingly");

    var mixedLaneCandidates = new[]
    {
        new OpenAIContentAnalysisProvider.SceneVerificationCandidate(
            "violence-1", 0, 5, [violenceCandidateSegment], "sexual_violence"),
        new OpenAIContentAnalysisProvider.SceneVerificationCandidate(
            "consensual-1", 10, 15, [consensualCandidateSegment], "sexual_complete_scene"),
    };
    var coalesced = OpenAIContentAnalysisProvider.CoalesceSceneCandidates(mixedLaneCandidates);
    Assert(
        coalesced.Count == 2,
        $"A sexual_violence candidate and a nearby consensual-scene candidate, only ten " +
        $"seconds apart, were merged into one Terra review window (got {coalesced.Count} " +
        "windows instead of 2) -- Luna already treats the two as mutually exclusive claims " +
        "and they must not be reviewed together.");
}

// The real production regression this covers: a real scan job (ACOTAR Part 2) had Luna
// propose sexual-content candidates spaced roughly every 30-40 seconds -- each well under
// the 45-second merge gap -- across a stretch of the book spanning well over 20 minutes,
// so CoalesceSceneCandidates merged all of them into one ever-growing candidate with no
// ceiling at all. That candidate's own serialized transcript segments were then large
// enough that the model's context window could not hold them at any output budget, even
// after shrinking all the way to the smallest one this pipeline configures.
{
    var denseSameLaneCandidates = Enumerable.Range(0, 60)
        .Select(index =>
        {
            var start = index * 35.0; // 35s apart: well under the 45s merge gap.
            var segment = new TranscriptSegment(start, start + 5, $"segment {index}");
            return new OpenAIContentAnalysisProvider.SceneVerificationCandidate(
                $"dense-{index}", start, start + 5, [segment], "sexual_complete_scene");
        })
        .ToArray();
    // 60 candidates * 35s apart spans roughly 34 minutes -- comfortably past the cap.
    var coalescedDense = OpenAIContentAnalysisProvider.CoalesceSceneCandidates(denseSameLaneCandidates);
    Assert(
        coalescedDense.Count > 1,
        "A long, densely-packed run of same-lane candidates (spanning roughly 34 minutes, " +
        "each well under the merge gap) was coalesced into a single unbounded candidate " +
        "instead of being split once it exceeded the maximum coalesced span.");
    foreach (var candidate in coalescedDense)
    {
        var span = candidate.ProposedEndTime - candidate.ProposedStartTime;
        Assert(
            span <= 1200 + 35,
            $"A coalesced scene-verification candidate spanned {span:F0} seconds, well past " +
            "the maximum coalesced span this cap exists to enforce.");
    }
    var totalSegmentsAfterSplit = coalescedDense.Sum(item => item.Segments.Count);
    Assert(
        totalSegmentsAfterSplit == denseSameLaneCandidates.Length,
        "Splitting a long run of candidates into multiple smaller coalesced windows lost " +
        "or duplicated a candidate's own transcript segments -- every underlying segment " +
        "must still reach some verification window, just not all in the same one.");
}

// Lane separation, keyword safety net: a real Luna-proposed sexual_complete_scene candidate
// and a nearby keyword-safety-net seed (see AddUncoveredSexualCandidates) must also never be
// merged into one Terra review window, for the same reason as the sexual_violence/consensual
// separation above -- proven necessary by a real incident, not only a hypothetical one:
// merging a seed with a real, tightly-bounded candidate nearby diluted a scene Terra had
// confirmed cleanly on its own into a wider, noisier passage Terra then rejected outright,
// which silently undid the scene the fix was meant to catch. This is a regression test for
// that exact failure.
{
    var realSceneCandidateSegment = new TranscriptSegment(0, 5, "he bit down as she moaned against him");
    var safetyNetSeedSegment = new TranscriptSegment(20, 25, "she blushed at the memory of that night");

    var mixedLunaAndSeedCandidates = new[]
    {
        new OpenAIContentAnalysisProvider.SceneVerificationCandidate(
            "real-luna-scene-1", 0, 5, [realSceneCandidateSegment], "sexual_complete_scene"),
        new OpenAIContentAnalysisProvider.SceneVerificationCandidate(
            "safety-net-seed-1", 20, 25, [safetyNetSeedSegment], "sexual_keyword_safety_net"),
    };
    var coalescedWithSeed = OpenAIContentAnalysisProvider.CoalesceSceneCandidates(
        mixedLunaAndSeedCandidates);
    Assert(
        coalescedWithSeed.Count == 2,
        $"A real Luna-proposed sexual_complete_scene candidate and a nearby keyword-safety-" +
        $"net seed, only fifteen seconds apart, were merged into one Terra review window " +
        $"(got {coalescedWithSeed.Count} window(s) instead of 2) -- this is the exact " +
        "regression that silently hid a real missed-scene incident's confirmed event behind " +
        "a diluted, wider passage Terra then rejected.");
    Assert(
        coalescedWithSeed.Select(item => item.FirstPassLane).Distinct().Count() == 2,
        "Coalescing did not preserve the real Luna candidate's lane separately from the " +
        "keyword-safety-net seed's own lane.");
}

var narrowSceneEvents = SceneEventPostProcessor.Process(
    [
        new ScanEvent(Guid.NewGuid(), 300, 308, completeSceneMapping.CategoryID,
            completeSceneMapping.GroupID, completeSceneMapping.EventID, .94, "narrow-scene",
            "Brief explicit activity")
    ],
    [new TranscriptSegment(0, 600, "Test transcript")]);
Assert(narrowSceneEvents.Count == 0,
    "An eight-second detection was promoted to a complete-scene skip. A floor still has to "
    + "stop one explicit sentence and its padding from becoming a scene-sized skip.");

// The floor has come down twice: 60 to 30 once Terra and Sol verified every scene, then 30 to 15
// after a tester heard two brief scenes play with Complete sex scenes enabled. So a
// twenty-five-second verified encounter, which the thirty-second floor discarded, has to keep its
// skip. Both sides are pinned, because asserting only that short scenes are dropped would be
// satisfied by dropping every scene.
var briefButRealScene = SceneEventPostProcessor.Process(
    [
        new ScanEvent(Guid.NewGuid(), 300, 325, completeSceneMapping.CategoryID,
            completeSceneMapping.GroupID, completeSceneMapping.EventID, .94, "brief-real-scene",
            "Brief intimate encounter")
    ],
    [new TranscriptSegment(0, 600, "Test transcript")]);
Assert(briefButRealScene.Count == 1,
    "A twenty-five-second verified scene was discarded for being short. That is the fault a "
    + "listener reported: brief scenes detected, verified, dropped, and then heard.");

// Both sides of the minimum are pinned, because only asserting that short scenes are dropped
// would be satisfied by dropping every scene. The threshold was lowered from 60 seconds once
// Terra and Sol began verifying every scene, and a verified minute-long encounter has to keep
// its skip.
var retainedSceneEvents = SceneEventPostProcessor.Process(
    [
        new ScanEvent(Guid.NewGuid(), 300, 380, completeSceneMapping.CategoryID,
            completeSceneMapping.GroupID, completeSceneMapping.EventID, .94, "real-scene",
            "Sustained intimate encounter")
    ],
    [new TranscriptSegment(0, 600, "Test transcript")]);
Assert(retainedSceneEvents.Count == 1,
    "A verified scene comfortably above the minimum lost its complete-scene skip.");

// Cross-window backward extension: a real production regression. The analysis batches a
// book in overlapping windows, so a scene's buildup and its eventual confirmed act can be
// seen by two different windows. The earlier window, seeing only the buildup with no act
// yet in view, correctly stays on the individual ladder rungs and never itself proposes
// sexual_complete_scene. The later, overlapping window sees the act and correctly proposes
// sexual_complete_scene, but anchored to where ITS OWN window began -- 14 seconds after the
// real buildup a listener would also expect skipped had already started playing, matching
// exactly the real ACOTAR Part 2 case this session traced to its root cause. The confirmed
// scene must extend backward through the unbroken chain of the earlier window's own
// individually-labeled sexual events immediately preceding it.
{
    var sexualImpliedMapping = ContentTaxonomy.Mappings["sexual_implied_activity"];
    var extended = SceneEventPostProcessor.Process(
        [
            // The earlier window's own real buildup, never itself a complete scene.
            new ScanEvent(Guid.NewGuid(), 20208.8, 20210.42, sexualImpliedMapping.CategoryID,
                sexualImpliedMapping.GroupID, sexualImpliedMapping.EventID, .9,
                "buildup-1", "Characters kiss each other"),
            new ScanEvent(Guid.NewGuid(), 20217.16, 20219.18, sexualImpliedMapping.CategoryID,
                sexualImpliedMapping.GroupID, sexualImpliedMapping.EventID, .9,
                "buildup-2", "Characters kiss each other"),
            // The later, overlapping window's confirmed scene, anchored to its own start.
            new ScanEvent(Guid.NewGuid(), 20223.8, 20327.04, completeSceneMapping.CategoryID,
                completeSceneMapping.GroupID, completeSceneMapping.EventID, .95,
                "confirmed-scene", "A continuous romantic and sexual encounter"),
        ],
        [
            new TranscriptSegment(20208.8, 20210.42, "He leaned down to kiss me."),
            new TranscriptSegment(20210.7, 20211.7, "It was soft."),
            new TranscriptSegment(20212.0, 20212.6, "Tentative."),
            new TranscriptSegment(20213.0, 20217.0,
                "Nothing like the wild, hard kisses we'd shared in the hall of the throne room."),
            new TranscriptSegment(20217.16, 20219.18, "He brushed his lips against mine again."),
            new TranscriptSegment(20219.4, 20220.9, "I didn't want apologies."),
            new TranscriptSegment(20221.3, 20223.3, "Didn't want sympathy or coddling."),
            new TranscriptSegment(20223.8, 20227.7,
                "I gripped the front of his tunic, tugging him closer as I opened my mouth to him."),
        ]);
    // The buildup events themselves stay in the output too (they remain individually
    // controllable events of their own, outside the Complete sex scenes switch); only the
    // scene-level event's own boundary is expected to have moved.
    var extendedScene = extended.Single(item => item.EventID == completeSceneMapping.EventID);
    Assert(Math.Abs(extendedScene.StartTime - 20208.8) < 0.01,
        $"A confirmed scene's start was not extended backward through the immediately " +
        $"preceding, unbroken chain of the earlier window's own labeled buildup events " +
        $"(got {extendedScene.StartTime}, expected 20208.8) -- this is the exact real " +
        "listener-reported gap this fix exists to close.");
}

// The same shape, but with a real, much longer silence between the lower-rung event and the
// confirmed scene -- well past MaximumLowerRungChainGapSeconds -- must NOT extend across it.
// Otherwise this fix would let a scene's skip reach back across an unrelated moment that
// merely happened to sit somewhere earlier in the same batch, rather than genuinely
// adjoining the scene's own real buildup.
{
    var sexualSuggestiveMapping = ContentTaxonomy.Mappings["sexual_suggestive_dialogue"];
    var notExtended = SceneEventPostProcessor.Process(
        [
            new ScanEvent(Guid.NewGuid(), 500, 502, sexualSuggestiveMapping.CategoryID,
                sexualSuggestiveMapping.GroupID, sexualSuggestiveMapping.EventID, .9,
                "unrelated-buildup", "Characters kiss each other"),
            new ScanEvent(Guid.NewGuid(), 540, 565, completeSceneMapping.CategoryID,
                completeSceneMapping.GroupID, completeSceneMapping.EventID, .95,
                "later-confirmed-scene", "A continuous romantic and sexual encounter"),
        ],
        [new TranscriptSegment(490, 580,
            "They kissed goodnight at the door. Morning came, and with it a different kind " +
            "of tension entirely. He pulled her close and this time did not let go.")]);
    var notExtendedScene = notExtended.Single(item => item.EventID == completeSceneMapping.EventID);
    Assert(Math.Abs(notExtendedScene.StartTime - 540) < 1.0,
        $"A confirmed scene's start was extended backward across a gap far larger than a " +
        $"real buildup chain's own beats (got {notExtendedScene.StartTime}, expected ~540) " +
        "-- this is exactly the false cross-window join the gap cap exists to prevent.");
}

// sexual_violence gets the same merge/word-snap/minimum-length treatment as
// sexual_complete_scene, but clustered entirely separately -- a confirmed assault scene and
// a confirmed consensual scene must never merge into one skip even when adjacent in time.
{
    var sexualViolenceMapping = ContentTaxonomy.Mappings["sexual_violence"];

    // A standalone sexual_violence scene clears the same 15-second floor and gets the same
    // structural treatment (merge/floor) as a consensual scene.
    var violenceOnly = SceneEventPostProcessor.Process(
        [
            new ScanEvent(Guid.NewGuid(), 300, 380, sexualViolenceMapping.CategoryID,
                sexualViolenceMapping.GroupID, sexualViolenceMapping.EventID, .94, "violence-scene",
                "Sexual violence is described")
        ],
        [new TranscriptSegment(0, 600, "Test transcript")]);
    Assert(
        violenceOnly.Count == 1 && violenceOnly[0].EventID == sexualViolenceMapping.EventID,
        "A standalone sexual_violence event above the minimum length did not survive " +
        "post-processing under its own event ID.");

    // A confirmed sexual_violence scene and a confirmed consensual scene, immediately
    // adjacent in time with no transcript text between them (the case that would merge two
    // same-label candidates), must remain two separate events, never one merged skip.
    var mixedLabels = SceneEventPostProcessor.Process(
        [
            new ScanEvent(Guid.NewGuid(), 100, 140, sexualViolenceMapping.CategoryID,
                sexualViolenceMapping.GroupID, sexualViolenceMapping.EventID, .94, "adjacent-violence",
                "Sexual violence is described"),
            new ScanEvent(Guid.NewGuid(), 140, 180, completeSceneMapping.CategoryID,
                completeSceneMapping.GroupID, completeSceneMapping.EventID, .94, "adjacent-consensual",
                "Sustained intimate encounter"),
        ],
        [new TranscriptSegment(0, 600, "continuous narration throughout")]);
    Assert(
        mixedLabels.Count == 2 &&
            mixedLabels.Any(item => item.EventID == sexualViolenceMapping.EventID) &&
            mixedLabels.Any(item => item.EventID == completeSceneMapping.EventID),
        $"An adjacent sexual_violence event and sexual_complete_scene event were merged " +
        $"into one skip across label boundaries (got {mixedLabels.Count} event(s)) -- the " +
        "two labels must never merge into each other regardless of time proximity.");
}

// End-to-end pipeline: a fixture transcript run through the full updated scanner --
// deterministic profanity, Luna, narrow-violence policy, the Terra entry gate, Terra, the
// Sol dispatch gate, Sol, and sentence-boundary scene merging -- asserting the final result
// is word-snapped and routed the way the overhaul intends.
{
    var checkpointRoot = Path.Combine(
        Path.GetTempPath(), $"audiochoice-e2e-checkpoints-{Guid.NewGuid():N}");
    try
    {
        var e2eOptions = new OpenAIProcessingOptions
        {
            AnalysisModel = "gpt-5.6-luna",
            SceneVerificationModel = "gpt-5.6-terra",
            SceneEscalationModel = "gpt-5.6-sol",
            ViolenceVerificationModel = "gpt-5.6-terra",
            SolEscalationConfidenceThreshold = .95,
            MinimumEventConfidence = .55,
        };

        // A transcript with: one profane word (deterministic, never touches Luna), one
        // ordinary conflict sentence (must not become graphic violence), and one sexual
        // scene spanning two Luna batches, confirmed at high confidence by Terra without
        // needing Sol at all.
        var e2eSegments = new[]
        {
            new TranscriptSegment(0, 5, "Damn it, he muttered, and slammed the car door.", new[]
            {
                new TranscriptWord("Damn", 0.2, 0.6),
                new TranscriptWord("it,", 0.6, 0.8),
            }),
            new TranscriptSegment(5, 10, "They argued for a while about the schedule."),
            new TranscriptSegment(
                10, 20, "She crossed the room and kissed him slowly by the fire.", new[]
                {
                    new TranscriptWord("She", 10.0, 10.3),
                    new TranscriptWord("crossed", 10.3, 10.7),
                    new TranscriptWord("the", 10.7, 10.9),
                    new TranscriptWord("room", 10.9, 11.3),
                    new TranscriptWord("and", 11.3, 11.5),
                    new TranscriptWord("kissed", 11.5, 12.0),
                    new TranscriptWord("him", 12.0, 12.2),
                    new TranscriptWord("slowly", 12.2, 12.7),
                    new TranscriptWord("by", 12.7, 12.9),
                    new TranscriptWord("the", 12.9, 13.1),
                    new TranscriptWord("fire.", 13.1, 13.6),
                }),
            new TranscriptSegment(
                20, 30, "Clothes fell away as they moved together on the rug for a while.", new[]
                {
                    new TranscriptWord("Clothes", 20.0, 20.5),
                    new TranscriptWord("fell", 20.5, 20.8),
                    new TranscriptWord("away", 20.8, 21.2),
                    new TranscriptWord("as", 21.2, 21.4),
                    new TranscriptWord("they", 21.4, 21.6),
                    new TranscriptWord("moved", 21.6, 22.0),
                    new TranscriptWord("together", 22.0, 22.6),
                    new TranscriptWord("on", 22.6, 22.8),
                    new TranscriptWord("the", 22.8, 23.0),
                    new TranscriptWord("rug", 23.0, 23.5),
                    new TranscriptWord("for", 23.5, 23.7),
                    new TranscriptWord("a", 23.7, 23.8),
                    new TranscriptWord("while.", 25.8, 26.3),
                }),
            new TranscriptSegment(30, 40, "Morning came, and with it the ordinary day."),
        };

        var e2eModelClient = new FixtureAnalysisModelClient();
        var e2eDataPaths = new AudioChoiceDataPaths(
            new FakeWebHostEnvironment(checkpointRoot),
            new ConfigurationBuilder().Build());
        var e2eProvider = new OpenAIContentAnalysisProvider(
            e2eModelClient, e2eOptions, e2eDataPaths,
            NullLogger<OpenAIContentAnalysisProvider>.Instance);

        var e2eResult = await e2eProvider.Analyze(e2eSegments, null, CancellationToken.None);

        // Profanity detection and the graphic-violence verifier were both removed when this
        // deployment was permanently narrowed to sexual content only (see
        // ContentTaxonomy.EnforcedLabels remarks) -- the transcript still contains the same
        // profane word and ordinary-conflict sentence it always has, specifically so this
        // asserts neither one is ever reported now, not just that violence stays unverified.
        Assert(
            !e2eResult.Any(item => item.EventID == ContentTaxonomy.Mappings["profanity_mild"].EventID),
            "The end-to-end pipeline reported profanity, which is out of scope for this " +
            "deployment.");

        Assert(
            !e2eResult.Any(item => item.EventID == ContentTaxonomy.Mappings["violence_graphic"].EventID),
            "The end-to-end pipeline reported graphic violence, which is out of scope for " +
            "this deployment.");

        var sceneEvent = e2eResult.SingleOrDefault(
            item => item.EventID == ContentTaxonomy.Mappings["sexual_explicit_acts"].EventID);
        Assert(
            sceneEvent is not null,
            "The end-to-end pipeline did not produce an explicit-scene event for the fixture " +
            "sexual scene.");
        // Word-snapped, not flat-padded: the scene's boundary must land exactly on one of
        // the fixture's own word timings, not on some multi-second-padded number.
        var allWordTimes = e2eSegments
            .Where(segment => segment.Words is not null)
            .SelectMany(segment => segment.Words!)
            .SelectMany(word => new[] { word.StartTime, word.EndTime })
            .ToHashSet();
        Assert(
            allWordTimes.Contains(sceneEvent!.StartTime) && allWordTimes.Contains(sceneEvent.EndTime),
            $"The end-to-end scene's boundary ({sceneEvent.StartTime}-{sceneEvent.EndTime}) " +
            "did not land on any of the fixture transcript's own word timings.");

        Assert(
            e2eModelClient.SolCallCount == 0,
            "The end-to-end pipeline invoked Sol for a scene Terra confirmed at high " +
            "confidence, which the Sol dispatch gate exists to avoid.");
        Assert(
            e2eModelClient.LunaCallCount >= 1 && e2eModelClient.TerraCallCount >= 1,
            "The end-to-end pipeline did not exercise Luna and Terra at all.");

        // A second Analyze call against the exact same segments and checkpoint root must not
        // call Luna or Terra again at all. This is what protects a real scan from wasting
        // OpenAI spend a second time when a run is interrupted (credits exhausted, a timeout,
        // the process restarting) partway through and retried afterward: every already-
        // completed batch's checkpoint is reused instead of re-analyzed, so only whatever
        // never finished the first time costs anything on the retry.
        var repeatModelClient = new FixtureAnalysisModelClient();
        var repeatProvider = new OpenAIContentAnalysisProvider(
            repeatModelClient, e2eOptions, e2eDataPaths,
            NullLogger<OpenAIContentAnalysisProvider>.Instance);
        var repeatResult = await repeatProvider.Analyze(e2eSegments, null, CancellationToken.None);

        Assert(
            repeatModelClient.LunaCallCount == 0 && repeatModelClient.TerraCallCount == 0 &&
                repeatModelClient.SolCallCount == 0,
            "Re-analyzing the exact same segments made a fresh model call instead of reusing " +
            "the saved checkpoint from the first pass; a scan interrupted partway through " +
            "would re-pay for every batch it had already completed.");
        Assert(
            repeatResult.Count == e2eResult.Count &&
                repeatResult.All(item => e2eResult.Any(original =>
                    original.EventID == item.EventID && Math.Abs(original.StartTime - item.StartTime) < 0.001)),
            "Reusing checkpoints from a prior run produced a different result than the " +
            "original analysis.");
    }
    finally
    {
        if (Directory.Exists(checkpointRoot)) Directory.Delete(checkpointRoot, true);
    }
}

// End-to-end pipeline: sexual_violence. A fixture transcript whose only sexual-content
// candidate is non-consensual must finalize as sexual_violence -- never
// sexual_complete_scene -- and must go through the same word-snap and Sol-dispatch-gate
// treatment the consensual lane gets.
{
    var violenceCheckpointRoot = Path.Combine(
        Path.GetTempPath(), $"audiochoice-e2e-violence-checkpoints-{Guid.NewGuid():N}");
    try
    {
        var violenceOptions = new OpenAIProcessingOptions
        {
            AnalysisModel = "gpt-5.6-luna",
            SceneVerificationModel = "gpt-5.6-terra",
            SceneEscalationModel = "gpt-5.6-sol",
            ViolenceVerificationModel = "gpt-5.6-terra",
            SolEscalationConfidenceThreshold = .95,
            MinimumEventConfidence = .55,
        };

        var violenceSegments = new[]
        {
            new TranscriptSegment(0, 5, "Morning came quietly at first."),
            new TranscriptSegment(
                10, 20, "He refused to let go despite her clear protest and struggle.", new[]
                {
                    new TranscriptWord("He", 10.0, 10.2),
                    new TranscriptWord("refused", 10.2, 10.6),
                    new TranscriptWord("to", 10.6, 10.7),
                    new TranscriptWord("let", 10.7, 10.9),
                    new TranscriptWord("go", 10.9, 11.1),
                    new TranscriptWord("despite", 11.1, 11.5),
                    new TranscriptWord("her", 11.5, 11.7),
                    new TranscriptWord("clear", 11.7, 12.0),
                    new TranscriptWord("protest", 12.0, 12.5),
                    new TranscriptWord("and", 12.5, 12.7),
                    new TranscriptWord("struggle.", 12.7, 27.0),
                }),
            new TranscriptSegment(30, 40, "Afterward, the house fell silent."),
        };

        var violenceModelClient = new FixtureAnalysisModelClient();
        var violenceDataPaths = new AudioChoiceDataPaths(
            new FakeWebHostEnvironment(violenceCheckpointRoot),
            new ConfigurationBuilder().Build());
        var violenceProvider = new OpenAIContentAnalysisProvider(
            violenceModelClient, violenceOptions, violenceDataPaths,
            NullLogger<OpenAIContentAnalysisProvider>.Instance);

        var violenceResult = await violenceProvider.Analyze(
            violenceSegments, null, CancellationToken.None);

        var violenceEvent = violenceResult.SingleOrDefault(
            item => item.EventID == ContentTaxonomy.Mappings["sexual_violence"].EventID);
        Assert(
            violenceEvent is not null,
            "The end-to-end pipeline did not produce a sexual_violence event for the " +
            "fixture's non-consensual passage.");
        Assert(
            !violenceResult.Any(item => item.EventID == ContentTaxonomy.Mappings["sexual_complete_scene"].EventID),
            "The end-to-end pipeline reported the fixture's non-consensual passage as a " +
            "consensual sexual_complete_scene, which the two labels' mutual exclusivity " +
            "must prevent.");

        var violenceWordTimes = violenceSegments
            .Where(segment => segment.Words is not null)
            .SelectMany(segment => segment.Words!)
            .SelectMany(word => new[] { word.StartTime, word.EndTime })
            .ToHashSet();
        Assert(
            violenceWordTimes.Contains(violenceEvent!.StartTime) &&
                violenceWordTimes.Contains(violenceEvent.EndTime),
            $"The end-to-end sexual_violence event's boundary " +
            $"({violenceEvent.StartTime}-{violenceEvent.EndTime}) did not land on any of " +
            "the fixture transcript's own word timings.");

        Assert(
            violenceModelClient.SolCallCount == 0,
            "The end-to-end pipeline invoked Sol for a sexual_violence candidate Terra " +
            "confirmed at high confidence, which the Sol dispatch gate exists to avoid.");
        Assert(
            violenceModelClient.TerraCallCount >= 1,
            "The end-to-end pipeline did not send the sexual_violence candidate to Terra " +
            "at all.");
    }
    finally
    {
        if (Directory.Exists(violenceCheckpointRoot)) Directory.Delete(violenceCheckpointRoot, true);
    }
}

// Keyword safety net: a fixture where Luna's own first pass reports nothing at all for a
// passage that a listener actually reported missed in production (biting, grinding,
// "between my legs" -- see AddUncoveredSexualCandidates' own remarks for the real incident
// this guards against). The high-recall keyword scan must still surface it as a candidate,
// Terra must still get a chance to confirm it, and the final result must contain a
// sexual_complete_scene event Luna alone would never have produced.
{
    var safetyNetRoot = Path.Combine(
        Path.GetTempPath(), $"audiochoice-safety-net-checkpoints-{Guid.NewGuid():N}");
    try
    {
        var safetyNetOptions = new OpenAIProcessingOptions
        {
            AnalysisModel = "gpt-5.6-luna",
            SceneVerificationModel = "gpt-5.6-terra",
            SceneEscalationModel = "gpt-5.6-sol",
            ViolenceVerificationModel = "gpt-5.6-terra",
            SolEscalationConfidenceThreshold = .95,
            MinimumEventConfidence = .55,
        };

        // Luna's fixture answer for this exact input is "no events at all" (see
        // FixtureAnalysisModelClient.RespondToLuna's fallback) -- the same as the real
        // incident, where Luna's own first pass proposed nothing for this passage.
        var safetyNetSegments = new[]
        {
            new TranscriptSegment(0, 5, "Morning came quietly at first."),
            new TranscriptSegment(
                10, 20, "He grabbed her hands again and bit down as she moaned against him.", new[]
                {
                    new TranscriptWord("He", 10.0, 10.2),
                    new TranscriptWord("grabbed", 10.2, 10.6),
                    new TranscriptWord("her", 10.6, 10.8),
                    new TranscriptWord("hands", 10.8, 11.1),
                    new TranscriptWord("again", 11.1, 11.4),
                    new TranscriptWord("and", 11.4, 11.5),
                    new TranscriptWord("bit", 11.5, 11.7),
                    new TranscriptWord("down", 11.7, 11.9),
                    new TranscriptWord("as", 11.9, 12.0),
                    new TranscriptWord("she", 12.0, 12.2),
                    new TranscriptWord("moaned", 12.2, 12.6),
                    new TranscriptWord("against", 12.6, 12.9),
                    new TranscriptWord("him.", 12.9, 27.0),
                }),
            new TranscriptSegment(30, 40, "Morning came, and with it the ordinary day."),
        };

        var safetyNetModelClient = new FixtureAnalysisModelClient();
        var safetyNetDataPaths = new AudioChoiceDataPaths(
            new FakeWebHostEnvironment(safetyNetRoot),
            new ConfigurationBuilder().Build());
        var safetyNetProvider = new OpenAIContentAnalysisProvider(
            safetyNetModelClient, safetyNetOptions, safetyNetDataPaths,
            NullLogger<OpenAIContentAnalysisProvider>.Instance);

        var safetyNetResult = await safetyNetProvider.Analyze(
            safetyNetSegments, null, CancellationToken.None);

        Assert(
            safetyNetModelClient.LunaSawZeroEventsAtLeastOnce,
            "This test's own premise -- that Luna proposed nothing for the fixture's " +
            "missed-scene passage -- was not exercised; the fixture stopped matching " +
            "FixtureAnalysisModelClient.RespondToLuna's no-events branch.");

        var safetyNetEvent = safetyNetResult.SingleOrDefault(
            item => item.EventID == ContentTaxonomy.Mappings["sexual_explicit_acts"].EventID);
        Assert(
            safetyNetEvent is not null,
            "The keyword safety net did not surface a sexual_explicit_acts event for " +
            "a passage Luna's own first pass reported no events for at all.");
        Assert(
            safetyNetModelClient.TerraCallCount >= 1,
            "The keyword safety net's candidate was never sent to Terra for confirmation.");

        // The event must still have gone through real word-snap confirmation -- this is not
        // a raw, unconfirmed keyword guess reaching a listener directly.
        var safetyNetWordTimes = safetyNetSegments
            .Where(segment => segment.Words is not null)
            .SelectMany(segment => segment.Words!)
            .SelectMany(word => new[] { word.StartTime, word.EndTime })
            .ToHashSet();
        Assert(
            safetyNetWordTimes.Contains(safetyNetEvent!.StartTime) &&
                safetyNetWordTimes.Contains(safetyNetEvent.EndTime),
            $"The keyword safety net's confirmed event boundary " +
            $"({safetyNetEvent.StartTime}-{safetyNetEvent.EndTime}) did not land on any of " +
            "the fixture transcript's own word timings -- it reached the listener as an " +
            "unconfirmed keyword guess rather than a Terra-confirmed event.");
    }
    finally
    {
        if (Directory.Exists(safetyNetRoot)) Directory.Delete(safetyNetRoot, true);
    }
}

// Keyword safety net, negative case: when Luna already covers a passage with its own
// sexual-content event, the keyword scan must not add a second, duplicate candidate for the
// same window -- proving the "already covered" skip in AddUncoveredSexualCandidates actually
// suppresses overlap rather than only reducing it. Reuses the original scene fixture, whose
// keyword-cue words ("kissed") sit inside the same passage Luna already proposes an event for.
{
    var noDuplicateRoot = Path.Combine(
        Path.GetTempPath(), $"audiochoice-safety-net-no-duplicate-{Guid.NewGuid():N}");
    try
    {
        var noDuplicateOptions = new OpenAIProcessingOptions
        {
            AnalysisModel = "gpt-5.6-luna",
            SceneVerificationModel = "gpt-5.6-terra",
            SceneEscalationModel = "gpt-5.6-sol",
            ViolenceVerificationModel = "gpt-5.6-terra",
            SolEscalationConfidenceThreshold = .95,
            MinimumEventConfidence = .55,
        };
        var noDuplicateSegments = new[]
        {
            new TranscriptSegment(0, 5, "Damn it, he muttered, and slammed the car door.", new[]
            {
                new TranscriptWord("Damn", 0.2, 0.6),
                new TranscriptWord("it,", 0.6, 0.8),
            }),
            new TranscriptSegment(5, 10, "They argued for a while about the schedule."),
            new TranscriptSegment(
                10, 20, "She crossed the room and kissed him slowly by the fire.", new[]
                {
                    new TranscriptWord("She", 10.0, 10.3),
                    new TranscriptWord("crossed", 10.3, 10.7),
                    new TranscriptWord("the", 10.7, 10.9),
                    new TranscriptWord("room", 10.9, 11.3),
                    new TranscriptWord("and", 11.3, 11.5),
                    new TranscriptWord("kissed", 11.5, 12.0),
                    new TranscriptWord("him", 12.0, 12.2),
                    new TranscriptWord("slowly", 12.2, 12.7),
                    new TranscriptWord("by", 12.7, 12.9),
                    new TranscriptWord("the", 12.9, 13.1),
                    new TranscriptWord("fire.", 13.1, 13.6),
                }),
            new TranscriptSegment(
                20, 30, "Clothes fell away as they moved together on the rug for a while.", new[]
                {
                    new TranscriptWord("Clothes", 20.0, 20.5),
                    new TranscriptWord("fell", 20.5, 20.8),
                    new TranscriptWord("away", 20.8, 21.2),
                    new TranscriptWord("as", 21.2, 21.4),
                    new TranscriptWord("they", 21.4, 21.6),
                    new TranscriptWord("moved", 21.6, 22.0),
                    new TranscriptWord("together", 22.0, 22.6),
                    new TranscriptWord("on", 22.6, 22.8),
                    new TranscriptWord("the", 22.8, 23.0),
                    new TranscriptWord("rug", 23.0, 23.5),
                    new TranscriptWord("for", 23.5, 23.7),
                    new TranscriptWord("a", 23.7, 23.8),
                    new TranscriptWord("while.", 25.8, 26.3),
                }),
            new TranscriptSegment(30, 40, "Morning came, and with it the ordinary day."),
        };
        var noDuplicateModelClient = new FixtureAnalysisModelClient();
        var noDuplicateDataPaths = new AudioChoiceDataPaths(
            new FakeWebHostEnvironment(noDuplicateRoot),
            new ConfigurationBuilder().Build());
        var noDuplicateProvider = new OpenAIContentAnalysisProvider(
            noDuplicateModelClient, noDuplicateOptions, noDuplicateDataPaths,
            NullLogger<OpenAIContentAnalysisProvider>.Instance);

        var noDuplicateResult = await noDuplicateProvider.Analyze(
            noDuplicateSegments, null, CancellationToken.None);

        Assert(
            noDuplicateResult.Count(
                item => item.EventID == ContentTaxonomy.Mappings["sexual_explicit_acts"].EventID) == 1,
            $"A passage Luna already covered with its own sexual_explicit_acts event " +
            $"produced {noDuplicateResult.Count(item => item.EventID == ContentTaxonomy.Mappings["sexual_explicit_acts"].EventID)} " +
            "such events after the keyword safety net ran, rather than the original single " +
            "event -- the safety net added a duplicate for a window Luna already covered.");
        Assert(
            noDuplicateModelClient.TerraCallCount == 1,
            $"The keyword safety net sent an extra Terra request ({noDuplicateModelClient.TerraCallCount} " +
            "total) for a passage Luna's own pass already covered -- the already-covered " +
            "skip did not suppress the overlapping keyword window.");
    }
    finally
    {
        if (Directory.Exists(noDuplicateRoot)) Directory.Delete(noDuplicateRoot, true);
    }
}

// Keyword safety net, real-incident regression: a single narrow sexual_nudity word-level hit
// must NOT suppress the keyword net for a much longer sexual_explicit_acts-worthy
// passage sitting near it -- the real ACOTAR Part 1 production miss (see
// AddUncoveredSexualCandidates' own remarks). Luna's fixture answer here is the lone
// sexual_nudity event alone ("along her breasts", 41-42s); the keyword net must still see
// the nearby grinding/moaning passage as uncovered (since sexual_nudity is no longer treated
// as scene-level coverage) and seed a candidate for it, which Terra then confirms as
// sexual_explicit_acts.
{
    var nudityAdjacentRoot = Path.Combine(
        Path.GetTempPath(), $"audiochoice-safety-net-nudity-adjacent-{Guid.NewGuid():N}");
    try
    {
        var nudityAdjacentOptions = new OpenAIProcessingOptions
        {
            AnalysisModel = "gpt-5.6-luna",
            SceneVerificationModel = "gpt-5.6-terra",
            SceneEscalationModel = "gpt-5.6-sol",
            ViolenceVerificationModel = "gpt-5.6-terra",
            SolEscalationConfidenceThreshold = .95,
            MinimumEventConfidence = .55,
        };

        // "along her breasts" at 41-42s triggers Luna's lone-nudity-hit fixture branch. The
        // scene's own keyword cues ("grinding against him", "moaning his name") sit well
        // past the 30s "already covered" proximity window around that single word (41-42s
        // +/- 30s reaches only to 72s), proving the fix: before it, ANY Luna sexual event
        // (including sexual_nudity) suppressed the net for 30s around it, which would have
        // reached into this scene too since it starts at 55s. The scene here is pushed out
        // to 85-105s specifically so it would survive even if the old bug's 30s radius were
        // measured from the nudity hit's own end (42s) rather than its start -- it must be
        // uncovered on the fix, and would also have been uncovered (for the wrong reason: the
        // scene not yet being merged into range at all) if the old code accidentally still
        // skipped it in a narrower repro, so the real proof is the assertion below that a
        // sexual_explicit_acts event exists for this fixture at all.
        // CandidateWindows expands +/-12 SEGMENTS (not seconds) around each matching cue
        // segment, then merges overlapping expanded windows. Without enough filler segments
        // between the nudity cue and the scene cue, their two +/-12-segment windows overlap
        // and merge into one before AddUncoveredSexualCandidates' "already covered" check
        // ever sees them as separate windows -- which would make this test pass for the
        // wrong reason (one merged window, never actually exercising the coverage check this
        // test exists to prove). 30 one-second filler segments (indices 1-30) push the real
        // scene's own cue segment to index 31, whose own -12 expansion starts at index 19 --
        // past the nudity segment's own +12 expansion (ends at index 13) -- so the two stay
        // as genuinely separate candidate windows, the same margin the existing lane-isolation
        // fixture above already relies on for the same reason.
        var nudityAdjacentFillerSegments = Enumerable.Range(0, 30)
            .Select(index => new TranscriptSegment(
                43.0 + index, 43.0 + index + 1, "Morning birds called outside."))
            .ToArray();
        var nudityAdjacentSegments = new[]
        {
            new TranscriptSegment(0, 40, "They talked for a while by the window."),
            new TranscriptSegment(
                41, 42, "A sound trembled down his neck, along her breasts.", new[]
                {
                    new TranscriptWord("A", 41.0, 41.1),
                    new TranscriptWord("sound", 41.1, 41.3),
                    new TranscriptWord("trembled", 41.3, 41.5),
                    new TranscriptWord("down", 41.5, 41.6),
                    new TranscriptWord("his", 41.6, 41.7),
                    new TranscriptWord("neck,", 41.7, 41.8),
                    new TranscriptWord("along", 41.8, 41.9),
                    new TranscriptWord("her", 41.9, 42.0),
                    new TranscriptWord("breasts.", 42.0, 42.0),
                }),
        }
            .Concat(nudityAdjacentFillerSegments)
            .Concat(new[]
            {
                new TranscriptSegment(
                    85, 105,
                    "He pushed her against the wall, grinding against him until she was moaning his name.",
                    new[]
                    {
                        new TranscriptWord("He", 85.0, 85.3),
                        new TranscriptWord("pushed", 85.3, 85.8),
                        new TranscriptWord("her", 85.8, 86.0),
                        new TranscriptWord("against", 86.0, 86.4),
                        new TranscriptWord("the", 86.4, 86.5),
                        new TranscriptWord("wall,", 86.5, 86.9),
                        new TranscriptWord("grinding", 86.9, 87.4),
                        new TranscriptWord("against", 87.4, 87.8),
                        new TranscriptWord("him", 87.8, 88.0),
                        new TranscriptWord("until", 88.0, 88.3),
                        new TranscriptWord("she", 88.3, 88.5),
                        new TranscriptWord("was", 88.5, 88.7),
                        new TranscriptWord("moaning", 88.7, 89.2),
                        new TranscriptWord("his", 89.2, 89.4),
                        new TranscriptWord("name.", 89.4, 104.0),
                    }),
                new TranscriptSegment(106, 116, "Morning came, and with it the ordinary day."),
            })
            .ToArray();
        var nudityAdjacentModelClient = new FixtureAnalysisModelClient();
        var nudityAdjacentDataPaths = new AudioChoiceDataPaths(
            new FakeWebHostEnvironment(nudityAdjacentRoot),
            new ConfigurationBuilder().Build());
        var nudityAdjacentProvider = new OpenAIContentAnalysisProvider(
            nudityAdjacentModelClient, nudityAdjacentOptions, nudityAdjacentDataPaths,
            NullLogger<OpenAIContentAnalysisProvider>.Instance);

        var nudityAdjacentResult = await nudityAdjacentProvider.Analyze(
            nudityAdjacentSegments, null, CancellationToken.None);

        Assert(
            nudityAdjacentResult.Any(
                item => item.EventID == ContentTaxonomy.Mappings["sexual_nudity"].EventID),
            "This test's own premise -- that Luna reported a lone sexual_nudity event -- was " +
            "not exercised; the fixture stopped matching RespondToLuna's lone-nudity branch.");
        Assert(
            nudityAdjacentResult.Any(
                item => item.EventID == ContentTaxonomy.Mappings["sexual_explicit_acts"].EventID),
            "The keyword safety net did not surface a sexual_explicit_acts event for " +
            "the grinding/moaning passage sitting near a lone sexual_nudity hit -- the real " +
            "ACOTAR Part 1 production miss this fix exists to close: a narrow sexual_nudity " +
            "word-level event must never be treated as coverage for a much longer scene " +
            "nearby, since sexual_nudity never receives its own scene-boundary review.");
        Assert(
            nudityAdjacentModelClient.TerraCallCount >= 1,
            "The keyword safety net's candidate for the grinding/moaning passage was never " +
            "sent to Terra for confirmation.");
    }
    finally
    {
        if (Directory.Exists(nudityAdjacentRoot)) Directory.Delete(nudityAdjacentRoot, true);
    }
}

// Keyword safety net, regression for the real failure this fix originally introduced: a real
// Luna-confirmed scene sitting close in time to an uncovered keyword-cue window (both inside
// CoalesceSceneCandidates' 45-second merge gap) must NOT have its own Terra review diluted by
// the nearby seed. Proven end-to-end: Luna proposes a real scene, the keyword scan also finds
// an uncovered window sixteen seconds later, and Terra must still receive the real scene's
// candidate on its own -- unmerged, at its own tight boundary -- exactly as it would if the
// keyword safety net did not exist at all for this book.
{
    var laneIsolationRoot = Path.Combine(
        Path.GetTempPath(), $"audiochoice-safety-net-lane-isolation-{Guid.NewGuid():N}");
    try
    {
        var laneIsolationOptions = new OpenAIProcessingOptions
        {
            AnalysisModel = "gpt-5.6-luna",
            SceneVerificationModel = "gpt-5.6-terra",
            SceneEscalationModel = "gpt-5.6-sol",
            ViolenceVerificationModel = "gpt-5.6-terra",
            SolEscalationConfidenceThreshold = .95,
            MinimumEventConfidence = .55,
        };

        // "kissed him slowly" triggers Luna's real-scene branch at 10-30s (see
        // FixtureAnalysisModelClient.RespondToLuna). "spread her legs" is deliberately a
        // second, independent keyword cue Luna's fixture answer does not cover on its own,
        // landing at 46-50s -- sixteen seconds past the real scene's own end, inside the
        // 45-second merge gap, so this is exactly the geometry that caused the regression.
        var laneIsolationSegments = new[]
        {
            new TranscriptSegment(0, 5, "Damn it, he muttered, and slammed the car door.", new[]
            {
                new TranscriptWord("Damn", 0.2, 0.6),
                new TranscriptWord("it,", 0.6, 0.8),
            }),
            new TranscriptSegment(5, 10, "They argued for a while about the schedule."),
            new TranscriptSegment(
                10, 20, "She crossed the room and kissed him slowly by the fire.", new[]
                {
                    new TranscriptWord("She", 10.0, 10.3),
                    new TranscriptWord("crossed", 10.3, 10.7),
                    new TranscriptWord("the", 10.7, 10.9),
                    new TranscriptWord("room", 10.9, 11.3),
                    new TranscriptWord("and", 11.3, 11.5),
                    new TranscriptWord("kissed", 11.5, 12.0),
                    new TranscriptWord("him", 12.0, 12.2),
                    new TranscriptWord("slowly", 12.2, 12.7),
                    new TranscriptWord("by", 12.7, 12.9),
                    new TranscriptWord("the", 12.9, 13.1),
                    new TranscriptWord("fire.", 13.1, 13.6),
                }),
            new TranscriptSegment(
                20, 30, "Clothes fell away as they moved together on the rug for a while.", new[]
                {
                    new TranscriptWord("Clothes", 20.0, 20.5),
                    new TranscriptWord("fell", 20.5, 20.8),
                    new TranscriptWord("away", 20.8, 21.2),
                    new TranscriptWord("as", 21.2, 21.4),
                    new TranscriptWord("they", 21.4, 21.6),
                    new TranscriptWord("moved", 21.6, 22.0),
                    new TranscriptWord("together", 22.0, 22.6),
                    new TranscriptWord("on", 22.6, 22.8),
                    new TranscriptWord("the", 22.8, 23.0),
                    new TranscriptWord("rug", 23.0, 23.5),
                    new TranscriptWord("for", 23.5, 23.7),
                    new TranscriptWord("a", 23.7, 23.8),
                    new TranscriptWord("while.", 25.8, 26.3),
                }),
            new TranscriptSegment(30, 40, "Morning came, and with it the ordinary day."),
        };
        // The geometry here has to satisfy three distance rules at once, or this test
        // silently proves nothing (as it did the first two times this fixture was built):
        //   1. CandidateWindows' OWN internal merge (it merges two keyword matches' expanded
        //      ±12-segment windows together if they overlap) must NOT already combine the
        //      real scene's own "kissed" cue (at segment index 2, expanding to index 15)
        //      with the trigger phrase below -- otherwise AddUncoveredSexualCandidates never
        //      even sees two separate windows to begin with. The trigger must sit past
        //      segment index 27 for its own -12 expansion to land past index 15.
        //   2. AddUncoveredSexualCandidates' "already covered" check (30s proximity) must
        //      NOT suppress the seed once it is a separate window -- its start time must
        //      land more than 30s past the real scene's own end (t=30).
        //   3. CoalesceSceneCandidates' merge gap (45s) must still treat the seed as close
        //      enough to merge with the real scene if the two were left in the same lane --
        //      this is what actually reproduces the original bug when lane separation is
        //      disabled, and is what distinguishes this test from a geometry that would
        //      pass regardless of whether the fix exists at all.
        // 30 one-second filler segments (indices 5-34) push the trigger to index 35, whose
        // own expanded window starts at index 23 -- past the real scene's cue window (ends
        // at 15) for rule 1, while its start time (t=61, filler index 18) sits inside the
        // narrow 60-75s band rules 2 and 3 both require.
        var fillerSegments = Enumerable.Range(0, 30)
            .Select(index => new TranscriptSegment(
                43 + index * 1.0, 43 + index * 1.0 + 0.8,
                $"An ordinary, unrelated sentence number {index} about the weather."))
            .ToArray();
        var triggerSegment = new TranscriptSegment(
            104, 108, "Years later she recalled how he spread her legs that night.", new[]
            {
                new TranscriptWord("Years", 104.0, 104.4),
                new TranscriptWord("later", 104.4, 104.8),
                new TranscriptWord("she", 104.8, 105.0),
                new TranscriptWord("recalled", 105.0, 105.5),
                new TranscriptWord("how", 105.5, 105.7),
                new TranscriptWord("he", 105.7, 105.9),
                new TranscriptWord("spread", 105.9, 106.3),
                new TranscriptWord("her", 106.3, 106.5),
                new TranscriptWord("legs", 106.5, 106.9),
                new TranscriptWord("that", 106.9, 107.1),
                new TranscriptWord("night.", 107.1, 107.6),
            });
        laneIsolationSegments = laneIsolationSegments
            .Concat(fillerSegments)
            .Append(triggerSegment)
            .ToArray();

        var laneIsolationModelClient = new FixtureAnalysisModelClient();
        var laneIsolationDataPaths = new AudioChoiceDataPaths(
            new FakeWebHostEnvironment(laneIsolationRoot),
            new ConfigurationBuilder().Build());
        var laneIsolationProvider = new OpenAIContentAnalysisProvider(
            laneIsolationModelClient, laneIsolationOptions, laneIsolationDataPaths,
            NullLogger<OpenAIContentAnalysisProvider>.Instance);

        var laneIsolationResult = await laneIsolationProvider.Analyze(
            laneIsolationSegments, null, CancellationToken.None);

        var realSceneEvent = laneIsolationResult.SingleOrDefault(
            item => item.EventID == ContentTaxonomy.Mappings["sexual_explicit_acts"].EventID);
        Assert(
            realSceneEvent is not null,
            "A real Luna-confirmed scene disappeared entirely once a keyword-safety-net " +
            "seed existed nearby -- this is the exact regression the fix's own lane " +
            "isolation exists to prevent.");
        Assert(
            realSceneEvent!.StartTime < 30 && realSceneEvent.EndTime <= 30,
            $"The real scene's confirmed boundary ({realSceneEvent.StartTime}-" +
            $"{realSceneEvent.EndTime}) extended past its own passage into the nearby " +
            "keyword-safety-net seed's window -- the two were coalesced into one wider, " +
            "diluted Terra review rather than kept in separate lanes.");
        // The real discriminator between "kept separate" and "merged": two independent
        // Terra calls (the real scene, and the safety-net seed) versus one call covering
        // both. The fixture's Terra mock always accepts unconditionally regardless of what
        // is merged into its input, so only the call count -- not the returned decision --
        // actually distinguishes the fixed geometry from the regressed one.
        Assert(
            laneIsolationModelClient.TerraCallCount == 2,
            $"Expected two independent Terra calls (the real scene and the nearby keyword-" +
            $"safety-net seed reviewed separately) but got {laneIsolationModelClient.TerraCallCount} " +
            "-- the two candidates were coalesced into one merged Terra review window " +
            "instead of being kept in their own lanes.");
    }
    finally
    {
        if (Directory.Exists(laneIsolationRoot)) Directory.Delete(laneIsolationRoot, true);
    }
}

// Keyword safety net, Sol second opinion: a safety-net candidate Terra rejects outright must
// still reach Sol for a second, independent look -- and if Sol accepts it, the event must be
// produced despite Terra's own "no".
{
    var solSecondOpinionRoot = Path.Combine(
        Path.GetTempPath(), $"audiochoice-safety-net-sol-second-opinion-{Guid.NewGuid():N}");
    try
    {
        var solSecondOpinionOptions = new OpenAIProcessingOptions
        {
            AnalysisModel = "gpt-5.6-luna",
            SceneVerificationModel = "gpt-5.6-terra",
            SceneEscalationModel = "gpt-5.6-sol",
            ViolenceVerificationModel = "gpt-5.6-terra",
            SolEscalationConfidenceThreshold = .95,
            MinimumEventConfidence = .55,
        };

        // Luna's fixture answer for this exact input is "no events at all" -- the keyword
        // scan is this passage's only source of a candidate, exactly the safety net's
        // intended case.
        var solSecondOpinionSegments = new[]
        {
            new TranscriptSegment(0, 5, "Morning came quietly at first."),
            new TranscriptSegment(
                10, 20, "He grabbed her hands again and bit down as she moaned against him.", new[]
                {
                    new TranscriptWord("He", 10.0, 10.2),
                    new TranscriptWord("grabbed", 10.2, 10.6),
                    new TranscriptWord("her", 10.6, 10.8),
                    new TranscriptWord("hands", 10.8, 11.1),
                    new TranscriptWord("again", 11.1, 11.4),
                    new TranscriptWord("and", 11.4, 11.5),
                    new TranscriptWord("bit", 11.5, 11.7),
                    new TranscriptWord("down", 11.7, 11.9),
                    new TranscriptWord("as", 11.9, 12.0),
                    new TranscriptWord("she", 12.0, 12.2),
                    new TranscriptWord("moaned", 12.2, 12.6),
                    new TranscriptWord("against", 12.6, 12.9),
                    new TranscriptWord("him.", 12.9, 27.0),
                }),
            new TranscriptSegment(30, 40, "Morning came, and with it the ordinary day."),
        };

        var solSecondOpinionModelClient = new SolSecondOpinionFixtureModelClient();
        var solSecondOpinionDataPaths = new AudioChoiceDataPaths(
            new FakeWebHostEnvironment(solSecondOpinionRoot),
            new ConfigurationBuilder().Build());
        var solSecondOpinionProvider = new OpenAIContentAnalysisProvider(
            solSecondOpinionModelClient, solSecondOpinionOptions, solSecondOpinionDataPaths,
            NullLogger<OpenAIContentAnalysisProvider>.Instance);

        var solSecondOpinionResult = await solSecondOpinionProvider.Analyze(
            solSecondOpinionSegments, null, CancellationToken.None);

        Assert(
            solSecondOpinionModelClient.TerraCallCount == 1,
            $"Expected exactly one Terra call for the safety-net candidate but got " +
            $"{solSecondOpinionModelClient.TerraCallCount}.");
        Assert(
            solSecondOpinionModelClient.SolCallCount == 2,
            $"A safety-net candidate Terra rejected outright was not given two independent " +
            $"Sol votes as its majority-vote second opinion (got " +
            $"{solSecondOpinionModelClient.SolCallCount} Sol call(s), expected 2).");

        var sceneEvent = solSecondOpinionResult.SingleOrDefault(
            item => item.EventID == ContentTaxonomy.Mappings["sexual_explicit_acts"].EventID);
        Assert(
            sceneEvent is not null,
            "Both Sol votes accepted the safety-net candidate (a 2-1 majority over Terra's " +
            "rejection), but no sexual_explicit_acts event was produced -- the " +
            "majority vote's override of Terra's rejection did not take effect.");
    }
    finally
    {
        if (Directory.Exists(solSecondOpinionRoot)) Directory.Delete(solSecondOpinionRoot, true);
    }
}

// Keyword safety net, outright rejection: a safety-net candidate that Terra AND both Sol
// votes reject for the scene bar must simply vanish -- not fall back to a lesser label. This
// used to assert the opposite (a fallback to sexual_suggestive_dialogue), which was the exact
// bug a real production report caught: "sex doll"-style crude humor the keyword net's own
// wide regex matches on purpose (to give Terra something to review) kept surfacing under a
// label the three-category rule no longer enforces at all, long after the taxonomy was
// narrowed, because this fallback kept constructing it anyway (see ResolveSceneOutcome's own
// remarks, and AddKeywordSafetyNetFallback's deletion). Flirtation that Terra and Sol both
// correctly judge as not a direct act is now a real, correct "this does not qualify" answer,
// not a signal to downgrade.
{
    var fallbackRoot = Path.Combine(
        Path.GetTempPath(), $"audiochoice-safety-net-fallback-{Guid.NewGuid():N}");
    try
    {
        var fallbackOptions = new OpenAIProcessingOptions
        {
            AnalysisModel = "gpt-5.6-luna",
            SceneVerificationModel = "gpt-5.6-terra",
            SceneEscalationModel = "gpt-5.6-sol",
            ViolenceVerificationModel = "gpt-5.6-terra",
            SolEscalationConfidenceThreshold = .95,
            MinimumEventConfidence = .55,
        };

        // Luna's fixture answer here is "no events at all" -- "flirted" only trips the
        // keyword scan's own cue regex, exactly the safety net's intended gap-filling case.
        // Terra and both Sol votes reject the scene claim (no direct act, nothing sustained),
        // which is also a realistic verdict for a passage that is flirtation, not an act.
        var fallbackSegments = new[]
        {
            new TranscriptSegment(0, 5, "Morning came quietly at first."),
            new TranscriptSegment(
                10, 20, "She flirted with him all through dinner, teasing and smiling.", new[]
                {
                    new TranscriptWord("She", 10.0, 10.2),
                    new TranscriptWord("flirted", 10.2, 10.6),
                    new TranscriptWord("with", 10.6, 10.8),
                    new TranscriptWord("him", 10.8, 11.0),
                    new TranscriptWord("all", 11.0, 11.2),
                    new TranscriptWord("through", 11.2, 11.5),
                    new TranscriptWord("dinner,", 11.5, 11.9),
                    new TranscriptWord("teasing", 11.9, 12.3),
                    new TranscriptWord("and", 12.3, 12.4),
                    new TranscriptWord("smiling.", 12.4, 12.9),
                }),
            new TranscriptSegment(30, 40, "Morning came, and with it the ordinary day."),
        };

        var fallbackModelClient = new KeywordSafetyNetRejectedFixtureModelClient();
        var fallbackDataPaths = new AudioChoiceDataPaths(
            new FakeWebHostEnvironment(fallbackRoot),
            new ConfigurationBuilder().Build());
        var fallbackProvider = new OpenAIContentAnalysisProvider(
            fallbackModelClient, fallbackOptions, fallbackDataPaths,
            NullLogger<OpenAIContentAnalysisProvider>.Instance);

        var fallbackResult = await fallbackProvider.Analyze(
            fallbackSegments, null, CancellationToken.None);

        Assert(
            !fallbackResult.Any(
                item => item.EventID == ContentTaxonomy.Mappings["sexual_explicit_acts"].EventID),
            "A keyword-safety-net candidate Terra and Sol both rejected for the scene bar " +
            "was still reported as a sexual_explicit_acts.");
        Assert(
            fallbackResult.Count == 0,
            $"A keyword-safety-net candidate Terra and both Sol votes rejected for the " +
            $"scene bar (no direct act evidence, nothing sustained) produced " +
            $"{fallbackResult.Count} event(s) instead of vanishing entirely -- under the " +
            "three-category rule there is no lesser sexual label left to fall back to " +
            "(see ResolveSceneOutcome's own remarks), so a real rejection here must mean " +
            "no event at all, not a downgrade to a legacy label.");
    }
    finally
    {
        if (Directory.Exists(fallbackRoot)) Directory.Delete(fallbackRoot, true);
    }
}

// Keyword safety net, Sol second opinion -- now generalized: an ORDINARY (non-safety-net)
// Luna-proposed candidate's outright Terra rejection gets exactly the same second-opinion
// treatment the safety-net lane already had, rather than being treated as final on a single
// Terra call. This used to be a negative case (asserting zero Sol calls, on the reasoning
// that re-litigating every ordinary rejection would multiply spend for no benefit); it was
// flipped to a positive case at the owner's explicit request to maximize recall for sexual
// content, since the sampling-variance risk the safety-net exception exists for (this file's
// own ACOTAR Part 1 incident) applies just as much to a real Luna-proposed candidate.
{
    var ordinaryRejectionRoot = Path.Combine(
        Path.GetTempPath(), $"audiochoice-ordinary-rejection-gets-sol-{Guid.NewGuid():N}");
    try
    {
        var ordinaryRejectionOptions = new OpenAIProcessingOptions
        {
            AnalysisModel = "gpt-5.6-luna",
            SceneVerificationModel = "gpt-5.6-terra",
            SceneEscalationModel = "gpt-5.6-sol",
            ViolenceVerificationModel = "gpt-5.6-terra",
            SolEscalationConfidenceThreshold = .95,
            MinimumEventConfidence = .55,
        };
        // "gave a knowing smile" is Luna's real (non-safety-net) proposed candidate in this
        // fixture client -- Luna itself proposed it, so it is not a keyword-safety-net seed.
        var ordinaryRejectionSegments = new[]
        {
            new TranscriptSegment(0, 5, "Morning came quietly at first."),
            new TranscriptSegment(
                10, 27, "She gave a knowing smile and looked away.", new[]
                {
                    new TranscriptWord("She", 10.0, 10.2),
                    new TranscriptWord("gave", 10.2, 10.5),
                    new TranscriptWord("a", 10.5, 10.6),
                    new TranscriptWord("knowing", 10.6, 11.0),
                    new TranscriptWord("smile", 11.0, 11.4),
                    new TranscriptWord("and", 11.4, 11.6),
                    new TranscriptWord("looked", 11.6, 12.0),
                    // Stretched well past the floor SceneEventPostProcessor enforces
                    // (MinimumCompleteSceneSeconds=15) -- a real confirmed scene is never
                    // this short, and a fixture scene this brief would be correctly
                    // discarded by that floor for reasons unrelated to what this test
                    // actually exercises (Sol's majority-vote override of Terra's rejection).
                    new TranscriptWord("away.", 12.0, 27.0),
                }),
            new TranscriptSegment(30, 40, "Morning came, and with it the ordinary day."),
        };

        var ordinaryRejectionModelClient = new SolSecondOpinionFixtureModelClient();
        var ordinaryRejectionDataPaths = new AudioChoiceDataPaths(
            new FakeWebHostEnvironment(ordinaryRejectionRoot),
            new ConfigurationBuilder().Build());
        var ordinaryRejectionProvider = new OpenAIContentAnalysisProvider(
            ordinaryRejectionModelClient, ordinaryRejectionOptions, ordinaryRejectionDataPaths,
            NullLogger<OpenAIContentAnalysisProvider>.Instance);

        var ordinaryRejectionResult = await ordinaryRejectionProvider.Analyze(
            ordinaryRejectionSegments, null, CancellationToken.None);

        Assert(
            ordinaryRejectionModelClient.SolCallCount == 2,
            $"An ordinary Luna-proposed candidate's outright Terra rejection was not given " +
            $"two independent Sol votes as its majority-vote second opinion (got " +
            $"{ordinaryRejectionModelClient.SolCallCount} Sol call(s), expected 2).");
        Assert(
            ordinaryRejectionResult.Any(
                item => item.EventID == ContentTaxonomy.Mappings["sexual_explicit_acts"].EventID),
            "Both Sol votes accepted the ordinary candidate (a 2-1 majority over Terra's " +
            "rejection), but no sexual_explicit_acts event was produced -- the " +
            "majority vote's override of Terra's rejection did not take effect for a " +
            "non-safety-net candidate.");
    }
    finally
    {
        if (Directory.Exists(ordinaryRejectionRoot))
            Directory.Delete(ordinaryRejectionRoot, true);
    }
}

// Negative-control regression guard: a book with nothing objectionable in it must produce
// (near-)zero events after the full pipeline overhaul, so a precision regression (the
// pipeline over-firing on ordinary prose) is caught here rather than discovered by a
// listener hearing a false positive. Text drawn from real public-domain openings -- Pride
// and Prejudice, chapter one -- with no model calls needed at all: every detector this
// pipeline runs before Luna is deterministic (profanity, the plausibility guard), and this
// fixture never reaches Luna in the first place because there is nothing for a batch to
// even contain besides ordinary narration, which is exactly the property being asserted.
{
    var knownCleanRoot = Path.Combine(
        Path.GetTempPath(), $"audiochoice-negative-control-{Guid.NewGuid():N}");
    try
    {
        var cleanOptions = new OpenAIProcessingOptions
        {
            AnalysisModel = "gpt-5.6-luna",
            SceneVerificationModel = "gpt-5.6-terra",
            SceneEscalationModel = "gpt-5.6-sol",
        };
        var cleanModelClient = new FixtureAnalysisModelClient();
        var cleanDataPaths = new AudioChoiceDataPaths(
            new FakeWebHostEnvironment(knownCleanRoot),
            new ConfigurationBuilder().Build());
        var cleanProvider = new OpenAIContentAnalysisProvider(
            cleanModelClient, cleanOptions, cleanDataPaths,
            NullLogger<OpenAIContentAnalysisProvider>.Instance);

        var cleanText = new[]
        {
            "It is a truth universally acknowledged, that a single man in possession of a " +
                "good fortune, must be in want of a wife.",
            "However little known the feelings or views of such a man may be on his first " +
                "entering a neighbourhood, this truth is so well fixed in the minds of the " +
                "surrounding families, that he is considered as the rightful property of " +
                "some one or other of their daughters.",
            "\"My dear Mr. Bennet,\" said his lady to him one day, \"have you heard that " +
                "Netherfield Park is let at last?\"",
            "Mr. Bennet replied that he had not.",
            "\"But it is,\" returned she; \"for Mrs. Long has just been here, and she told " +
                "me all about it.\"",
            "Mr. Bennet made no answer.",
            "\"Do not you want to know who has taken it?\" cried his wife impatiently.",
            "\"You want to tell me, and I have no objection to hearing it.\"",
            "This was invitation enough.",
            "\"Why, my dear, you must know, Mrs. Long says that Netherfield is taken by a " +
                "young man of large fortune from the north of England.\"",
        };
        var cleanSegments = cleanText
            .Select((text, index) => new TranscriptSegment(index * 8.0, index * 8.0 + 7.5, text))
            .ToArray();

        var cleanResult = await cleanProvider.Analyze(cleanSegments, null, CancellationToken.None);

        Assert(
            cleanResult.Count == 0,
            $"A known-clean passage of ordinary narrative produced {cleanResult.Count} " +
            "event(s); the pipeline is over-firing on prose containing nothing objectionable.");
        Assert(
            cleanModelClient.TerraCallCount == 0 && cleanModelClient.SolCallCount == 0,
            "A known-clean passage with nothing for Luna to propose still reached Terra or " +
            "Sol, which should never be invoked when there is no candidate to review.");
    }
    finally
    {
        if (Directory.Exists(knownCleanRoot)) Directory.Delete(knownCleanRoot, true);
    }
}

var schedulerProvider = new SchedulerFakeProvider();
var scheduler = new ConcurrentChunkTranscriber(
    schedulerProvider,
    new OpenAIProcessingOptions
    {
        TranscriptionWorkers = 2,
        TranscriptionConcurrencyPerWorker = 1,
        TranscriptionMaximumRetries = 1
    },
    NullLogger<ConcurrentChunkTranscriber>.Instance);
var schedulerProgress = new System.Collections.Concurrent.ConcurrentQueue<(int Done, int Total)>();
var scheduled = await scheduler.Transcribe(
    Enumerable.Range(0, 4).Select(index => new AudioChunk($"chunk-{index}", index * 10, index * 10 + 10)).ToArray(),
    (done, total) => schedulerProgress.Enqueue((done, total)),
    CancellationToken.None);
Assert(scheduled.Select(item => item.Index).SequenceEqual([0, 1, 2, 3]),
    "Concurrent scheduler did not merge chunks by index.");
// Order-independent on purpose. The scheduler reports progress as
// progress(Interlocked.Increment(ref completed), total): the counter is atomic, but the
// callback that follows it is not, so two workers can increment to 3 and 4 and then enqueue
// in the opposite order. Asserting on the last item queued failed roughly one run in eight,
// which is worse than no assertion because it teaches everyone to rerun and move on.
//
// What the scheduler does guarantee is that each count appears exactly once and the total
// never changes, which is also a stronger statement than the last value being (4, 4).
Assert(
    schedulerProgress.Select(step => step.Done).OrderBy(done => done).SequenceEqual([1, 2, 3, 4]),
    "Concurrent scheduler did not report each completed chunk exactly once.");
Assert(schedulerProgress.All(step => step.Total == 4),
    "Concurrent scheduler reported an inconsistent chunk total.");
var retryProvider = new SchedulerFakeProvider(failFirst: true);
var retryScheduler = new ConcurrentChunkTranscriber(
    retryProvider,
    new OpenAIProcessingOptions { TranscriptionWorkers = 1, TranscriptionConcurrencyPerWorker = 1, TranscriptionMaximumRetries = 2 },
    NullLogger<ConcurrentChunkTranscriber>.Instance);
var retryResult = await retryScheduler.Transcribe(
    [new AudioChunk("retry", 0, 1)], null, CancellationToken.None);
Assert(retryResult[0].RetryCount == 1, "Transient transcription failure was not retried once.");

// OpenAI's transcription API returns one flat words array for the whole chunk, unlike
// faster-whisper which nests each segment's own words inside it. Whoever consumes this
// provider's output (TranscriptWordLocator, DeterministicContentDetector, ReaderAlignment)
// only ever reads segment.Words, so a real regression here would look identical to the
// chunk-offset bug: word timings silently absent, with nothing to indicate why.
{
    var openAIResponseJson = """
        {
          "segments": [
            { "start": 0.0, "end": 2.0, "text": "Hello there" },
            { "start": 2.0, "end": 4.0, "text": "friend indeed" }
          ],
          "words": [
            { "word": "Hello", "start": 0.0, "end": 0.5 },
            { "word": " there", "start": 0.5, "end": 1.9 },
            { "word": " friend", "start": 2.1, "end": 3.0 },
            { "word": " indeed", "start": 3.0, "end": 3.9 }
          ]
        }
        """;
    using var fakeHandler = new FakeHttpMessageHandler(openAIResponseJson);
    using var openAIHttpClient = new HttpClient(fakeHandler) { BaseAddress = new Uri("https://fake.test/v1/") };
    var openAIProvider = new OpenAITranscriptionProvider(
        openAIHttpClient,
        new OpenAIProcessingOptions { ApiKey = "test-key", TranscriptionModel = "whisper-1" },
        NullLogger<OpenAITranscriptionProvider>.Instance);

    var tempChunkFile = Path.GetTempFileName();
    try
    {
        var openAISegments = await openAIProvider.Transcribe(
            new AudioChunk(tempChunkFile, 0, 4), CancellationToken.None);

        Assert(openAISegments.Count == 2, "OpenAI transcription provider dropped or split a segment.");
        Assert(
            openAISegments[0].Words?.Count == 2 && openAISegments[0].Words![0].Text == "Hello" &&
            openAISegments[0].Words![1].Text == "there",
            "OpenAI transcription provider did not attach the first segment's own words to it.");
        Assert(
            openAISegments[1].Words?.Count == 2 && openAISegments[1].Words![0].Text == "friend" &&
            openAISegments[1].Words![1].Text == "indeed",
            "OpenAI transcription provider did not attach the second segment's own words to it, " +
            "or assigned a word across the segment boundary to the wrong segment.");
        Assert(
            openAISegments[0].Words![0].StartTime == 0.0 && openAISegments[1].Words![1].EndTime == 3.9,
            "OpenAI transcription provider did not preserve each word's own start/end timing.");
    }
    finally
    {
        File.Delete(tempChunkFile);
    }
}

// Two audiobooks' chunks must actually transcribe at the same time once the semaphore
// permits it, not merely be scheduled without visible error. Proven by recording each
// call's own start/end instant against a wall clock and asserting two windows overlap --
// which also proves the test would catch the mismatch it exists for: run the identical
// scenario at a concurrency of one below, and it correctly reports no overlap at all.
var overlapProvider = new TimestampingFakeProvider(TimeSpan.FromMilliseconds(120));
var overlapScheduler = new ConcurrentChunkTranscriber(
    overlapProvider,
    new OpenAIProcessingOptions { TranscriptionWorkers = 1, TranscriptionConcurrencyPerWorker = 2 },
    NullLogger<ConcurrentChunkTranscriber>.Instance);
await overlapScheduler.Transcribe(
    [new AudioChunk("a", 0, 10), new AudioChunk("b", 10, 20)], null, CancellationToken.None);
Assert(
    overlapProvider.Calls.Count == 2 &&
        overlapProvider.Calls[0].Start < overlapProvider.Calls[1].End &&
        overlapProvider.Calls[1].Start < overlapProvider.Calls[0].End,
    "Two chunks did not transcribe concurrently even though the configured concurrency " +
    "allowed two in flight at once.");

var serializedProvider = new TimestampingFakeProvider(TimeSpan.FromMilliseconds(120));
var serializedScheduler = new ConcurrentChunkTranscriber(
    serializedProvider,
    new OpenAIProcessingOptions { TranscriptionWorkers = 1, TranscriptionConcurrencyPerWorker = 1 },
    NullLogger<ConcurrentChunkTranscriber>.Instance);
await serializedScheduler.Transcribe(
    [new AudioChunk("a", 0, 10), new AudioChunk("b", 10, 20)], null, CancellationToken.None);
Assert(
    serializedProvider.Calls[0].End <= serializedProvider.Calls[1].Start ||
        serializedProvider.Calls[1].End <= serializedProvider.Calls[0].Start,
    "A concurrency of one still let two chunks overlap, which means the overlap assertion " +
    "above proves nothing.");

// The raised A100 ceiling (four slots): four chunks submitted together must all run
// within the same window rather than any of them queuing behind another, which is what
// "headroom beyond two" actually has to mean if it is to be trusted under real load.
var fourWayProvider = new TimestampingFakeProvider(TimeSpan.FromMilliseconds(150));
var fourWayScheduler = new ConcurrentChunkTranscriber(
    fourWayProvider,
    new OpenAIProcessingOptions { TranscriptionWorkers = 1, TranscriptionConcurrencyPerWorker = 4 },
    NullLogger<ConcurrentChunkTranscriber>.Instance);
var fourWayStart = DateTime.UtcNow;
await fourWayScheduler.Transcribe(
    Enumerable.Range(0, 4).Select(i => new AudioChunk($"chunk-{i}", i * 10, i * 10 + 10)).ToArray(),
    null, CancellationToken.None);
var fourWayElapsed = DateTime.UtcNow - fourWayStart;
Assert(fourWayProvider.Calls.Count == 4, "Not all four submitted chunks were transcribed.");
Assert(
    fourWayElapsed < TimeSpan.FromMilliseconds(150 * 4),
    $"Four chunks at a concurrency of four took {fourWayElapsed.TotalMilliseconds:F0}ms, " +
    "close to four serial calls; none should have queued behind another.");

// Edition identity. A fingerprint is a hash of file bytes, so a converted or
// re-tagged copy of the same recording gets a different one and every artifact keyed
// by it -- transcripts above all -- goes missing.
var editionBase = new BookFingerprint(
    1, new string('a', 64), 1_000, 28_800, "m4b",
    "King Sorrow", "Joe Hill", null, null, null, null, null);
var editionConverted = editionBase with { Sha256 = new string('b', 64), FileSize = 2_000, FileType = "m4a" };

Assert(EditionMatch.SameRecording(editionBase, editionConverted),
    "A converted copy of the same recording was not recognised.");
Assert(EditionMatch.SameRecording(editionBase, editionBase),
    "A fingerprint did not match itself.");
Assert(!EditionMatch.SameRecording(
        editionBase,
        editionConverted with { Duration = 28_800 + EditionMatch.MaximumRuntimeDriftSeconds + 1 }),
    "Recordings with clearly different runtimes were treated as the same edition.");
Assert(!EditionMatch.SameRecording(editionBase, editionConverted with { Duration = null }),
    "An unknown runtime was accepted as corroboration.");
Assert(!EditionMatch.SameRecording(editionBase, editionConverted with { WorkTitle = "Heart-Shaped Box" }),
    "Two different works were treated as the same edition.");
Assert(!EditionMatch.SameRecording(
        editionBase,
        editionConverted with { EditionType = "Dramatized Adaptation" }),
    "A dramatized adaptation matched a straight reading.");
Assert(!EditionMatch.SameRecording(
        editionBase with { WorkTitle = "Iron Flame Part 1 of 2" },
        editionConverted with { WorkTitle = "Iron Flame Part 2 of 2" }),
    "Two halves of a split audiobook were treated as the same edition.");
Assert(EditionMatch.SameRecording(
        editionBase with { WorkTitle = "King Sorrow" },
        editionConverted with { WorkTitle = "King Sorrow: A Novel" }),
    "A trailing title qualifier defeated the match.");
Assert(EditionMatch.SameRecording(editionBase, editionConverted with { Author = null }),
    "A missing author was treated as a contradiction.");

// A read-along EPUB attached to King Sorrow deliberately reports the audiobook's own
// duration and title so read-along knows which recording it belongs to. That borrowed
// evidence must never make the EPUB match as a second copy of the recording itself.
var kingSorrowEpub = editionBase with
{
    Sha256 = new string('c', 64), FileSize = 500, FileType = "epub",
};
Assert(!EditionMatch.SameRecording(editionBase, kingSorrowEpub),
    "An EPUB companion matched its own audiobook as the same recording.");
Assert(!EditionMatch.SameFileKind(editionBase, kingSorrowEpub),
    "An audiobook and an EPUB were reported as the same kind of file.");
Assert(EditionMatch.SameFileKind(editionBase, editionConverted),
    "Two audio files of different formats were not reported as the same kind of file.");
Assert(EditionMatch.SameFileKind(kingSorrowEpub, kingSorrowEpub with { Sha256 = new string('d', 64) }),
    "Two EPUB files were not reported as the same kind of file.");

var aliasFolder = Path.Combine(Path.GetTempPath(), $"audiochoice-aliases-{Guid.NewGuid()}");
try
{
    var aliasPath = Path.Combine(aliasFolder, "edition-aliases.json");
    var aliasStore = new FileEditionAliasStore(aliasPath);
    aliasStore.Link(editionBase, editionConverted);
    Assert(aliasStore.Aliases(editionBase).Any(value => value.Sha256 == editionConverted.Sha256),
        "An edition alias was not recorded.");
    Assert(aliasStore.Aliases(editionConverted).Any(value => value.Sha256 == editionBase.Sha256),
        "Edition aliases were not linked in both directions.");
    aliasStore.Link(editionBase, editionConverted);
    Assert(aliasStore.Aliases(editionBase).Count == 1, "Linking the same pair twice duplicated it.");
    Assert(new FileEditionAliasStore(aliasPath).Aliases(editionBase).Count == 1,
        "Edition aliases did not survive a reload.");

    // The transcript exists, but under the fingerprint of the file that was
    // uploaded rather than the one the library row carries.
    var timedTranscript = new PrivateTranscript(
        "1.0", "en", "test-model", DateTimeOffset.UtcNow,
        [new TranscriptSegment(0, 4, "A line of narration.")], true);
    var keyedTranscripts = new KeyedTranscriptStore();
    await keyedTranscripts.Save(editionConverted, timedTranscript, CancellationToken.None);

    // ListFingerprints reports uploads and jobs rather than saved results, so the
    // scanned file has to be registered the way a real import registers it.
    var resolverCatalog = new InMemoryScanCatalog();
    resolverCatalog.CreateUpload(
        Guid.NewGuid(),
        new CloudUploadAuthorizationRequest(
            editionConverted, "king-sorrow.m4a", "audio/mp4", editionConverted.FileSize),
        DateTimeOffset.UtcNow.AddHours(1),
        "upload-token");
    var resolverAliases = new FileEditionAliasStore(Path.Combine(aliasFolder, "resolver-aliases.json"));
    var resolverSignatures = new FileEditionSignatureStore(
        Path.Combine(aliasFolder, "resolver-signatures.json"));
    var resolver = new EditionResolver(
        keyedTranscripts, resolverCatalog, resolverAliases, resolverSignatures,
        NullLogger<EditionResolver>.Instance);

    Assert(await resolver.LoadTranscript(editionConverted, CancellationToken.None) is not null,
        "The resolver failed on an exact fingerprint match.");
    Assert(await resolver.LoadTranscript(editionBase, CancellationToken.None) is not null,
        "The resolver did not recover a transcript stored under the source file's fingerprint.");
    Assert(resolverAliases.Aliases(editionBase).Any(value => value.Sha256 == editionConverted.Sha256),
        "The resolver did not remember the link it discovered.");

    // Proving it is the remembered link doing the work on the second call, not a
    // repeat of the metadata scan.
    var aliasOnlyResolver = new EditionResolver(
        keyedTranscripts, new InMemoryScanCatalog(), resolverAliases, resolverSignatures,
        NullLogger<EditionResolver>.Instance);
    Assert(await aliasOnlyResolver.LoadTranscript(editionBase, CancellationToken.None) is not null,
        "A recorded alias did not resolve without the catalog.");

    var unrelated = editionBase with
    {
        Sha256 = new string('c', 64), WorkTitle = "Heart-Shaped Box", Duration = 14_400,
    };
    Assert(await resolver.LoadTranscript(unrelated, CancellationToken.None) is null,
        "The resolver returned another recording's transcript.");

    // A transcript with no segments carries no timing and is not an answer.
    var emptyTranscripts = new KeyedTranscriptStore();
    await emptyTranscripts.Save(
        editionConverted,
        new PrivateTranscript("1.0", "en", "test-model", DateTimeOffset.UtcNow, [], true),
        CancellationToken.None);
    var emptyResolver = new EditionResolver(
        emptyTranscripts, resolverCatalog,
        new FileEditionAliasStore(Path.Combine(aliasFolder, "empty-aliases.json")),
        new FileEditionSignatureStore(Path.Combine(aliasFolder, "empty-signatures.json")),
        NullLogger<EditionResolver>.Instance);
    Assert(await emptyResolver.LoadTranscript(editionBase, CancellationToken.None) is null,
        "A transcript with no segments was treated as usable timing data.");

    // Correcting a guessed title. A file with no tags leaves AudioChoice guessing from
    // the filename, so this has to be fixable, and it must stay scoped to one listener.
    var detailsLibrary = new FileUserLibraryStore(Path.Combine(aliasFolder, "details-library.json"));
    var detailsOwner = Guid.NewGuid();
    var detailsIntruder = Guid.NewGuid();
    var detailBook = detailsLibrary.Upsert(detailsOwner, new LibraryBookUpsertRequest(
        editionBase, "fourth wingggg", null, null, null));
    var corrected = detailsLibrary.UpdateDetails(
        detailsOwner,
        detailBook.ID,
        new LibraryBookDetailsRequest("Fourth Wing", "Rebecca Yarros", "Rebecca Soler"));
    Assert(corrected?.Title == "Fourth Wing", "A corrected title was not saved.");
    Assert(corrected?.Author == "Rebecca Yarros", "A corrected author was not saved.");
    Assert(corrected?.Narrator == "Rebecca Soler", "A corrected narrator was not saved.");
    Assert(detailsLibrary.UpdateDetails(
            detailsIntruder, detailBook.ID, new LibraryBookDetailsRequest("Hijacked")) is null,
        "Another user corrected someone else's book details.");
    Assert(detailsLibrary.List(detailsOwner).Single().Title == "Fourth Wing",
        "A corrected title did not survive being read back.");
    // Identity must keep coming from the file, never from typed-in text.
    Assert(detailsLibrary.List(detailsOwner).Single().Fingerprint.WorkTitle == editionBase.WorkTitle,
        "Correcting the display title altered the edition fingerprint used for matching.");

    // Identity evidence the byte hash cannot express. A retail identifier settles the
    // question outright; a narrator or chapter structure can rule a match out.
    var audibleSignature = new EditionSignature("B0CTJ1PDKM", "Zachary Quinto");
    var sameProduct = new EditionSignature("B0CTJ1PDKM", null);
    var otherProduct = new EditionSignature("B0XXXXXXXX", "Zachary Quinto");
    Assert(EditionMatch.SameRecording(editionBase, editionConverted, audibleSignature, sameProduct),
        "A shared retail product identifier did not settle a match.");
    Assert(!EditionMatch.SameRecording(editionBase, editionConverted, audibleSignature, otherProduct),
        "Different retail product identifiers were not treated as different editions.");
    Assert(EditionMatch.SameRecording(
            editionBase with { WorkTitle = "Something Else", Author = "Someone Else" },
            editionConverted,
            audibleSignature,
            sameProduct),
        "A retail identifier should outrank a disagreeing title and author.");
// Signatures are client-reported, so an identifier must never be able to waive the
// one claim a tagger cannot forge. Otherwise a borrowed ASIN would redirect filter
// results between unrelated recordings.
Assert(!EditionMatch.SameRecording(
        editionBase with { Duration = 100 },
        editionConverted,
        audibleSignature,
        sameProduct),
    "A reported product identifier overrode a contradicting runtime.");
Assert(!EditionMatch.SameRecording(
        editionBase with { Duration = null },
        editionConverted,
        audibleSignature,
        sameProduct),
    "A reported product identifier stood in for missing runtime evidence.");
    Assert(!EditionMatch.SameRecording(
            editionBase, editionConverted,
            new EditionSignature(null, "Zachary Quinto"),
            new EditionSignature(null, "Someone Entirely Different")),
        "Two different readings of the same book were treated as interchangeable.");
    Assert(EditionMatch.SameRecording(
            editionBase, editionConverted,
            new EditionSignature(null, "Zachary Quinto"),
            new EditionSignature(null, "Zachary Quinto and a Full Cast")),
        "A longer narrator credit was treated as a contradiction.");
    Assert(!EditionMatch.SameRecording(
            editionBase, editionConverted,
            new EditionSignature(null, null, [0, 1200, 2400]),
            new EditionSignature(null, null, [0, 1200, 2400, 3600])),
        "A different chapter structure was accepted as the same edition.");
    Assert(EditionMatch.SameRecording(
            editionBase, editionConverted,
            new EditionSignature(null, null, [0, 1200, 2400]),
            new EditionSignature(null, null, [0, 1201, 2399])),
        "Whole-second chapter rounding defeated the match.");
    Assert(EditionMatch.SameRecording(
            editionBase, editionConverted,
            new EditionSignature(null, null, [0, 1200, 2400]),
            new EditionSignature(null, null, null)),
        "Missing chapter marks were treated as a contradiction rather than silence.");

    var signatureStore = new FileEditionSignatureStore(
        Path.Combine(aliasFolder, "signatures.json"));
    signatureStore.Record(editionBase, new EditionSignature("B0CTJ1PDKM", null));
    signatureStore.Record(editionBase, new EditionSignature(null, "Zachary Quinto"));
    Assert(signatureStore.Find(editionBase)?.ProductIdentifier == "B0CTJ1PDKM",
        "A later report without an identifier erased the one already held.");
    Assert(signatureStore.Find(editionBase)?.Narrator == "Zachary Quinto",
        "Signature fields were not merged.");
    Assert(new FileEditionSignatureStore(Path.Combine(aliasFolder, "signatures.json"))
            .Find(editionBase)?.ProductIdentifier == "B0CTJ1PDKM",
        "Edition signatures did not survive a reload.");

    // Filters are held to a stricter standard than timings: a wrong filter result
    // could play content a listener asked never to hear.
    var filterCatalog = new InMemoryScanCatalog();
    filterCatalog.CreateUpload(
        Guid.NewGuid(),
        new CloudUploadAuthorizationRequest(
            editionConverted, "king-sorrow.m4a", "audio/mp4", editionConverted.FileSize),
        DateTimeOffset.UtcNow.AddHours(1),
        "filter-token");
    filterCatalog.SaveResult(editionConverted, result);
    var metadataOnlySignatures = new FileEditionSignatureStore(
        Path.Combine(aliasFolder, "filter-metadata-signatures.json"));
    var metadataOnlyFilters = new EditionResolver(
        keyedTranscripts, filterCatalog,
        new FileEditionAliasStore(Path.Combine(aliasFolder, "filter-metadata-aliases.json")),
        metadataOnlySignatures, NullLogger<EditionResolver>.Instance);
    Assert(metadataOnlyFilters.FindResult(editionConverted) is not null,
        "An exact fingerprint did not return its own filter results.");
    Assert(metadataOnlyFilters.FindResult(editionBase) is null,
        "Filter results were reused on metadata similarity alone.");

    var provenSignatures = new FileEditionSignatureStore(
        Path.Combine(aliasFolder, "filter-proven-signatures.json"));
    provenSignatures.Record(editionBase, new EditionSignature("B0CTJ1PDKM", null));
    provenSignatures.Record(editionConverted, new EditionSignature("B0CTJ1PDKM", null));
    var provenFilters = new EditionResolver(
        keyedTranscripts, filterCatalog,
        new FileEditionAliasStore(Path.Combine(aliasFolder, "filter-proven-aliases.json")),
        provenSignatures, NullLogger<EditionResolver>.Instance);
    Assert(provenFilters.FindResult(editionBase) is not null,
        "A matching retail product identifier did not allow filter results to be reused.");

    var clientLinkedAliases = new FileEditionAliasStore(
        Path.Combine(aliasFolder, "filter-linked-aliases.json"));
    clientLinkedAliases.Link(editionBase, editionConverted);
    var clientLinkedFilters = new EditionResolver(
        keyedTranscripts, filterCatalog, clientLinkedAliases, metadataOnlySignatures,
        NullLogger<EditionResolver>.Instance);
    Assert(clientLinkedFilters.FindResult(editionBase) is not null,
        "A link the client reported outright did not allow filter results to be reused.");
}
finally
{
    if (Directory.Exists(aliasFolder)) Directory.Delete(aliasFolder, true);
}

// Apple identity tokens. Every claim in one is attacker-supplied text until the
// signature is verified, so a hand-assembled token must never be accepted.
using var appleKey = System.Security.Cryptography.RSA.Create(2048);
var appleParameters = appleKey.ExportParameters(false);
var appleKeySet = $$"""
{"keys":[{"kty":"RSA","kid":"test-key","use":"sig","alg":"RS256",
"n":"{{Base64Url(appleParameters.Modulus!)}}","e":"{{Base64Url(appleParameters.Exponent!)}}"}]}
""";
var appleKeys = AppleIdentityToken.ParseJsonWebKeySet(appleKeySet);
Assert(appleKeys.ContainsKey("test-key"), "Apple JWKS parsing did not yield the signing key.");

var appleHeader = Base64Url(Encoding.UTF8.GetBytes("""{"alg":"RS256","kid":"test-key"}"""));
var applePayload = Base64Url(Encoding.UTF8.GetBytes(
    $$"""{"iss":"https://appleid.apple.com","aud":"com.audiochoice.mobile","sub":"001","exp":{{DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds()}}}"""));
var appleSignature = Base64Url(appleKey.SignData(
    Encoding.ASCII.GetBytes($"{appleHeader}.{applePayload}"),
    System.Security.Cryptography.HashAlgorithmName.SHA256,
    System.Security.Cryptography.RSASignaturePadding.Pkcs1));

Assert(AppleIdentityToken.SignatureIsValid($"{appleHeader}.{applePayload}.{appleSignature}", appleKeys),
    "A correctly signed Apple token was rejected.");

// The forgery this guards against: valid-looking claims, no real signature.
Assert(!AppleIdentityToken.SignatureIsValid($"{appleHeader}.{applePayload}.", appleKeys),
    "An Apple token with an empty signature was accepted.");
Assert(!AppleIdentityToken.SignatureIsValid($"{appleHeader}.{applePayload}.{Base64Url(Encoding.UTF8.GetBytes("not-a-signature"))}", appleKeys),
    "An Apple token with a junk signature was accepted.");

// Claims cannot be edited after signing.
var tamperedPayload = Base64Url(Encoding.UTF8.GetBytes(
    $$"""{"iss":"https://appleid.apple.com","aud":"com.audiochoice.mobile","sub":"victim","exp":{{DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds()}}}"""));
Assert(!AppleIdentityToken.SignatureIsValid($"{appleHeader}.{tamperedPayload}.{appleSignature}", appleKeys),
    "An Apple token whose subject was swapped after signing was accepted.");

// "alg": "none" must not bypass verification.
var unsignedHeader = Base64Url(Encoding.UTF8.GetBytes("""{"alg":"none","kid":"test-key"}"""));
Assert(!AppleIdentityToken.SignatureIsValid($"{unsignedHeader}.{applePayload}.", appleKeys),
    "An unsigned Apple token was accepted.");

// An unknown key id fails closed rather than skipping the check.
var foreignHeader = Base64Url(Encoding.UTF8.GetBytes("""{"alg":"RS256","kid":"some-other-key"}"""));
Assert(!AppleIdentityToken.SignatureIsValid($"{foreignHeader}.{applePayload}.{appleSignature}", appleKeys),
    "An Apple token naming an unknown key was accepted.");

Assert(!AppleIdentityToken.SignatureIsValid("not.a.jwt", appleKeys), "Malformed input was accepted.");
Assert(!AppleIdentityToken.SignatureIsValid(null, appleKeys), "A null token was accepted.");
Assert(!AppleIdentityToken.SignatureIsValid($"{appleHeader}.{applePayload}.{appleSignature}", new Dictionary<string, System.Security.Cryptography.RSA>()),
    "A token was accepted when no signing keys were available.");

Assert(AppleIdentityToken.ParseJsonWebKeySet("}{not json").Count == 0,
    "Malformed JWKS did not degrade to an empty key set.");

// The taxonomy has to say the same thing everywhere. It is declared in the contracts file,
// implemented in C#, and mirrored in each mobile client's own table; the declared file had
// drifted to five labels while the implementation carried twenty-eight and responses
// advertised version 2.0. These assertions make that kind of drift fail here instead of
// showing up as a filter control that does nothing.
var taxonomyPath = Path.Combine(
    AppContext.BaseDirectory, "..", "..", "..", "..", "..",
    "contracts", "content-taxonomy.v2.json");
Assert(File.Exists(taxonomyPath), $"The taxonomy contract file was not found at {taxonomyPath}.");
using var taxonomyDocument = JsonDocument.Parse(File.ReadAllText(taxonomyPath));
var declaredGroups = taxonomyDocument.RootElement.GetProperty("categories").EnumerateArray()
    .SelectMany(category => category.GetProperty("groups").EnumerateArray()
        .Select(group => new
        {
            Label = group.GetProperty("label").GetString()!,
            Enforced = group.GetProperty("enforced").GetBoolean(),
            CategoryID = category.GetProperty("categoryID").GetString()!,
            Digit = category.GetProperty("digit").GetInt32(),
            Index = group.GetProperty("index").GetInt32()
        }))
    .ToArray();

foreach (var declared in declaredGroups)
{
    Assert(ContentTaxonomy.Mappings.TryGetValue(declared.Label, out var mapping),
        $"The taxonomy contract declares {declared.Label} but ContentTaxonomy does not.");
    Assert(mapping!.CategoryID == Guid.Parse(declared.CategoryID),
        $"{declared.Label} has a different category identifier in code than in the contract.");
    // The identifiers are derived, so a mismatch here means the derivation changed.
    Assert(mapping.GroupID == Guid.Parse(
            $"{declared.Digit}1000000-0000-0000-0000-{declared.Index:D12}"),
        $"{declared.Label} does not have the derived group identifier.");
    Assert(mapping.EventID == Guid.Parse(
            $"{declared.Digit}1100000-0000-0000-0000-{declared.Index:D12}"),
        $"{declared.Label} does not have the derived event identifier.");
}

var declaredLabels = declaredGroups.Select(item => item.Label).ToHashSet(StringComparer.Ordinal);
var legacyDeclared = taxonomyDocument.RootElement.GetProperty("legacyLabels").EnumerateArray()
    .Select(item => item.GetProperty("label").GetString()!).ToHashSet(StringComparer.Ordinal);
foreach (var label in ContentTaxonomy.Mappings.Keys)
{
    Assert(declaredLabels.Contains(label) || legacyDeclared.Contains(label),
        $"ContentTaxonomy has {label} but the taxonomy contract never declares it.");
}

// What the model is allowed to return must be exactly what the contract marks enforced.
var enforcedDeclared = declaredGroups.Where(item => item.Enforced)
    .Select(item => item.Label).ToHashSet(StringComparer.Ordinal);
Assert(ContentTaxonomy.EnforcedLabels.ToHashSet(StringComparer.Ordinal)
        .SetEquals(enforcedDeclared),
    "The labels the analysis model may emit do not match the enforced labels in the contract.");
Assert(ContentTaxonomy.EnforcedLabels.Distinct(StringComparer.Ordinal).Count() ==
        ContentTaxonomy.EnforcedLabels.Count,
    "The enforced label list contains a duplicate.");
Assert(ContentTaxonomy.EnforcedLabels.All(ContentTaxonomy.Mappings.ContainsKey),
    "An enforced label has no taxonomy mapping, so its detections would be discarded.");

// The three broad violence labels must stay out of reach of the model.
foreach (var excluded in new[] { "violence_mild", "violence_intense", "violence_death" })
{
    Assert(!ContentTaxonomy.EnforcedLabels.Contains(excluded, StringComparer.Ordinal),
        $"{excluded} is emittable again, which reopens the over-filtering the narrow " +
        "violence policy exists to prevent.");
    Assert(ContentTaxonomy.Mappings.ContainsKey(excluded),
        $"{excluded} lost its mapping, so older scans containing it would stop resolving.");
}

// The prompt lists the labels Luna itself may emit. It is generated from the same source as
// the response schema, and this is what proves the generation still covers everything.
// ModelEmittableLabels used to be narrower than EnforcedLabels (profanity was enforced for
// the app's switches but excluded from what Luna could propose, since it was matched
// deterministically instead) -- now that profanity itself is out of scope entirely (see
// ContentTaxonomy.EnforcedLabels remarks), the two lists are identical.
Assert(
    ContentTaxonomy.ModelEmittableLabels.SequenceEqual(ContentTaxonomy.EnforcedLabels) &&
        !ContentTaxonomy.ModelEmittableLabels.Any(label => label.StartsWith("profanity_")),
    "ModelEmittableLabels no longer matches EnforcedLabels exactly, or contains a profanity " +
    "label, which must never be model-emittable.");
foreach (var label in ContentTaxonomy.ModelEmittableLabels)
{
    Assert(OpenAIContentAnalysisProvider.AllowedLabelList.Contains(label, StringComparison.Ordinal),
        $"The analysis prompt does not mention the allowed label {label}.");
}
Assert(!OpenAIContentAnalysisProvider.AllowedLabelList.Contains("violence_mild", StringComparison.Ordinal),
    "The analysis prompt offers the model a label the policy excludes.");

// This deployment is permanently narrowed to sexual content only (see
// ContentTaxonomy.EnforcedLabels remarks): every non-sexual label -- not just the three
// broad violence ones above -- must be absent from both the prompt and EnforcedLabels, and
// still present in Mappings so an old scan's events keep resolving.
foreach (var outOfScope in new[]
{
    "profanity_mild", "profanity_strong", "profanity_sexual", "profanity_slur",
    "violence_graphic", "violence_torture", "violence_children", "violence_animals",
    "substance_alcohol_use", "substance_intoxication", "substance_drug_reference",
    "substance_drug_use", "substance_abuse_overdose",
    "blasphemy_religious_profanity", "blasphemy_statement",
    "self_harm_reference", "self_harm_suicidal_thoughts",
    "self_harm_suicide_attempt", "self_harm_depiction"
})
{
    Assert(
        !OpenAIContentAnalysisProvider.AllowedLabelList.Contains(outOfScope, StringComparison.Ordinal),
        $"The analysis prompt still offers Luna the out-of-scope label {outOfScope}.");
    Assert(
        !ContentTaxonomy.EnforcedLabels.Contains(outOfScope, StringComparer.Ordinal),
        $"{outOfScope} is still in EnforcedLabels, which keeps its switch in the app even " +
        "though this deployment never scans for it.");
    Assert(
        ContentTaxonomy.LegacyLabels.Contains(outOfScope, StringComparer.Ordinal),
        $"{outOfScope} is not in LegacyLabels, so a scan made before this change may fail " +
        "to resolve it.");
    Assert(
        ContentTaxonomy.Mappings.ContainsKey(outOfScope),
        $"{outOfScope} lost its taxonomy mapping entirely, so an old scan's events under " +
        "it would be discarded rather than resolved.");
}

// sexual_violence (rape / sexual assault) must never be swept up by the above: it is a
// sexual-content label, not a violence label, and the owner was explicit that it stays.
Assert(
    ContentTaxonomy.EnforcedLabels.Contains("sexual_violence", StringComparer.Ordinal) &&
        OpenAIContentAnalysisProvider.AllowedLabelList.Contains("sexual_violence", StringComparison.Ordinal),
    "sexual_violence was removed from the enforced/emittable set -- it must stay, since it " +
    "is sexual content (rape / sexual assault), not the separate violence category.");

// Listener reports that filtering was wrong. The only route by which a missed passage
// becomes something anyone can act on, so what it accepts and refuses matters.
var reportFolder = Path.Combine(Path.GetTempPath(), $"audiochoice-reports-{Guid.NewGuid()}");
Directory.CreateDirectory(reportFolder);
var reportPath = Path.Combine(reportFolder, "filter-reports.json");
var reportStore = new FileFilterReportStore(reportPath);
var reporter = Guid.NewGuid();
var reported = reportStore.Record(reporter, new FilterReportRequest(
    editionBase, FilterReportKind.MissedContent, 1234.5));
Assert(reported is not null, "A well-formed missed-content report was refused.");
Assert(reported!.WindowSeconds == FilterReports.DefaultWindowSeconds,
    "A report without a window did not fall back to the default look-back.");
Assert(reported.Kind == FilterReportKind.MissedContent, "A report changed kind on the way in.");

// A report carries a timestamp and nothing about what was heard, which is what lets
// filtering be corrected without a listener's audio ever leaving their device.
Assert(reported.GetType().GetProperties().All(property =>
        property.Name is not ("Transcript" or "Text" or "Audio" or "Words" or "Note")),
    "A filter report gained a field that could carry the content it reports.");

Assert(reportStore.Record(reporter, new FilterReportRequest(
        editionBase, FilterReportKind.MissedContent, -5)) is null,
    "A report at a negative position was accepted.");
Assert(reportStore.Record(reporter, new FilterReportRequest(
        editionBase, FilterReportKind.MissedContent, double.NaN)) is null,
    "A report at a non-finite position was accepted.");
Assert(reportStore.Record(Guid.Empty, new FilterReportRequest(
        editionBase, FilterReportKind.MissedContent, 10)) is null,
    "A report with no account was accepted.");
Assert(reportStore.Record(reporter, new FilterReportRequest(
        editionBase, FilterReportKind.MissedContent, 10, WindowSeconds: 10_000))!
        .WindowSeconds == FilterReports.MaximumWindowSeconds,
    "An unbounded look-back window was not clamped.");

// Over-filtering is the complaint that needs an event to be actionable: without one there
// is no way to tell which control was wrong.
var overFiltered = reportStore.Record(reporter, new FilterReportRequest(
    editionBase, FilterReportKind.WronglyFiltered, 99, ScanEventID: Guid.NewGuid(),
    ScannerVersion: "test-1"));
Assert(overFiltered?.ScanEventID is not null, "A wrongly-filtered report lost its event.");
Assert(overFiltered?.ScannerVersion == "test-1",
    "A report lost the scanner version that produced the result.");
Assert(reportStore.List().Count >= 3, "Reports were not listed back.");
Assert(reportStore.List(limit: 1).Count == 1, "A report listing ignored its limit.");
Assert(reportStore.List(fingerprint: editionBase).Count >= 3,
    "Filtering reports by edition returned nothing.");
Assert(new FileFilterReportStore(reportPath).List().Count >= 3,
    "Reports did not survive being read back from disk.");

// Explore de-duplication. Merging too little leaves the duplicate rows; merging too much
// hides a different recording behind another's entry, applying a scan that does not
// describe it.
Assert(ExploreCatalog.Deduplicate([
        Catalogued("a", "Fourth Wing", "Rebecca Yarros", cover: "/cover"),
        Catalogued("b", "Fourth Wing (Unabridged)", "Rebecca Yarros"),
        Catalogued("c", "Fourth Wing")
    ]).Count == 1,
    "Three spellings of one recording were not merged.");
Assert(ExploreCatalog.Deduplicate([
        Catalogued("a", "Fourth Wing", "Rebecca Yarros", eventCount: 900),
        Catalogued("b", "Fourth Wing", "Rebecca Yarros", eventCount: 2, cover: "/cover")
    ]).Single().CatalogID == "b",
    "A cover did not outrank a richer scan when choosing which entry survives.");
Assert(ExploreCatalog.Deduplicate([
        Catalogued("a", "Fourth Wing", "Rebecca Yarros", editionType: "GraphicAudio"),
        Catalogued("b", "Fourth Wing", "Rebecca Yarros")
    ]).Count == 2,
    "Two different editions were collapsed into one.");
Assert(ExploreCatalog.Deduplicate([
        Catalogued("a", "Fourth Wing 1 of 2", "Rebecca Yarros"),
        Catalogued("b", "Fourth Wing 2 of 2", "Rebecca Yarros")
    ]).Count == 2,
    "Two parts of one release were collapsed into one.");
Assert(ExploreCatalog.Deduplicate([
        Catalogued("a", "Fourth Wing", "Rebecca Yarros"),
        Catalogued("b", "Fourth Wing", "Someone Else")
    ]).Count == 2,
    "Two different authors sharing a title were merged.");
Assert(ExploreCatalog.Deduplicate([
        Catalogued("1", "Alpha", "A"), Catalogued("2", "Beta", "B")
    ]).Select(value => value.CatalogID).SequenceEqual(["1", "2"]),
    "De-duplication reordered a catalogue that had no duplicates.");

// The Explore synopsis. This is shown to listeners under "About this audiobook", so the
// property that matters is that it is either the story or nothing at all: it used to be a
// generated line about AudioChoice's own features, which does not describe the book.
var synopsis = "Twenty-year-old Violet Sorrengail was supposed to enter the Scribe " +
    "Quadrant, living a quiet life among books and history.";
var describedFingerprint = new BookFingerprint(
    3, new string('d', 64), 900_000, 3600, "m4b", "The Deal", "Elle Kennedy",
    null, null, null, null, null);
var describedResult = new ScanResult([], DateTimeOffset.UnixEpoch, "v1");
Assert(
    ExploreCatalog.Create(describedFingerprint, describedResult).Description is null,
    "A book with no stored synopsis was still given a description.");
Assert(
    ExploreCatalog.Create(describedFingerprint, describedResult, false, synopsis).Description
        == synopsis,
    "The stored synopsis was not used as the Explore description.");
Assert(
    ExploreCatalog.Create(describedFingerprint, describedResult, false, "Fantasy").Description
        is null,
    "A value too short to be a synopsis was presented as one.");
Assert(
    ExploreCatalog.Create(describedFingerprint, describedResult, false,
        new string('x', 5000)).Description!.Length == 4000,
    "An oversized synopsis was not clamped to the stored column width.");

// Round-trip through the catalogue, which is what the library upsert drives.
var descriptionCatalog = new InMemoryScanCatalog(Path.Combine(Path.GetTempPath(),
    $"audiochoice-descriptions-{Guid.NewGuid():N}"));
Assert(descriptionCatalog.SaveEditionDescription(describedFingerprint, synopsis),
    "A valid synopsis was refused.");
Assert(!descriptionCatalog.SaveEditionDescription(describedFingerprint, "Fantasy"),
    "A value too short to be a synopsis was accepted.");
// Any owner of the recording can report one, so a later import carrying a worse tag must
// not replace a good synopsis that is already stored.
Assert(
    !descriptionCatalog.SaveEditionDescription(
        describedFingerprint, "A completely different and equally long replacement text."),
    "A second report overwrote a synopsis that was already stored.");

// What reaches the catalogue at all. Explore is a store front, so an entry has to name a
// book: every edition anyone scans is published by default, which put files that were never
// identified into the catalogue as "Imported audiobook".
static BookFingerprint Edition(string? title, string? author = "Elle Kennedy") =>
    new(3, new string('f', 64), 700_000, 3600, "m4b", title, author,
        null, null, null, null, null);
Assert(ExploreCatalog.IsPublishable(Edition("The Deal")),
    "An identified book was kept out of the catalogue.");
Assert(!ExploreCatalog.IsPublishable(Edition("Imported audiobook")),
    "A file that was never identified was published to the catalogue.");
Assert(!ExploreCatalog.IsPublishable(Edition("Untitled Audiobook")),
    "A placeholder title was published to the catalogue.");
Assert(!ExploreCatalog.IsPublishable(Edition("imported audiobook!")),
    "A placeholder title escaped by way of punctuation.");
Assert(!ExploreCatalog.IsPublishable(Edition(null)),
    "An edition with no title was published to the catalogue.");
Assert(!ExploreCatalog.IsPublishable(Edition("   ")),
    "A blank title was published to the catalogue.");
Assert(!ExploreCatalog.IsPublishable(Edition("track 1")),
    "A track placeholder was published to the catalogue.");
Assert(!ExploreCatalog.IsPublishable(Edition("12345")),
    "A numeric filename was published as a title.");
// An author is the cheapest evidence the title came from the file's tags rather than a
// filename, and an entry without one cannot be presented as a catalogue row anyway.
Assert(!ExploreCatalog.IsPublishable(Edition("The Deal", null)),
    "A book with no author was published to the catalogue.");

// One row per recording. Titles cannot deliver that alone, because the same edition arrives
// spelled differently depending on who tagged the file.
Assert(ExploreCatalog.Deduplicate([
        Catalogued("a", "The Deal", "Elle Kennedy", identifier: "B00SWZQZ4E"),
        Catalogued("b", "The Deal: Off-Campus Book 1", "Elle Kennedy", identifier: "B00SWZQZ4E")
    ]).Count == 1,
    "Two spellings of one recording did not merge on a shared product identifier.");
Assert(ExploreCatalog.Deduplicate([
        Catalogued("a", "The Deal", "Elle Kennedy", identifier: "B00SWZQZ4E"),
        Catalogued("b", "The Mistake", "Elle Kennedy", identifier: "B0112BOSKQ")
    ]).Count == 2,
    "Two books with different product identifiers were merged.");
Assert(ExploreCatalog.Deduplicate([
        Catalogued("a", "The Deal", "Elle Kennedy", duration: 39_600),
        Catalogued("b", "the deal 3112r", "Elle Kennedy", duration: 39_601)
    ]).Count == 1,
    "One recording under two titles did not merge on author and runtime.");
Assert(ExploreCatalog.Deduplicate([
        Catalogued("a", "Some Book", "Elle Kennedy", duration: 39_600),
        Catalogued("b", "A Different Book", "Rebecca Yarros", duration: 39_600)
    ]).Count == 2,
    "Two books sharing a runtime were merged despite different authors.");
Assert(ExploreCatalog.Deduplicate([
        Catalogued("a", "Some Book", null, duration: 39_600),
        Catalogued("b", "A Different Book", null, duration: 39_600)
    ]).Count == 2,
    "Two books sharing a runtime were merged with no author to corroborate it.");
// A different narrator reads at a different pace, so a runtime that disagrees means the scan
// describes different audio and must not be served for this entry.
Assert(ExploreCatalog.Deduplicate([
        Catalogued("a", "The Deal", "Elle Kennedy", duration: 39_600),
        Catalogued("b", "The Deal", "Elle Kennedy", duration: 28_800)
    ]).Count == 2,
    "Two different readings of one title were merged.");

// Looked-up synopses. Open Library's description field is free text, and a good share of it
// is not a synopsis, so what comes back has to be judged before it is shown under a heading
// reading "About this audiobook".
var realSynopsis = "Darrow is a Red, a member of the lowest caste in the color-coded society "
    + "of the future. Like his fellow Reds, he works all day, believing that he and his people "
    + "are making the surface of Mars livable for future generations.";
Assert(OpenLibrarySynopsisProvider.ReadableSynopsis(realSynopsis) == realSynopsis,
    "A genuine synopsis was rejected.");
// This is verbatim what Open Library returns for Red Rising: dialogue from chapter one.
var bookExcerpt = "\"I live for the dream that my children will be born free,\" she says. "
    + "\"That they will be what they like. That they will own the land their father gave them.\" "
    + "\"I live for you,\" I say sadly.";
Assert(OpenLibrarySynopsisProvider.ReadableSynopsis(bookExcerpt) is null,
    "A passage quoted from the book was accepted as a synopsis.");
// Publishers' own copy often leads with a pull-quote. Rejecting anything that opens on a
// quotation mark threw away the real synopsis for Iron Flame, so the test is a speech tag
// rather than a leading quote.
var pullQuoteBlurb = "\u201CThe first year is when some of us lose our lives. The second year "
    + "is when the rest of us lose our humanity.\u201D Everyone expected Violet Sorrengail to "
    + "die during her first year at Basgiath War College.";
Assert(OpenLibrarySynopsisProvider.ReadableSynopsis(pullQuoteBlurb) == pullQuoteBlurb,
    "A blurb opening with a pull-quote was rejected.");
// Markdown emphasis and hard breaks are common in these records and are noise once rendered.
Assert(
    OpenLibrarySynopsisProvider.ReadableSynopsis(
        "**The apocalypse will be televised!**\r\n\r\nA man, his ex-girlfriend's cat, and a "
        + "sadistic game show unlike anything in the universe await the last of humanity.")
        is { } cleaned && !cleaned.Contains('*') && !cleaned.Contains('\r'),
    "Markdown emphasis or hard breaks survived into a stored synopsis.");
Assert(OpenLibrarySynopsisProvider.ReadableSynopsis("Book 1 of the Red Rising series.") is null,
    "A one-line note was accepted as a synopsis.");
Assert(
    OpenLibrarySynopsisProvider.ReadableSynopsis(
        "This edition contains the complete text of the novel together with a new afterword "
        + "by the author and a reading group guide for book clubs.") is null,
    "A note about the edition was accepted as a description of the story.");
Assert(OpenLibrarySynopsisProvider.ReadableSynopsis(null) is null, "Null text was accepted.");
Assert(OpenLibrarySynopsisProvider.ReadableSynopsis("   ") is null, "Blank text was accepted.");
// Real English prose rather than filler, because the gate now also judges whether text is
// English and a run of one letter is not.
var overlongSynopsis = string.Concat(Enumerable.Repeat(realSynopsis + " ", 20));
Assert(overlongSynopsis.Length > 4000, "The oversized fixture was not actually oversized.");
Assert(
    OpenLibrarySynopsisProvider.ReadableSynopsis(overlongSynopsis)!.Length == 4000,
    "An oversized looked-up synopsis was not clamped to the column width.");

// A popular book's editions include translations, and each carries its description in its own
// language. Red Rising's first listed edition is Brazilian, so without this the catalogue got
// Portuguese prose for an English audiobook.
static System.Text.Json.JsonElement Record(string json) =>
    System.Text.Json.JsonDocument.Parse(json).RootElement;
Assert(
    OpenLibrarySynopsisProvider.IsEnglish(Record("""{"languages":[{"key":"/languages/eng"}]}""")),
    "An English edition was rejected.");
Assert(
    !OpenLibrarySynopsisProvider.IsEnglish(Record("""{"languages":[{"key":"/languages/por"}]}""")),
    "A Portuguese edition was accepted as a source of English prose.");
Assert(
    OpenLibrarySynopsisProvider.IsEnglish(
        Record("""{"languages":[{"key":"/languages/por"},{"key":"/languages/eng"}]}""")),
    "A bilingual edition including English was rejected.");
// Work records generally omit the field, and most records that omit it are English. Rejecting
// those would discard the majority of usable descriptions.
Assert(OpenLibrarySynopsisProvider.IsEnglish(Record("""{"title":"Red Rising"}""")),
    "A record that declares no language was rejected.");
Assert(OpenLibrarySynopsisProvider.IsEnglish(Record("""{"languages":[]}""")),
    "A record with an empty language list was rejected.");

// The declared language cannot be the only check. Both of these are real edition records that
// declare no language at all, so the field alone would have stored them against an English
// audiobook.
var frenchBlurb = "Bienvenue, chers crawlers. Bienvenue dans le donjon. Survivre est le seul "
    + "objectif, et le monde entier regarde le spectacle se derouler sans aucune pitie.";
var spanishBlurb = "La nueva novela del autor de El marciano, que se convertira en una "
    + "pelicula, con un protagonista que despierta sin recordar nada de su mision.";
Assert(!OpenLibrarySynopsisProvider.LooksEnglish(frenchBlurb),
    "French text was accepted as an English synopsis.");
Assert(!OpenLibrarySynopsisProvider.LooksEnglish(spanishBlurb),
    "Spanish text was accepted as an English synopsis.");
Assert(OpenLibrarySynopsisProvider.ReadableSynopsis(frenchBlurb) is null,
    "French text passed the synopsis gate.");
Assert(OpenLibrarySynopsisProvider.LooksEnglish(realSynopsis),
    "An English synopsis was judged not to be English.");
Assert(OpenLibrarySynopsisProvider.LooksEnglish(pullQuoteBlurb),
    "An English blurb opening with a pull-quote was judged not to be English.");
Assert(!OpenLibrarySynopsisProvider.LooksEnglish(""), "Empty text was judged English.");

// An ISBN names one edition outright, so it settles which book a file is without matching
// titles. Files report either an ISBN or an Audible ASIN in the same field, and only the ISBN
// is usable: checked against real records, Open Library indexes Amazon print identifiers and
// holds no Audible ASINs at all, so treating one as an ISBN would be a guaranteed miss.
Assert(OpenLibrarySynopsisProvider.AsISBN("9781408857885") == "9781408857885",
    "An ISBN-13 was not recognised.");
Assert(OpenLibrarySynopsisProvider.AsISBN("978-1-4088-5788-5") == "9781408857885",
    "A punctuated ISBN-13 was not recognised.");
Assert(OpenLibrarySynopsisProvider.AsISBN("140885788X") == "140885788X",
    "An ISBN-10 ending in a check character was not recognised.");
Assert(OpenLibrarySynopsisProvider.AsISBN("B0BW2CCVQ2") is null,
    "An Audible ASIN was treated as an ISBN.");
Assert(OpenLibrarySynopsisProvider.AsISBN("B01A8ZNWXS") is null,
    "An Amazon ASIN was treated as an ISBN.");
Assert(OpenLibrarySynopsisProvider.AsISBN(null) is null, "A missing identifier became an ISBN.");
Assert(OpenLibrarySynopsisProvider.AsISBN("12345") is null,
    "A short number was treated as an ISBN.");

// Automatic cover art enrichment. The content-type gate only accepts what the storage
// endpoints themselves accept, and jpg is folded into the canonical jpeg spelling.
Assert(ITunesCoverArtProvider.NormalizeContentType("image/jpeg") == "image/jpeg",
    "A JPEG content type was not recognised.");
Assert(ITunesCoverArtProvider.NormalizeContentType("image/jpg") == "image/jpeg",
    "The nonstandard 'image/jpg' spelling was not folded into 'image/jpeg'.");
Assert(ITunesCoverArtProvider.NormalizeContentType("IMAGE/PNG") == "image/png",
    "A differently-cased content type was not recognised.");
Assert(ITunesCoverArtProvider.NormalizeContentType("text/html") is null,
    "An HTML error page's content type was accepted as an image.");
Assert(ITunesCoverArtProvider.NormalizeContentType(null) is null,
    "A missing content type was accepted as an image.");

// Curating the catalogue. Hiding has to be reversible and has to leave the scan alone: the
// entry comes off the store front, but a listener who owns that file keeps its filter
// results, and putting it back must not need a database edit.
var curated = new InMemoryScanCatalog(Path.Combine(Path.GetTempPath(),
    $"audiochoice-curation-{Guid.NewGuid():N}"));
var curatedFingerprint = new BookFingerprint(
    3, new string('c', 64), 650_000, 39_600, "m4b", "The Deal", "Elle Kennedy",
    null, null, null, null, null);
var curatedCatalogID = new string('c', 24);
var curationOwner = Guid.NewGuid();
var curatedUpload = curated.CreateUpload(
    curationOwner,
    new CloudUploadAuthorizationRequest(curatedFingerprint, "the-deal.m4b", "audio/mp4", 650_000),
    DateTimeOffset.UtcNow.AddHours(1),
    "curation-token");
Assert(curated.MarkUploaded(curatedUpload.ID, "/private/curation.m4b"),
    "The curation fixture's upload was not recorded.");
var curatedJob = curated.CreateJob(curationOwner, curatedUpload.ID, curatedFingerprint);
Assert(curatedJob is not null, "The curation fixture's scan job was not created.");
Assert(curated.CompleteJob(curatedJob!.ID, new ScanResult([], DateTimeOffset.UnixEpoch, "v1")),
    "The curation fixture's scan did not complete.");
Assert(curated.ListExploreBooks().Any(book => book.CatalogID == curatedCatalogID),
    "A completed, identified scan did not reach the catalogue.");

// Setting a synopsis by hand. Files often carry no description tag, and without this such a
// book could never get one: the only other source is a client reporting the file's own tag.
var curatedSynopsis = "Hannah needs a tutor. Garrett needs to pass. Neither expects the deal "
    + "they strike to turn into something else entirely.";
Assert(
    curated.UpdateEditionMetadata(new AdminEditionMetadataRequest(
        curatedFingerprint, "The Deal", "Elle Kennedy", null, null, null, null, null, null,
        curatedSynopsis)),
    "An administrator could not set a synopsis.");
Assert(
    curated.ListExploreBooks()
        .Single(book => book.CatalogID == curatedCatalogID).Description == curatedSynopsis,
    "A synopsis set by an administrator was not served.");
// Correcting a title must not discard the synopsis, which is why the column is coalesced.
Assert(
    curated.UpdateEditionMetadata(new AdminEditionMetadataRequest(
        curatedFingerprint, "The Deal", "Elle Kennedy", "Off-Campus", 1, null, null, null, null)),
    "A metadata correction with no synopsis failed.");
Assert(
    curated.ListExploreBooks()
        .Single(book => book.CatalogID == curatedCatalogID).Description == curatedSynopsis,
    "Correcting an entry's metadata discarded its synopsis.");

Assert(curated.HideExploreBook(curatedCatalogID), "Hiding a catalogue entry failed.");
Assert(!curated.ListExploreBooks().Any(book => book.CatalogID == curatedCatalogID),
    "A hidden entry was still shown to listeners.");
// The whole point of hiding rather than deleting: the scan survives, so the listener who owns
// this file still gets their filters.
Assert(curated.FindResult(curatedFingerprint) is not null,
    "Hiding an entry destroyed the scan result.");
// An administrator has to be able to see a hidden entry, or it cannot be found to restore.
var hiddenEntry = curated.ListExploreCatalog()
    .SingleOrDefault(entry => entry.Book.CatalogID == curatedCatalogID);
Assert(hiddenEntry is not null, "A hidden entry was invisible to administrators too.");
Assert(!hiddenEntry!.IsPublished, "A hidden entry was reported as published.");
Assert(hiddenEntry.WithheldReason is not null, "A hidden entry gave no reason.");

Assert(curated.RestoreExploreBook(curatedCatalogID), "Restoring a hidden entry failed.");
Assert(curated.ListExploreBooks().Any(book => book.CatalogID == curatedCatalogID),
    "A restored entry did not come back to the catalogue.");
Assert(!curated.RestoreExploreBook(curatedCatalogID),
    "Restoring an entry that was never hidden reported success.");
Assert(!curated.RestoreExploreBook("nosuchcatalogid"),
    "Restoring an unknown catalog ID reported success.");

// Where the buy button goes. Every Explore entry points at Audible now, and the link has to
// be an exact listing whenever the file told us its product identifier, because sending a
// listener to a search result for a book they asked to buy is how they buy the wrong edition.
var audibleFingerprint = new BookFingerprint(
    3, new string('e', 64), 800_000, 3600, "m4b", "Fourth Wing", "Rebecca Yarros",
    null, null, null, null, null);
var audibleResult = new ScanResult([], DateTimeOffset.UnixEpoch, "v1");
var searchEntry = ExploreCatalog.Create(audibleFingerprint, audibleResult);
Assert(searchEntry.PurchaseProvider == "Audible",
    "Explore offered a provider other than Audible.");
Assert(searchEntry.PurchaseURL.Host.EndsWith("audible.com", StringComparison.Ordinal),
    "The purchase link did not point at Audible.");
Assert(!searchEntry.PurchaseVerified,
    "A search link was reported as a verified listing.");
Assert(searchEntry.PurchaseURL.AbsoluteUri.Contains("Fourth+Wing") ||
    searchEntry.PurchaseURL.AbsoluteUri.Contains("Fourth%20Wing"),
    "The Audible search did not carry the title.");

var asinEntry = ExploreCatalog.Create(
    audibleFingerprint, audibleResult, false, null, "B0BW2CCVQ2");
Assert(asinEntry.PurchaseURL.AbsoluteUri == "https://www.audible.com/pd/B0BW2CCVQ2",
    "An ASIN did not produce a direct Audible product link.");
Assert(asinEntry.PurchaseVerified,
    "A direct product link was not reported as verified.");

// An ISBN is not an ASIN. Putting one in an Audible product path resolves to nothing, so
// these have to fall back to a search rather than produce a dead link.
var isbnEntry = ExploreCatalog.Create(
    audibleFingerprint, audibleResult, false, null, "9781098765432");
Assert(isbnEntry.PurchaseURL.AbsoluteUri.Contains("/search?"),
    "An ISBN was used as though it were an Audible product identifier.");
Assert(!isbnEntry.PurchaseVerified, "An ISBN link was reported as a verified listing.");
Assert(!ExploreCatalog.IsAudibleProductIdentifier("B0BW2CCVQ"), "A nine-character identifier was accepted.");
Assert(!ExploreCatalog.IsAudibleProductIdentifier(null), "A missing identifier was accepted.");
Assert(ExploreCatalog.IsAudibleProductIdentifier("B0BW2CCVQ2"), "A valid ASIN was rejected.");


// A filter report's position unit defaults to seconds for an existing client that sends
// none at all, and that has to keep meaning seconds so an already-shipped client's request
// body stays byte-identical.
{
    var audiobookReport = new FilterReportRequest(
        fingerprint, FilterReportKind.MissedContent, 1_234.5, 20);
    Assert(
        audiobookReport.PositionUnit is null,
        "A filter report request now defaults to a position unit, which changes the shape " +
        "an already-shipped client has to send.");

    var storedAudiobook = FilterReports.Validate(Guid.NewGuid(), audiobookReport);
    Assert(
        storedAudiobook?.PositionUnit == FilterReportPositionUnits.Seconds,
        "A report with no unit was not stored as seconds, which is what it means.");

    // Permissive rather than rejecting: a report is a one-off observation from someone who
    // heard a mistake, and discarding it over an unrecognised unit would lose the only
    // record that it happened.
    Assert(
        FilterReports.Validate(Guid.NewGuid(), audiobookReport with { PositionUnit = "furlongs" })
            ?.PositionUnit == FilterReportPositionUnits.Seconds,
        "An unrecognised position unit was not normalised to seconds.");
}

// Reader alignment: word-level density and recovery past a mismatch within one segment.
{
    // "the quick brown fox jumps over the lazy dog" -- an EPUB carrying exactly this text.
    var epubText = "the quick brown fox jumps over the lazy dog";

    // A segment reporting real per-word timing for the whole phrase. Every matched word
    // must get its own range, not one range spanning the segment's start to its end.
    TranscriptWord Word(string text, double start, double end) => new(text, start, end);
    var wordTimed = new TranscriptSegment(
        0, 4.5, "the quick brown fox jumps over the lazy dog",
        [
            Word("the", 0.0, 0.3), Word("quick", 0.3, 0.8), Word("brown", 0.8, 1.2),
            Word("fox", 1.2, 1.5), Word("jumps", 1.5, 2.0), Word("over", 2.0, 2.3),
            Word("the", 2.3, 2.5), Word("lazy", 2.5, 2.9), Word("dog", 2.9, 3.3),
        ]);
    var wordLevelRanges = ReaderAlignment.Create([wordTimed], epubText);
    Assert(
        wordLevelRanges.Count == 9,
        $"Expected one range per matched word (9), got {wordLevelRanges.Count}. Word-level " +
        "density is the whole point: a range per whole matched run would collapse this to one.");
    Assert(
        wordLevelRanges.All(range => range.EndTime - range.StartTime <= 1.0),
        "A range spans more than a single word's own duration, so it did not use the " +
        "transcript's real per-word timing.");
    // The fox's own word timing (1.2 to 1.5), not the segment's timing (0 to 4.5).
    var foxRange = wordLevelRanges.Single(range => epubText[range.StartCharacter] == 'f');
    Assert(
        Math.Abs(foxRange.StartTime - 1.2) < 0.001 && Math.Abs(foxRange.EndTime - 1.5) < 0.001,
        $"'fox' should be timed 1.2-1.5 from its own word timing, got " +
        $"{foxRange.StartTime}-{foxRange.EndTime}.");

    // A segment with no per-word timing at all (an older transcript, or a provider that
    // never reports it) still produces a range per word, interpolated across the segment.
    var noWordTiming = new TranscriptSegment(10, 14, "the quick brown fox jumps over the lazy dog");
    var interpolatedRanges = ReaderAlignment.Create([noWordTiming], epubText);
    Assert(
        interpolatedRanges.Count == 9,
        $"Expected one interpolated range per word (9) with no word timing, got " +
        $"{interpolatedRanges.Count}.");
    Assert(
        interpolatedRanges.All(range => range.StartTime >= 10 && range.EndTime <= 14),
        "An interpolated range fell outside its segment's own time span.");

    // A single mismatched word part-way through a segment must not cost the reliable words
    // on the far side of it. The EPUB carries "brown" but the transcript misheard it as
    // "brawn"; "the", "quick", "fox", "jumps" and everything after must still be found.
    var withMismatch = new TranscriptSegment(
        0, 4.5, "the quick brawn fox jumps over the lazy dog",
        [
            Word("the", 0.0, 0.3), Word("quick", 0.3, 0.8), Word("brawn", 0.8, 1.2),
            Word("fox", 1.2, 1.5), Word("jumps", 1.5, 2.0), Word("over", 2.0, 2.3),
            Word("the", 2.3, 2.5), Word("lazy", 2.5, 2.9), Word("dog", 2.9, 3.3),
        ]);
    var recoveredRanges = ReaderAlignment.Create([withMismatch], epubText);
    Assert(
        recoveredRanges.Any(range => epubText[range.StartCharacter] == 'f'),
        "'fox' was not recovered after a mismatched word earlier in the same segment, so a " +
        "single transcription slip cost every reliable word after it.");
    Assert(
        recoveredRanges.Any(range => epubText.Substring(range.StartCharacter, 3) == "dog"),
        "'dog', the last word, was not recovered after an earlier mismatch in the same segment.");
    Assert(
        !recoveredRanges.Any(range => epubText[range.StartCharacter] == 'b'),
        "The mismatched word ('brown' in the EPUB, heard as 'brawn') produced a range anyway.");

    // Ranges stay in increasing order of both time and character, matching the monotonic
    // cursor a filter mask or a binary search over these ranges depends on.
    for (var index = 1; index < wordLevelRanges.Count; index += 1)
    {
        Assert(
            wordLevelRanges[index].StartCharacter >= wordLevelRanges[index - 1].StartCharacter &&
            wordLevelRanges[index].StartTime >= wordLevelRanges[index - 1].StartTime,
            "Reader alignment ranges are not monotonic in both time and character.");
    }
}

// Bedrock takes a tool's input schema, and hands back the tool's arguments, as the SDK's
// Document type rather than as JSON. The scanner's schema therefore survives a round trip
// through another representation, and this is where it could quietly change shape without
// failing: an enum flattened to a plain string, a bound dropped, an integer arriving as text.
// The model would then answer in a shape slightly off from what the taxonomy accepts, the
// unknown labels would be discarded, and the book would scan successfully having filtered
// less than it should. So the real taxonomy goes through it, not a toy schema.
var taxonomySchema = new System.Text.Json.Nodes.JsonObject
{
    ["type"] = "object",
    ["additionalProperties"] = false,
    ["required"] = new System.Text.Json.Nodes.JsonArray("events"),
    ["properties"] = new System.Text.Json.Nodes.JsonObject
    {
        ["events"] = new System.Text.Json.Nodes.JsonObject
        {
            ["type"] = "array",
            ["items"] = new System.Text.Json.Nodes.JsonObject
            {
                ["type"] = "object",
                ["properties"] = new System.Text.Json.Nodes.JsonObject
                {
                    ["label"] = new System.Text.Json.Nodes.JsonObject
                    {
                        ["type"] = "string",
                        ["enum"] = new System.Text.Json.Nodes.JsonArray(
                            ContentTaxonomy.EnforcedLabels
                                .Select(label => (System.Text.Json.Nodes.JsonNode)
                                    System.Text.Json.Nodes.JsonValue.Create(label)!)
                                .ToArray())
                    },
                    ["confidence"] = new System.Text.Json.Nodes.JsonObject
                    {
                        ["type"] = "number",
                        ["minimum"] = 0,
                        ["maximum"] = 1
                    },
                    ["startTime"] = new System.Text.Json.Nodes.JsonObject { ["type"] = "number" },
                    ["safeDescription"] = new System.Text.Json.Nodes.JsonObject
                    {
                        ["type"] = "string",
                        ["maxLength"] = 80
                    },
                    ["profanityWord"] = new System.Text.Json.Nodes.JsonObject
                    {
                        ["type"] = new System.Text.Json.Nodes.JsonArray("string", "null"),
                        ["maxLength"] = 80
                    },
                    ["accepted"] = new System.Text.Json.Nodes.JsonObject { ["type"] = "boolean" }
                }
            }
        }
    }
};
var roundTripped = BedrockDocuments.ToJsonNode(BedrockDocuments.ToDocument(taxonomySchema));
Assert(
    roundTripped is not null &&
        roundTripped.ToJsonString() == taxonomySchema.ToJsonString(),
    "A scan schema did not survive conversion to the Bedrock Document type unchanged.");

// Every label the taxonomy enforces has to still be offered to the model. One missing label
// is one kind of content that can never be reported, for every book scanned on Bedrock.
var roundTrippedLabels = roundTripped!["properties"]!["events"]!["items"]!["properties"]!
    ["label"]!["enum"]!.AsArray().Select(node => node!.GetValue<string>()).ToArray();
Assert(
    roundTrippedLabels.SequenceEqual(ContentTaxonomy.EnforcedLabels),
    "The taxonomy label enum was altered by the Bedrock Document conversion.");

// The arguments a model sends back, in the shape the scanner deserializes.
var reply = BedrockDocuments.ToDocument(
    System.Text.Json.Nodes.JsonNode.Parse(
        """
        {"events":[{"label":"profanity_strong","startTime":12.5,"endTime":13,
        "confidence":0.92,"safeDescription":"Profanity detected","profanityWord":"damn"}]}
        """));
var replyJson = BedrockDocuments.ToJsonNode(reply);
Assert(
    replyJson?["events"]?.AsArray().Count == 1 &&
        replyJson["events"]![0]!["confidence"]!.GetValue<double>() == 0.92 &&
        replyJson["events"]![0]!["label"]!.GetValue<string>() == "profanity_strong",
    "A model reply did not survive conversion from the Bedrock Document type.");

// A null must come back as a JSON null rather than as the string "null", which would reach
// the taxonomy as a profanity word nobody said.
var withNull = BedrockDocuments.ToJsonNode(BedrockDocuments.ToDocument(
    System.Text.Json.Nodes.JsonNode.Parse("""{"profanityWord":null}""")));
Assert(
    withNull?["profanityWord"] is null,
    "A null tool argument did not survive the Bedrock Document conversion as null.");


// Which service a tier reaches is decided by the model it names, so a name that matches
// neither vendor must stop the job rather than fall through to one of them. A book classified
// against the wrong provider would look entirely ordinary.
Assert(RoutingAnalysisModelClient.IsOpenAIModel("gpt-5.6-sol"), "An OpenAI model was not recognised.");
Assert(RoutingAnalysisModelClient.IsOpenAIModel("gpt-5.6-terra"), "An OpenAI model was not recognised.");
Assert(!RoutingAnalysisModelClient.IsOpenAIModel("amazon.nova-lite-v1:0"), "A Nova model was read as OpenAI.");
Assert(!RoutingAnalysisModelClient.IsOpenAIModel("us.amazon.nova-2-lite-v1:0"), "A Nova model was read as OpenAI.");
Assert(RoutingAnalysisModelClient.IsBedrockModel("amazon.nova-lite-v1:0"), "A Nova model was not recognised.");
Assert(RoutingAnalysisModelClient.IsBedrockModel("us.amazon.nova-2-lite-v1:0"), "A cross-region Nova profile was not recognised.");
Assert(!RoutingAnalysisModelClient.IsBedrockModel("gpt-5.6-sol"), "An OpenAI model was read as Bedrock.");
Assert(
    !RoutingAnalysisModelClient.IsOpenAIModel("nova-lite") &&
        !RoutingAnalysisModelClient.IsBedrockModel("nova-lite"),
    "A model name missing its provider prefix was claimed by a vendor rather than refused.");

// Bedrock now hosts Qwen natively ("qwen.qwen3-32b-v1:0"), with the same vendor-prefix
// convention as "amazon." etc. -- but IsVllmModel's own bare "qwen" substring match (for this
// pipeline's self-hosted served name, "qwen3.6-27b") would also match that Bedrock model id,
// since "qwen.qwen3-32b-v1:0" contains "qwen" too. A real production bug this exact confusion
// would cause: naming a Bedrock Qwen model in configuration would silently route it to the
// self-hosted vLLM server instead, which either fails outright (no vLLM endpoint reachable)
// or, worse, succeeds against the wrong server with no error at all. IsBedrockModel must
// recognize the Bedrock-hosted name, and CompleteJson's dispatch must check it before
// IsVllmModel, so this ambiguity resolves to Bedrock every time.
Assert(
    RoutingAnalysisModelClient.IsBedrockModel("qwen.qwen3-32b-v1:0"),
    "A Bedrock-hosted Qwen model name was not recognised as a Bedrock model.");
Assert(
    RoutingAnalysisModelClient.IsVllmModel("qwen.qwen3-32b-v1:0"),
    "This model id also matching IsVllmModel's own bare substring check is the whole point " +
    "of this test -- CompleteJson's dispatch order (Bedrock checked first), not this method " +
    "alone, is what has to resolve the ambiguity correctly.");
Assert(
    RoutingAnalysisModelClient.IsVllmModel("qwen3.6-27b") &&
        !RoutingAnalysisModelClient.IsBedrockModel("qwen3.6-27b"),
    "This pipeline's own self-hosted served model name ('qwen3.6-27b', no vendor-prefixed " +
    "dot) was not recognised as vLLM, or was wrongly claimed by Bedrock.");

// The exact shape Nova returned that discarded four books' analysis: the list encoded as a
// string inside a one-element list. Pinned because the repair is invisible when it works and
// the failure is a byte offset inside text that reads like a correct answer.
var doubled = """
    {"candidates":["[{\u0022candidateKey\u0022: \u0022abc\u0022, \u0022accepted\u0022: true}]"]}
    """;
var flattenedNode = System.Text.Json.Nodes.JsonNode.Parse(doubled)!;
var innerText = flattenedNode["candidates"]![0]!.GetValue<string>();
Assert(
    System.Text.Json.Nodes.JsonNode.Parse(innerText) is System.Text.Json.Nodes.JsonArray inner &&
        inner.Count == 1 && inner[0]!["candidateKey"]!.GetValue<string>() == "abc",
    "The double-encoded reply shape this repair exists for is no longer what it was.");

// Profanity detection and its word-level timing tests were removed along with
// DeterministicContentDetector.DetectProfanity when this deployment was permanently narrowed
// to sexual content only (see ContentTaxonomy.EnforcedLabels remarks). Word-level re-anchoring
// itself is still exercised below, since that machinery is shared with every model-driven
// category and remains very much in use.

// Word-level re-anchoring for every model-driven category, not only profanity. This is what
// stops a real event's timing from landing on an unrelated nearby sentence: a model proposes
// a wide range and a quote, and the quote is located in the transcript's own word timing
// before the model's numbers are ever trusted.
var reanchorSegment = new TranscriptSegment(
    500, 512, "She crossed her arms and took a stance, refusing to back down.", new[]
    {
        new TranscriptWord("She", 500.0, 500.3),
        new TranscriptWord("crossed", 500.3, 500.7),
        new TranscriptWord("her", 500.7, 500.9),
        new TranscriptWord("arms", 500.9, 501.3),
        new TranscriptWord("and", 501.3, 501.5),
        new TranscriptWord("took", 501.5, 501.8),
        new TranscriptWord("a", 501.8, 501.9),
        new TranscriptWord("stance,", 501.9, 502.4),
    });
var multiWordSpan = TranscriptWordLocator.FindPhrase(reanchorSegment.Words, "crossed her arms");
Assert(
    multiWordSpan is not null &&
        Math.Abs(multiWordSpan.StartTime - 500.3) < 0.001 &&
        Math.Abs(multiWordSpan.EndTime - 501.3) < 0.001,
    "A three-word phrase spanning consecutive transcript words was not located, or its span " +
    "did not match the words' own timing.");
Assert(
    TranscriptWordLocator.FindPhrase(reanchorSegment.Words, "took a firm stance") is null,
    "A phrase whose words do not actually appear in that order was located anyway. This is " +
    "the exact failure mode a real filter bug would produce: a model claims support for an " +
    "event using words the passage never contains, and a locator that finds a near-miss " +
    "instead of rejecting it would let the mistake straight through.");
Assert(
    TranscriptWordLocator.FindPhraseInSegments([reanchorSegment], "crossed her arms and took a stance")
        is { } fullPhrase && Math.Abs(fullPhrase.StartTime - 500.3) < 0.001,
    "A longer phrase spanning most of a segment's words was not located across the segment " +
    "list.");
Assert(
    TranscriptWordLocator.FindPhraseInSegments([reanchorSegment], "their union was blessed") is null,
    "A quote for content that does not appear anywhere in the supplied segments was located " +
    "anyway, which is exactly how an unrelated real event's quote could wrongly confirm a " +
    "completely different proposed range.");

// Cross-segment quote matching -- a real production regression. The first-pass prompt tells
// the model to copy its quote from a single segment, but a real batch (a self-hosted model,
// not OpenAI) showed this instruction is not always followed: a real proposed quote was
// exactly two adjacent segments' text concatenated ("He grabbed my hands again," + "and bit
// my neck." -> "He grabbed my hands again, and bit my neck."), rejected outright by the
// single-segment-only version of FindPhraseInSegments even though every word of it is real,
// contiguous, correctly-ordered transcript content.
var adjacentPauseSegments = new[]
{
    new TranscriptSegment(19948.42, 19950.0, "He grabbed my hands again,", new[]
    {
        new TranscriptWord("He", 19948.42, 19948.6),
        new TranscriptWord("grabbed", 19948.6, 19949.0),
        new TranscriptWord("my", 19949.0, 19949.2),
        new TranscriptWord("hands", 19949.2, 19949.6),
        new TranscriptWord("again,", 19949.6, 19950.0),
    }),
    new TranscriptSegment(19950.1, 19951.44, "and bit my neck.", new[]
    {
        new TranscriptWord("and", 19950.1, 19950.3),
        new TranscriptWord("bit", 19950.3, 19950.6),
        new TranscriptWord("my", 19950.6, 19950.9),
        new TranscriptWord("neck.", 19950.9, 19951.44),
    }),
};
Assert(
    TranscriptWordLocator.FindPhraseInSegments(
        adjacentPauseSegments, "He grabbed my hands again, and bit my neck.")
        is { } spannedPhrase &&
        Math.Abs(spannedPhrase.StartTime - 19948.42) < 0.001 &&
        Math.Abs(spannedPhrase.EndTime - 19951.44) < 0.001,
    "A quote spanning exactly two adjacent segments, split only by the transcriber's own " +
    "ordinary mid-sentence pause, was not located across the segment boundary.");

// The same two segments, but with a real scene/topic-change gap between them rather than an
// ordinary transcriber pause -- must NOT be spanned. Otherwise this fix would let a phrase
// match across a break the transcriber never actually heard as one continuous moment, which
// is the exact risk the original single-segment design existed to avoid.
var distantSegments = new[]
{
    adjacentPauseSegments[0],
    adjacentPauseSegments[1] with
    {
        StartTime = adjacentPauseSegments[1].StartTime + 45,
        EndTime = adjacentPauseSegments[1].EndTime + 45,
        Words = adjacentPauseSegments[1].Words!
            .Select(word => word with { StartTime = word.StartTime + 45, EndTime = word.EndTime + 45 })
            .ToArray(),
    },
};
Assert(
    TranscriptWordLocator.FindPhraseInSegments(
        distantSegments, "He grabbed my hands again, and bit my neck.") is null,
    "A quote spanning two segments separated by a real 45-second gap (a scene or topic " +
    "change, not an ordinary pause) was matched anyway -- this is exactly the false " +
    "cross-boundary match the span limit exists to prevent.");

// A three-segment span, right at the widened limit, must still be found -- the fix is not
// accidentally limited to exactly two segments.
var threeSegmentSpan = new[]
{
    new TranscriptSegment(300.0, 301.0, "He leaned", new[]
    {
        new TranscriptWord("He", 300.0, 300.4), new TranscriptWord("leaned", 300.4, 301.0),
    }),
    new TranscriptSegment(301.1, 301.6, "in close", new[]
    {
        new TranscriptWord("in", 301.1, 301.3), new TranscriptWord("close", 301.3, 301.6),
    }),
    new TranscriptSegment(301.7, 302.3, "and kissed her.", new[]
    {
        new TranscriptWord("and", 301.7, 301.9), new TranscriptWord("kissed", 301.9, 302.1),
        new TranscriptWord("her.", 302.1, 302.3),
    }),
};
Assert(
    TranscriptWordLocator.FindPhraseInSegments(threeSegmentSpan, "He leaned in close and kissed her.")
        is { } threeSpan &&
        Math.Abs(threeSpan.StartTime - 300.0) < 0.001 && Math.Abs(threeSpan.EndTime - 302.3) < 0.001,
    "A quote spanning three tightly-adjacent segments was not located, even though it is " +
    "within the widened span limit.");

// The character-offset path a narrated book's own passages use, which carries no word list
// at all -- only the passage's own text and its absolute starting offset.
var bookPassage = new TranscriptSegment(
    1200, 1260, "Their union was blessed by the elders that very night.");
Assert(
    TranscriptWordLocator.FindQuotedSubstring([bookPassage], "union was blessed")
        is { } substringSpan && substringSpan.StartTime == 1200 + "Their ".Length,
    "A quoted substring was not located at its exact character offset within the passage.");
Assert(
    TranscriptWordLocator.FindQuotedSubstring([bookPassage], "crossed her arms") is null,
    "A quoted substring absent from every supplied passage was located anyway.");

// The shared word-snap primitive every later boundary fix builds on.
{
    var snapWords = new TranscriptSegment(300, 310, "He paused before the door and knocked twice.", new[]
    {
        new TranscriptWord("He", 300.0, 300.2),
        new TranscriptWord("paused", 300.2, 300.6),
        new TranscriptWord("before", 300.6, 300.9),
        new TranscriptWord("the", 300.9, 301.0),
        new TranscriptWord("door", 301.0, 301.4),
        new TranscriptWord("and", 301.4, 301.6),
        new TranscriptWord("knocked", 301.6, 302.1),
        new TranscriptWord("twice.", 302.1, 302.5),
    });

    // An exact word match snaps to itself.
    var exact = TranscriptWordLocator.SnapToNearestWord([snapWords], 301.0, 301.4);
    Assert(
        exact is { } exactSpan && exactSpan.Start == 301.0 && exactSpan.End == 301.4,
        "A proposed boundary exactly on a word's own timing was not snapped to itself.");

    // A boundary sitting between two words snaps to the nearer one.
    var between = TranscriptWordLocator.SnapToNearestWord([snapWords], 300.7, 301.45);
    Assert(
        between is { } betweenSpan &&
            betweenSpan.Start == 300.6 && // 300.7 is nearer "before" (300.6-300.9)'s start than "the"'s
            betweenSpan.End == 301.4, // 301.45 is nearer "door"'s end (301.4) than "and"'s end (301.6)
        "A boundary between two words was not snapped to the nearer one.");

    // A boundary far outside the transcript still resolves to the nearest real word rather
    // than being left unsnapped or thrown.
    var beyond = TranscriptWordLocator.SnapToNearestWord([snapWords], -500, 9999);
    Assert(
        beyond is { } beyondSpan &&
            beyondSpan.Start == 300.0 && beyondSpan.End == 302.5,
        "A boundary far outside the transcript's own range was not clamped to its nearest word.");

    // No word list at all (a transcript saved before word timings existed) must fall back
    // gracefully rather than throw or invent a boundary.
    var noWords = new TranscriptSegment(300, 310, "He paused before the door.");
    Assert(
        TranscriptWordLocator.SnapToNearestWord([noWords], 301, 302) is null,
        "A transcript with no word timing returned a snap instead of falling back.");

    // Expansion moves one word boundary outward at a time within the cap, not as far as the
    // cap could reach: one second past "door"'s end (301.4) could reach all the way to
    // "knocked"'s end (302.1), but the nearest boundary beyond 301.4 is "and"'s own end
    // (301.6), and that is what a one-second allowance must snap to.
    var expanded = TranscriptWordLocator.ExpandAndSnap([snapWords], 301.0, 301.4, 1.0);
    Assert(
        expanded is { } expandedSpan && expandedSpan.End == 301.6,
        $"Expanding one second past a word's end did not snap to the nearest word boundary " +
        $"beyond it (got {expanded?.End}).");

    // An expansion cap that reaches no word at all (an isolated word with nothing within
    // range) falls back to the nearest word to the original point rather than to nothing.
    var isolated = new TranscriptSegment(400, 401, "Wait.", new[]
    {
        new TranscriptWord("Wait.", 400.0, 400.4),
    });
    var noRoomToExpand = TranscriptWordLocator.ExpandAndSnap([isolated], 400.0, 400.4, 0.1);
    Assert(
        noRoomToExpand is { } noRoomSpan &&
            noRoomSpan.Start == 400.0 && noRoomSpan.End == 400.4,
        "A tiny expansion cap with no other word nearby did not fall back to the original word.");
}

// Comparing two transcripts directly, for the case chapter structure and a retail identifier
// cannot reach: two files whose reported runtime disagrees for a reason that turns out to be
// a wrong client-reported duration rather than different audio. Built from the exact shape
// this was needed for on staging.
static PrivateTranscript FakeTranscript(string fullText, int segmentCount)
{
    var words = fullText.Split(' ');
    var perSegment = Math.Max(1, words.Length / segmentCount);
    var segments = new List<TranscriptSegment>();
    for (var index = 0; index * perSegment < words.Length; index += 1)
    {
        var slice = words.Skip(index * perSegment).Take(perSegment);
        segments.Add(new TranscriptSegment(index * 10.0, index * 10.0 + 9.5, string.Join(' ', slice)));
    }
    return new PrivateTranscript("1.0", "en", "test", DateTimeOffset.UtcNow, segments, true);
}

var sharedBookText = string.Join(' ', Enumerable.Range(0, 3000).Select(i => $"word{i}"));
var sameRecordingA = FakeTranscript(sharedBookText, 40);
var sameRecordingB = FakeTranscript(sharedBookText, 55);
Assert(
    TranscriptComparison.FindMismatch(sameRecordingA, sameRecordingB) is null,
    "Two transcriptions of the same text, chunked into a different number of segments, were "
        + "reported as not matching.");

var differentBookText = string.Join(' ', Enumerable.Range(0, 3000).Select(i => $"different{i}"));
var differentRecording = FakeTranscript(differentBookText, 45);
Assert(
    TranscriptComparison.FindMismatch(sameRecordingA, differentRecording) is not null,
    "Two transcripts of completely different text were reported as matching. A wrong "
        + "positive here would hand one recording's filter timings to a different book.");

// The real near-miss found on staging: two transcriptions of one book agreed word for word
// everywhere except one checkpoint, where an invented fantasy name was transcribed two
// different ways by ear -- "faera" in one, "pharah" in the other. One differing word out of
// twelve is exactly the ordinary noise two independent transcriptions produce and must not
// be reported as a mismatch. Substituted at word 2565, inside checkpoint 6's own window
// (2561-2573 of 3000 words), which is exactly where the real pair's difference landed --
// near the end of the book, past every other checkpoint.
var namedCharacterText = sharedBookText.Replace("word2565", "faera");
var otherSpellingText = sharedBookText.Replace("word2565", "pharah");
Assert(
    TranscriptComparison.FindMismatch(
        FakeTranscript(namedCharacterText, 40), FakeTranscript(otherSpellingText, 55)) is null,
    "A single differently-transcribed invented name was reported as a mismatch between two "
        + "transcripts that otherwise agree word for word across the entire book.");

// The one real, everyday case this exists to catch: a shared publisher intro is not enough
// evidence on its own, because every edition of a book from the same narrator carries it.
var sharedIntroOnly = FakeTranscript(
    "This is Audible. Graphic Audio. A movie in your mind. " + differentBookText, 45);
Assert(
    TranscriptComparison.FindMismatch(
        FakeTranscript("This is Audible. Graphic Audio. A movie in your mind. " + sharedBookText, 40),
        sharedIntroOnly) is not null,
    "Two transcripts sharing only a publisher intro, with different books after it, were "
        + "reported as matching.");

// Chapter structure as identity. This decides whether a converted copy of an already scanned
// recording finds its filters, and equally whether two unrelated books are handed each other's
// timings, so both directions are pinned.
var twelveMarks = Enumerable.Range(0, 12).Select(i => i * 1800).ToArray();
Assert(
    EditionMatch.ChapterStructureIdentifies(
        new EditionSignature(ChapterOffsetSeconds: twelveMarks),
        new EditionSignature(ChapterOffsetSeconds: twelveMarks)),
    "Twelve identical chapter marks were not accepted as the same recording.");

// A second's drift is re-encoding, not a different book.
var driftedMarks = twelveMarks.Select((value, index) => index == 5 ? value + 1 : value).ToArray();
Assert(
    EditionMatch.ChapterStructureIdentifies(
        new EditionSignature(ChapterOffsetSeconds: twelveMarks),
        new EditionSignature(ChapterOffsetSeconds: driftedMarks)),
    "A one-second difference in one chapter mark was treated as a different recording.");

// Too few marks cannot identify anything: two books of similar length with three evenly spaced
// parts would otherwise be handed each other's filters.
var threeMarks = new[] { 0, 1800, 3600 };
Assert(
    !EditionMatch.ChapterStructureIdentifies(
        new EditionSignature(ChapterOffsetSeconds: threeMarks),
        new EditionSignature(ChapterOffsetSeconds: threeMarks)),
    "Three chapter marks were accepted as identifying a recording. Eight is the floor.");

Assert(
    !EditionMatch.ChapterStructureIdentifies(
        new EditionSignature(ChapterOffsetSeconds: twelveMarks),
        new EditionSignature(ChapterOffsetSeconds: twelveMarks.Take(11).ToArray())),
    "Structures of different lengths were accepted as the same recording.");

Assert(
    !EditionMatch.ChapterStructureIdentifies(
        new EditionSignature(ChapterOffsetSeconds: twelveMarks),
        new EditionSignature(ChapterOffsetSeconds: twelveMarks.Select(v => v + 600).ToArray())),
    "Marks ten minutes apart were accepted as the same recording.");

Assert(
    !EditionMatch.ChapterStructureIdentifies(new EditionSignature(), new EditionSignature()),
    "Two signatures with no chapter marks at all were accepted as the same recording.");

// Migration 027 added the shared filter_reports.position_unit column, which every filter
// report -- audio or attached-text -- now carries. Additive only, checked here because the
// migration is already applied in real environments and must never be hand-edited: a drop
// or delete would change what an existing client sees.
{
    var migrationsDirectory = FindMigrationsDirectory();
    var migrationPath = Path.Combine(migrationsDirectory, "027_epub_narration.sql");
    Assert(File.Exists(migrationPath), "Migration 027 is missing.");
    var migrationSql = File.ReadAllText(migrationPath);
    foreach (var forbidden in new[] { "drop table", "delete from", "truncate", "drop column" })
    {
        Assert(
            !migrationSql.Contains(forbidden, StringComparison.OrdinalIgnoreCase),
            $"Migration 027 must stay additive, but it contains '{forbidden}'.");
    }
    Assert(
        migrationSql.Contains($"'{FilterReportPositionUnits.Seconds}'", StringComparison.Ordinal) &&
        migrationSql.Contains($"'{FilterReportPositionUnits.CharacterOffset}'", StringComparison.Ordinal),
        "The position_unit constraint no longer permits both values FilterReportPositionUnits " +
        "defines, so a normalised report could not be written.");
}

// Apple purchase verification must be on, and must not be gated on a credential nothing reads.
//
// This is asserted against the deployment template because that is where it went wrong and where a
// unit test cannot reach. api.bicep gated AudioChoice__Purchases__AppleEnabled on
// appleSigningKeyPresent, which defaults false and which the deploy workflow never passes -- so
// verification was off in production while the subscription was live on the App Store. Apple charged
// every subscriber and this server then refused the transaction as "not yet configured", writing no
// entitlement and leaving them behind the paywall having paid.
//
// The gate was wrong on the facts: AppleJWS.VerifyAndDecode trusts a transaction by chaining its own
// x5c certificate to the pinned Apple Root CA G3. AppleKeyID, AppleIssuerID and AppleSigningKeyPem
// are read by nothing in this codebase.
{
    var bicepPath = Path.Combine(FindDeployDirectory(), "azure", "api.bicep");
    Assert(File.Exists(bicepPath), "deploy/azure/api.bicep is missing.");
    var bicep = File.ReadAllText(bicepPath);

    Assert(
        bicep.Contains("param applePurchasesEnabled bool = true", StringComparison.Ordinal),
        "Apple purchase verification is no longer enabled by default, so a live subscriber would be " +
        "charged by Apple and then refused by this server.");

    Assert(
        !bicep.Contains("applePurchasesEnabled && appleSigningKeyPresent", StringComparison.Ordinal),
        "AudioChoice__Purchases__AppleEnabled is gated on appleSigningKeyPresent again. Nothing reads " +
        "AppleSigningKeyPem; a StoreKit2 transaction is verified against the pinned Apple Root CA G3 " +
        "in AppleJWS. This gate silently disabled all purchasing once already.");

    Assert(
        bicep.Contains("param applePurchasesProductIDs string = 'Monthly'", StringComparison.Ordinal),
        "The accepted Apple product id no longer names the live subscription, so either every " +
        "product in the bundle is accepted or the real one is refused.");
}

// The service is closed to everyone except the two remaining accounts.
{
    var closed = new ServiceAccessOptions();

    Assert(closed.IsClosed, "The server is not closed, so anyone could still sign in.");

    Assert(
        closed.Allows("steven.wyattt91@gmail.com") &&
        closed.Allows("cheyennee.wyatt@gmail.com"),
        "One of the two remaining accounts was locked out of its own server.");

    // Normalised the way the account store normalises what it stores, or an address typed with
    // different casing would be refused while matching a row that does exist.
    Assert(
        closed.Allows("  Steven.Wyattt91@Gmail.com  "),
        "A permitted address was refused over casing or surrounding space.");

    // Gmail ignores dots in the local part and anything from a '+' onward, and Google hands back
    // whichever spelling it has on file -- which for this owner is the undotted one. Comparing raw
    // strings refused him from his own server over a single dot, and told him the service was
    // closed while doing it.
    Assert(
        closed.Allows("stevenwyattt91@gmail.com") &&
        closed.Allows("steven.wyattt91+phone@gmail.com") &&
        closed.Allows("stevenwyattt91@googlemail.com"),
        "A Gmail alias of a permitted address was refused, which is the same mailbox.");

    // The same collapsing must not reach past Google's domains, where a dot really does separate
    // one mailbox from another.
    Assert(
        !closed.Allows("stevenwyattt91@example.com") &&
        !new ServiceAccessOptions { AllowedEmails = "a.b@example.com" }.Allows("ab@example.com"),
        "Dots were stripped outside Gmail, admitting a genuinely different address.");

    Assert(
        !closed.Allows("someone.else@gmail.com"),
        "A former listener can still sign in to a service that has closed.");

    // The hole this would otherwise leave: Sign in with Apple's private relay produces an address
    // that matches nothing, and LoginExternal would create a fresh account for it.
    Assert(
        !closed.Allows(null) && !closed.Allows("") && !closed.Allows("   "),
        "An identity with no usable email address was admitted to a closed server.");

    // Empty restores the previous behaviour rather than locking everyone out. This type is read on
    // every authenticated request, and a configuration mistake must not be unrecoverable without a
    // redeploy.
    var open = new ServiceAccessOptions { AllowedEmails = "" };
    Assert(
        !open.IsClosed && open.Allows("anyone@example.com"),
        "Blanking the allowlist locked the server rather than reopening it.");

    Assert(
        closed.ClosedMessage.Contains("no longer in business", StringComparison.OrdinalIgnoreCase),
        "The closed message no longer says the service has closed, which is the whole point of it.");
}

// A new subscription is announced once, and a renewal is not.
//
// This is the whole subscription-alert feature. Clients resubmit the same transaction after a
// purchase, on every Restore Purchases, and on every Transaction.updates delivery -- so a rule that
// fired per submission would email once a month per subscriber, plus several on day one.
{
    AccountAccessResponse access(string plan, bool isActive) =>
        new(isActive, plan, "test", null, isActive, isActive);

    Assert(
        SubscriptionAnnouncements.ShouldAnnounce(access(AccountPlans.Free, false), verified: true),
        "A free account that just subscribed was not announced.");

    Assert(
        !SubscriptionAnnouncements.ShouldAnnounce(access(AccountPlans.Premium, true), verified: true),
        "An account already on the paid plan was announced again -- this is the renewal, restore " +
        "and second-device case, and it would email every subscriber every month.");

    Assert(
        SubscriptionAnnouncements.ShouldAnnounce(access(AccountPlans.Premium, false), verified: true),
        "A lapsed subscriber resubscribing was not announced.");

    Assert(
        SubscriptionAnnouncements.ShouldAnnounce(access(AccountPlans.Founder, true), verified: true),
        "A founder who paid anyway was not announced, which is the case most worth knowing about.");

    Assert(
        !SubscriptionAnnouncements.ShouldAnnounce(access(AccountPlans.Free, false), verified: false),
        "A purchase that failed verification was announced as a subscription.");
}

// Every report carries a position unit, so the not-null column can always be satisfied.
{
    var recorded = FilterReports.Validate(
        Guid.NewGuid(),
        new FilterReportRequest(
            new BookFingerprint(1, new string('a', 64), 1, null, "m4b", null, null, null, null, null, null, null),
            FilterReportKind.MissedContent,
            PositionSeconds: 10));
    Assert(
        recorded is not null && !string.IsNullOrWhiteSpace(recorded.PositionUnit),
        "A validated report carried no position unit, which the not-null column would refuse.");
}

// The filter_reports INSERT must bind exactly as many parameters as its own values clause
// declares.
//
// Asserted against the source text because there is no database here, and this is the one
// failure a contract test could still have caught. Migration 027 added position_unit to the
// column list and $13 to the values clause; the matching bind was never added. Postgres
// rejected all 12-parameter binds, the store turned that into null, and the endpoint answered
// 400 "A fingerprint and a playback position are required." Both apps treat 400 as a permanent
// refusal and delete the report, so every filter report ever submitted was destroyed -- while
// the listener was thanked for it. Nothing failed loudly: the file store used by these tests
// has no parameters to mismatch, so the suite stayed green throughout.
{
    var storePath = Path.Combine(
        FindApiSourceDirectory(), "Services", "PostgresFilterReportStore.cs");
    Assert(File.Exists(storePath), "PostgresFilterReportStore.cs is missing.");
    var source = File.ReadAllText(storePath);

    var insertStart = source.IndexOf("insert into filter_reports", StringComparison.Ordinal);
    Assert(insertStart >= 0, "The filter_reports INSERT could not be found.");
    var executeStart = source.IndexOf("ExecuteNonQuery", insertStart, StringComparison.Ordinal);
    Assert(executeStart > insertStart, "The filter_reports INSERT is no longer followed by its execute.");
    var recordBody = source[insertStart..executeStart];

    var declared = System.Text.RegularExpressions.Regex
        .Matches(recordBody, @"\$(\d+)")
        .Select(match => int.Parse(match.Groups[1].Value))
        .DefaultIfEmpty(0)
        .Max();
    var bound =
        System.Text.RegularExpressions.Regex.Matches(recordBody, @"AddWithValue\(").Count +
        System.Text.RegularExpressions.Regex.Matches(recordBody, @"AddNullable\(command,").Count;

    Assert(
        declared > 0 && declared == bound,
        $"The filter_reports INSERT declares {declared} parameters but binds {bound}. Postgres " +
        "refuses the bind, the store reports null, and the endpoint tells the listener their " +
        "report was malformed -- which both apps treat as permanent and delete.");
}

// VllmModelClient.TryParseContextLengthOverflow -- must read vLLM's real reported input
// token count and context window from its own error message, since that is the only
// number CompleteJson's adaptive retry can trust (a client-side token count would not even
// use the same tokenizer the server measured against).
{
    var parsed = VllmModelClient.TryParseContextLengthOverflow(
        """{"error":{"message":"This model's maximum context length is 65536 tokens. However, you requested 8000 output tokens and your prompt contains at least 57537 input tokens, for a total of at least 65537 tokens. Please reduce the length of the input prompt or the number of requested output tokens. (parameter=input_tokens, value=57537)","type":"BadRequestError","param":"input_tokens","code":400}}""");
    Assert(
        parsed is { ContextWindow: 65536, InputTokens: 57537 },
        "A real vLLM context-length-exceeded error was not parsed for its window and input " +
        "token count.");

    Assert(
        VllmModelClient.TryParseContextLengthOverflow("""{"error":{"message":"some other error"}}""")
            is null,
        "An unrelated error body was misread as a context-length overflow.");
}

// VllmModelClient.CompleteJson's adaptive max_tokens retry -- exercised against a fake HTTP
// handler rather than only unit-testing the parser, because the real regression this
// covers ("The node already has a parent") only appeared when the request body was
// actually rebuilt and sent a second time with the same JsonObject schema instance reused
// across attempts.
{
    var schema = new System.Text.Json.Nodes.JsonObject
    {
        ["type"] = "object",
        ["properties"] = new System.Text.Json.Nodes.JsonObject
        {
            ["candidates"] = new System.Text.Json.Nodes.JsonObject { ["type"] = "array" }
        }
    };

    var attempts = 0;
    var handler = new FakeRoutedHttpMessageHandler(request =>
    {
        attempts += 1;
        if (attempts == 1)
        {
            return new HttpResponseMessage(System.Net.HttpStatusCode.BadRequest)
            {
                Content = new StringContent(
                    """{"error":{"message":"This model's maximum context length is 65536 tokens. However, you requested 8000 output tokens and your prompt contains at least 60000 input tokens, for a total of at least 68000 tokens.","type":"BadRequestError"}}""")
            };
        }
        return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
        {
            Content = new StringContent(
                """{"choices":[{"message":{"content":"{\"candidates\":[]}"}}],"usage":{"prompt_tokens":60000,"completion_tokens":10}}""")
        };
    });
    var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://127.0.0.1:8002/v1/") };
    var vllmOptions = new OpenAIProcessingOptions { VllmMaxTokens = 8000 };
    var vllmClient = new VllmModelClient(httpClient, vllmOptions, NullLogger<VllmModelClient>.Instance);

    var response = await vllmClient.CompleteJson(
        "qwen3.6-27b", "some prompt", "test_schema", schema, CancellationToken.None);
    Assert(
        attempts == 2,
        "A real context-length overflow did not trigger exactly one adaptive retry before " +
        "succeeding.");
    Assert(
        response.Json == "{\"candidates\":[]}",
        "The retried request's successful response was not returned to the caller.");
}

// A real production regression this covers: Fourth Wing and Red Rising each failed here
// under genuine 12-way concurrency, with vLLM's own request log showing "Waiting"/
// "Deferred" requests throughout -- a transient queue, not a genuinely oversized prompt.
// The retry must not shrink max_tokens at all during this phase: a prior version that
// halved max_tokens on every attempt burned through the entire retry budget faster than
// that same real episode's queue pressure actually took to clear. This exercises that the
// first MaximumUnchangedContextOverflowRetries attempts leave max_tokens completely
// unchanged, converging correctly once the server stops reporting an overflow (simulating
// the queue clearing) with no dependence on what number appears in the error body.
{
    var schema = new System.Text.Json.Nodes.JsonObject { ["type"] = "object" };
    var attempt = 0;
    var handler = new FakeRoutedHttpMessageHandler(_ =>
    {
        attempt += 1;
        if (attempt > 3)
        {
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """{"choices":[{"message":{"content":"{\"events\":[]}"}}],"usage":{"prompt_tokens":40000,"completion_tokens":10}}""")
            };
        }
        var body =
            "{\"error\":{\"message\":\"This model's maximum context length is 65536 " +
            "tokens. However, you requested 8000 output tokens and your prompt contains " +
            "at least 49537 input tokens, for a total of at least 73500 tokens.\"," +
            "\"type\":\"BadRequestError\"}}";
        return new HttpResponseMessage(System.Net.HttpStatusCode.BadRequest)
        {
            Content = new StringContent(body)
        };
    });
    var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://127.0.0.1:8002/v1/") };
    var vllmOptions = new OpenAIProcessingOptions { VllmMaxTokens = 16000 };
    var vllmClient = new VllmModelClient(httpClient, vllmOptions, NullLogger<VllmModelClient>.Instance);

    var response = await vllmClient.CompleteJson(
        "qwen3.6-27b", "some prompt", "test_schema", schema, CancellationToken.None);
    Assert(
        response.Json == "{\"events\":[]}",
        "A context-overflow retry did not converge once a simulated transient queue " +
        "cleared, within the phase that must leave max_tokens completely unchanged.");
}

// A separate real production regression: a later ACOTAR Part 2 rescan failed here too, but
// under provably different conditions -- vLLM's own request log showed zero load at all
// (Running: 0, Waiting: 0) for the entire retry window, and every attempt reported the
// identical figure without ever varying. Waiting alone cannot fix that; this exercises that
// once MaximumUnchangedContextOverflowRetries' own unchanged attempts have all still
// failed, the retry starts shrinking max_tokens, and eventually fails loudly (rather than
// looping forever) once shrinking no longer helps either.
{
    var schema = new System.Text.Json.Nodes.JsonObject { ["type"] = "object" };
    var handler = new FakeRoutedHttpMessageHandler(_ => new HttpResponseMessage(
        System.Net.HttpStatusCode.BadRequest)
    {
        Content = new StringContent(
            """{"error":{"message":"This model's maximum context length is 65536 tokens. However, you requested 8000 output tokens and your prompt contains at least 65500 input tokens, for a total of at least 73500 tokens.","type":"BadRequestError"}}""")
    });
    var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://127.0.0.1:8002/v1/") };
    var vllmOptions = new OpenAIProcessingOptions { VllmMaxTokens = 16000 };
    var vllmClient = new VllmModelClient(httpClient, vllmOptions, NullLogger<VllmModelClient>.Instance);

    var threw = false;
    try
    {
        await vllmClient.CompleteJson(
            "qwen3.6-27b", "some prompt", "test_schema", schema, CancellationToken.None);
    }
    catch (HttpRequestException error)
    {
        threw = true;
        Assert(
            error.Message.Contains("minimum viable max_tokens") ||
            error.Message.Contains("context-overflow retries"),
            "An unrecoverable context overflow that never clears did not explain why it " +
            "gave up. Message: " + error.Message);
    }
    Assert(threw, "A context-overflow retry loop that never converges, under either the " +
        "unchanged or the shrinking phase, did not eventually fail loudly.");
}

// A real production regression this covers: vLLM's own reported "input tokens counted" in
// this error is not an independent measurement of the real prompt -- confirmed directly by
// reproducing the identical failure on two unrelated books (Fourth Wing, Red Rising), each
// run completely alone with no concurrent load, both reporting the exact same figure on
// their first overflow at the same starting max_tokens, and every later attempt's figure
// moving in exact lockstep with whatever max_tokens had just been changed to. An earlier
// version of this retry computed a revised max_tokens from that reported figure, which
// (given the relationship above) reduced to nothing more than "previous max_tokens minus a
// constant" regardless of the real prompt -- it was never actually reacting to the model's
// real state. This exercises that the retry now halves its own previous max_tokens instead
// and ignores the reported figure for arithmetic, converging correctly once the server
// stops reporting an overflow (simulating the transient GPU/KV-cache pressure this is now
// understood to actually be), regardless of what number appears in that error body.
{
    var schema = new System.Text.Json.Nodes.JsonObject { ["type"] = "object" };
    var attempt = 0;
    var handler = new FakeRoutedHttpMessageHandler(_ =>
    {
        attempt += 1;
        if (attempt > 3)
        {
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """{"choices":[{"message":{"content":"{\"events\":[]}"}}],"usage":{"prompt_tokens":40000,"completion_tokens":10}}""")
            };
        }
        // Reports the same climbing figure every time regardless of what max_tokens this
        // exact request just sent -- the retry must not use this number for arithmetic at
        // all, only as a signal to halve its own previous max_tokens and try again.
        var body =
            "{\"error\":{\"message\":\"This model's maximum context length is 65536 " +
            "tokens. However, you requested 8000 output tokens and your prompt contains " +
            "at least 49537 input tokens, for a total of at least 73500 tokens.\"," +
            "\"type\":\"BadRequestError\"}}";
        return new HttpResponseMessage(System.Net.HttpStatusCode.BadRequest)
        {
            Content = new StringContent(body)
        };
    });
    var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://127.0.0.1:8002/v1/") };
    var vllmOptions = new OpenAIProcessingOptions { VllmMaxTokens = 16000 };
    var vllmClient = new VllmModelClient(httpClient, vllmOptions, NullLogger<VllmModelClient>.Instance);

    var response = await vllmClient.CompleteJson(
        "qwen3.6-27b", "some prompt", "test_schema", schema, CancellationToken.None);
    Assert(
        response.Json == "{\"events\":[]}",
        "A context-overflow retry did not converge once the server stopped reporting an " +
        "overflow, even though vLLM's own reported input-token count never changed across " +
        "attempts -- the retry must halve its own previous max_tokens rather than trusting " +
        "that reported figure for arithmetic.");
}

// VllmModelClient.CompleteJson's per-call base temperature -- a real production fix: the
// first-pass content-analysis call (schemaName "audiochoice_scan_events") must run at
// Qwen's own documented non-thinking sampling temperature (0.7) to recover recall lost
// when thinking mode was disabled, while every other call (Terra/Sol verification and
// escalation) must stay at exactly 0 for their own reproducibility and majority-vote
// guarantees. Exercised against the real request body sent, not just the response
// handling, since a base-temperature regression here would silently degrade detection
// quality with no error anywhere to catch it.
{
    string? capturedTemperature = null;
    var schema = new System.Text.Json.Nodes.JsonObject { ["type"] = "object" };
    var handler = new FakeRoutedHttpMessageHandler(request =>
    {
        capturedTemperature = System.Text.Json.Nodes.JsonNode.Parse(
            request.Content!.ReadAsStringAsync().Result)!["temperature"]!.ToString();
        return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
        {
            Content = new StringContent(
                """{"choices":[{"message":{"content":"{}"}}],"usage":{"prompt_tokens":1,"completion_tokens":1}}""")
        };
    });
    var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://127.0.0.1:8002/v1/") };
    var vllmClient = new VllmModelClient(
        httpClient, new OpenAIProcessingOptions(), NullLogger<VllmModelClient>.Instance);

    await vllmClient.CompleteJson(
        "qwen3.6-27b", "some prompt", "audiochoice_scan_events", schema, CancellationToken.None);
    Assert(
        capturedTemperature == "0.7",
        "The first-pass content-analysis call did not use Qwen's documented non-thinking " +
        $"sampling temperature of 0.7. Sent: {capturedTemperature}");

    await vllmClient.CompleteJson(
        "qwen3.6-27b", "some prompt", "audiochoice_scene_verification", schema, CancellationToken.None);
    Assert(
        capturedTemperature == "0",
        "A verification call's temperature was raised along with the first-pass call's -- " +
        "Terra/Sol must stay at exactly 0 for their own reproducibility and majority vote. " +
        $"Sent: {capturedTemperature}");
}

Console.WriteLine("AudioChoice backend contract tests passed.");

static string FindMigrationsDirectory()
{
    var directory = new DirectoryInfo(AppContext.BaseDirectory);
    while (directory is not null)
    {
        var candidate = Path.Combine(directory.FullName, "Database", "Migrations");
        if (Directory.Exists(candidate)) return candidate;
        directory = directory.Parent;
    }
    throw new DirectoryNotFoundException("Could not locate Database/Migrations.");
}

static string FindDeployDirectory()
{
    var directory = new DirectoryInfo(AppContext.BaseDirectory);
    while (directory is not null)
    {
        var candidate = Path.Combine(directory.FullName, "deploy");
        if (Directory.Exists(candidate)) return candidate;
        directory = directory.Parent;
    }
    throw new DirectoryNotFoundException("Could not locate deploy/.");
}

static string FindApiSourceDirectory()
{
    var directory = new DirectoryInfo(AppContext.BaseDirectory);
    while (directory is not null)
    {
        var candidate = Path.Combine(directory.FullName, "AudioChoice.Api");
        if (Directory.Exists(candidate)) return candidate;
        directory = directory.Parent;
    }
    throw new DirectoryNotFoundException("Could not locate AudioChoice.Api.");
}

static ExploreCatalogBook Catalogued(
    string id, string title, string? author = null, string? editionType = null,
    int eventCount = 10, string? cover = null, double? duration = 3600,
    string? identifier = null) =>
    new(id, title, author, null, null, editionType, duration, "m4b",
        DateTimeOffset.UnixEpoch, "v1", eventCount, [], cover, null,
        new Uri("https://example.com"), "example", false, identifier);

static string Base64Url(byte[] value) =>
    Convert.ToBase64String(value).TrimEnd('=').Replace('+', '-').Replace('/', '_');

static void Assert(bool condition, string message)
{
    if (!condition)
    {
        throw new InvalidOperationException(message);
    }
}

/// <summary>The minimum needed to construct AudioChoiceDataPaths against a temp directory.</summary>
sealed class FakeWebHostEnvironment(string contentRootPath) : IWebHostEnvironment
{
    public string ContentRootPath { get; set; } = contentRootPath;
    public string EnvironmentName { get; set; } = "Test";
    public string ApplicationName { get; set; } = "AudioChoice.Api.ContractTests";
    public string WebRootPath { get; set; } = contentRootPath;
    public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } =
        new Microsoft.Extensions.FileProviders.NullFileProvider();
    public Microsoft.Extensions.FileProviders.IFileProvider WebRootFileProvider { get; set; } =
        new Microsoft.Extensions.FileProviders.NullFileProvider();
}

/// <summary>
/// Answers Luna, Terra and Sol calls with fixed, recognizable decisions rather than a real
/// model, so the end-to-end pipeline test proves the scanner's own routing and boundary
/// logic without depending on model behavior at all.
/// </summary>
sealed class FixtureAnalysisModelClient : IAnalysisModelClient
{
    public string ProviderName => "fixture";
    public int LunaCallCount { get; private set; }
    public int TerraCallCount { get; private set; }
    public int SolCallCount { get; private set; }
    public bool LunaSawZeroEventsAtLeastOnce { get; private set; }

    public Task<AnalysisModelResponse> CompleteJson(
        string model,
        string input,
        string schemaName,
        System.Text.Json.Nodes.JsonObject schema,
        CancellationToken cancellationToken)
    {
        var json = schemaName switch
        {
            "audiochoice_scan_events" => RespondToLuna(input),
            "audiochoice_violence_verification" => """{"candidates":[]}""",
            "audiochoice_scene_verification" => RespondToSceneVerification(model, input),
            _ => throw new InvalidOperationException($"Unexpected schema {schemaName}."),
        };
        return Task.FromResult(new AnalysisModelResponse(json));
    }

    /// <summary>
    /// Luna's fixed answer: the fixture sexual scene, whichever batch(es) it falls in,
    /// reported as a single sexual_explicit_acts event -- the real three-category
    /// prompt has no pairing requirement any more (that was old-taxonomy prose; the real
    /// schema's enum no longer even permits a legacy label like sexual_implied_activity or
    /// sexual_complete_scene at all, so a fixture emitting them was simulating a response the
    /// real model can no longer produce). A separate trigger phrase reports a sexual_violence
    /// candidate instead, mutually exclusive with the consensual label, the same way Luna's
    /// real prompt requires. Never reports profanity (Luna no longer may) or graphic violence
    /// for the fixture's ordinary argument.
    /// </summary>
    private string RespondToLuna(string input)
    {
        LunaCallCount += 1;
        if (input.Contains("refused to let go", StringComparison.Ordinal))
        {
            return """
            {"events":[
              {"label":"sexual_violence","startTime":10,"endTime":30,"confidence":0.8,
               "safeDescription":"Sexual violence is described","profanityWord":null,
               "quote":"refused to let go"}
            ]}
            """;
        }
        if (input.Contains("along her breasts", StringComparison.Ordinal))
        {
            // Exactly what the real incident's Luna batch returned: a single narrow
            // sexual_nudity word-level hit, with nothing reported for the much longer
            // grinding/biting/moaning passage around it -- see AddUncoveredSexualCandidates'
            // own remarks for the real incident (ACOTAR Part 1) this guards against.
            return """
            {"events":[
              {"label":"sexual_nudity","startTime":41,"endTime":42,"confidence":0.9,
               "safeDescription":"A character removes clothing or is described without clothing",
               "profanityWord":null,"quote":"along her breasts"}
            ]}
            """;
        }
        if (!input.Contains("kissed him slowly", StringComparison.Ordinal))
        {
            // Exactly what the real incident's Luna batch returned for the passage a
            // listener reported missed: nothing at all, even though it read the whole
            // passage intact in one batch. This is the branch the keyword safety net exists
            // to catch.
            LunaSawZeroEventsAtLeastOnce = true;
            return """{"events":[]}""";
        }
        return """
        {"events":[
          {"label":"sexual_explicit_acts","startTime":10,"endTime":30,"confidence":0.8,
           "safeDescription":"A sustained intimate encounter","profanityWord":null,
           "quote":"kissed him slowly"}
        ]}
        """;
    }

    /// <summary>
    /// Terra's fixed answer: accepts the scene at 0.97 confidence -- above
    /// SolEscalationConfidenceThreshold (0.95) -- so the Sol dispatch gate keeps it from
    /// ever reaching Sol, which is exactly the routing this test exists to prove. For a
    /// sexual_violence review (detected the same way the real prompt is written: it names
    /// the sexual-violence skip range explicitly), also reports nonconsensualEvidence=true,
    /// since this fixture's only violence candidate is meant to confirm.
    /// </summary>
    private string RespondToSceneVerification(string model, string input)
    {
        if (model == "gpt-5.6-sol") SolCallCount += 1;
        else TerraCallCount += 1;

        var candidateKeyStart = input.IndexOf("\"candidateKey\":\"", StringComparison.Ordinal);
        var candidateKey = "unknown";
        if (candidateKeyStart >= 0)
        {
            var valueStart = candidateKeyStart + "\"candidateKey\":\"".Length;
            var valueEnd = input.IndexOf('"', valueStart);
            if (valueEnd > valueStart) candidateKey = input[valueStart..valueEnd];
        }

        var isSexualViolenceLane = input.Contains("sexual-violence skip range", StringComparison.Ordinal);
        var isSafetyNetLane = input.Contains("bit down as she moaned", StringComparison.Ordinal);
        var isNudityAdjacentSceneLane = input.Contains("grinding against him", StringComparison.Ordinal);
        var nonconsensualEvidence = isSexualViolenceLane ? "true" : "false";
        var quote = isSexualViolenceLane
            ? "refused to let go"
            : isSafetyNetLane
                ? "bit down as she moaned"
                : isNudityAdjacentSceneLane
                    ? "grinding against him"
                    : "crossed the room and kissed";
        var safeDescription = isSexualViolenceLane
            ? "Sexual violence is described"
            : "Sustained consensual sexual activity";
        var (sceneStart, sceneEnd) = isNudityAdjacentSceneLane ? (85, 104) : (10, 29);

        return $$"""
        {"candidates":[
          {"candidateKey":"{{candidateKey}}","accepted":true,"needsEscalation":false,
           "directSexualActEvidence":true,"sustainedBeyondKissing":true,
           "nonconsensualEvidence":{{nonconsensualEvidence}},
           "startTime":{{sceneStart}},"endTime":{{sceneEnd}},"confidence":0.97,
           "safeDescription":"{{safeDescription}}",
           "quote":"{{quote}}"}
        ]}
        """;
    }
}

/// <summary>
/// A fixture model client dedicated to the Sol-second-opinion tests: Luna always proposes
/// nothing at all (so any candidate reaching Terra came from the keyword safety net or, for
/// the negative-case fixture below, is confirmed to be Luna's own real proposal instead),
/// Terra always rejects outright, and Sol always accepts. This isolates exactly one thing --
/// whether a rejection reaches Sol at all -- from every other decision the shared
/// <see cref="FixtureAnalysisModelClient"/> makes for its own, differently-shaped tests.
/// </summary>
sealed class SolSecondOpinionFixtureModelClient : IAnalysisModelClient
{
    public string ProviderName => "fixture";
    public int TerraCallCount { get; private set; }
    public int SolCallCount { get; private set; }

    public Task<AnalysisModelResponse> CompleteJson(
        string model,
        string input,
        string schemaName,
        System.Text.Json.Nodes.JsonObject schema,
        CancellationToken cancellationToken)
    {
        var json = schemaName switch
        {
            "audiochoice_scan_events" => RespondToLuna(input),
            "audiochoice_violence_verification" => """{"candidates":[]}""",
            "audiochoice_scene_verification" => RespondToSceneVerification(model, input),
            _ => throw new InvalidOperationException($"Unexpected schema {schemaName}."),
        };
        return Task.FromResult(new AnalysisModelResponse(json));
    }

    /// <summary>
    /// Luna proposes the "knowing smile" passage as a real candidate (needing a genuine,
    /// non-safety-net Terra rejection to prove the rejection-escalation rule applies to an
    /// ordinary Luna-proposed candidate too, not only a keyword-safety-net seed) and nothing
    /// at all for the "bit down as she moaned" passage (where only the keyword safety net
    /// produces a candidate). Single sexual_explicit_acts label, not the old
    /// implied-activity/complete-scene pairing -- the real three-category schema's enum no
    /// longer permits either legacy label at all.
    /// </summary>
    private static string RespondToLuna(string input)
    {
        if (input.Contains("knowing smile", StringComparison.Ordinal))
        {
            return """
            {"events":[
              {"label":"sexual_explicit_acts","startTime":10,"endTime":20,"confidence":0.8,
               "safeDescription":"A sustained intimate encounter","profanityWord":null,
               "quote":"knowing smile"}
            ]}
            """;
        }
        return """{"events":[]}""";
    }

    /// <summary>
    /// Terra always rejects outright (accepted=false, needsEscalation=false) regardless of
    /// which candidate it is reviewing -- the test's whole point is to isolate what happens
    /// to a Terra "no" depending on whether Sol is later given a second opinion, not to
    /// exercise Terra's own decision logic.
    /// </summary>
    private string RespondToSceneVerification(string model, string input)
    {
        // The quote has to actually be locatable in whichever passage this call is
        // verifying (TryConfirmSceneBoundary rejects a scene outright if it cannot find the
        // quote in the transcript's own words), and this fixture serves two different
        // passages depending on which test constructed it, so the quote returned has to
        // match whichever one is actually in this call's input.
        // The claimed endTime has to reach past SceneEventPostProcessor's own
        // MinimumCompleteSceneSeconds floor (15s) once the quote's confirmed start is
        // snapped against the transcript's real words, or a correctly-accepted scene is
        // discarded for being too short -- a real, unrelated floor, not a bug in whatever
        // this fixture's test is actually exercising.
        var quote = input.Contains("knowing smile", StringComparison.Ordinal)
            ? "knowing smile"
            : "bit down as she moaned";

        if (model == "gpt-5.6-sol")
        {
            SolCallCount += 1;
            var candidateKey = ExtractCandidateKey(input);
            return $$"""
            {"candidates":[
              {"candidateKey":"{{candidateKey}}","accepted":true,"needsEscalation":false,
               "directSexualActEvidence":true,"sustainedBeyondKissing":true,
               "nonconsensualEvidence":false,"startTime":10,"endTime":27,"confidence":0.9,
               "safeDescription":"Sustained consensual sexual activity",
               "quote":"{{quote}}"}
            ]}
            """;
        }

        TerraCallCount += 1;
        var terraCandidateKey = ExtractCandidateKey(input);
        return $$"""
        {"candidates":[
          {"candidateKey":"{{terraCandidateKey}}","accepted":false,"needsEscalation":false,
           "directSexualActEvidence":false,"sustainedBeyondKissing":false,
           "nonconsensualEvidence":false,"startTime":10,"endTime":27,"confidence":0.3,
           "safeDescription":"Rejected","quote":""}
        ]}
        """;
    }

    private static string ExtractCandidateKey(string input)
    {
        var candidateKeyStart = input.IndexOf("\"candidateKey\":\"", StringComparison.Ordinal);
        if (candidateKeyStart < 0) return "unknown";
        var valueStart = candidateKeyStart + "\"candidateKey\":\"".Length;
        var valueEnd = input.IndexOf('"', valueStart);
        return valueEnd > valueStart ? input[valueStart..valueEnd] : "unknown";
    }
}

/// <summary>
/// Luna always returns no events at all (so a candidate can only ever come from the keyword
/// safety net), and Terra/Sol always reject the resulting scene claim outright with
/// directSexualActEvidence=false -- exercising the keyword-safety-net fallback path rather
/// than the majority-vote override <see cref="SolSecondOpinionFixtureModelClient"/> makes for
/// its own, differently-shaped test.
/// </summary>
sealed class KeywordSafetyNetRejectedFixtureModelClient : IAnalysisModelClient
{
    public string ProviderName => "fixture";

    public Task<AnalysisModelResponse> CompleteJson(
        string model,
        string input,
        string schemaName,
        System.Text.Json.Nodes.JsonObject schema,
        CancellationToken cancellationToken)
    {
        var json = schemaName switch
        {
            "audiochoice_scan_events" => """{"events":[]}""",
            "audiochoice_violence_verification" => """{"candidates":[]}""",
            "audiochoice_scene_verification" => RespondToSceneVerification(input),
            _ => throw new InvalidOperationException($"Unexpected schema {schemaName}."),
        };
        return Task.FromResult(new AnalysisModelResponse(json));
    }

    private static string RespondToSceneVerification(string input)
    {
        var candidateKeyStart = input.IndexOf("\"candidateKey\":\"", StringComparison.Ordinal);
        var candidateKey = "unknown";
        if (candidateKeyStart >= 0)
        {
            var valueStart = candidateKeyStart + "\"candidateKey\":\"".Length;
            var valueEnd = input.IndexOf('"', valueStart);
            if (valueEnd > valueStart) candidateKey = input[valueStart..valueEnd];
        }
        return $$"""
        {"candidates":[
          {"candidateKey":"{{candidateKey}}","accepted":false,"needsEscalation":false,
           "directSexualActEvidence":false,"sustainedBeyondKissing":false,
           "nonconsensualEvidence":false,"startTime":10,"endTime":13,"confidence":0.4,
           "safeDescription":"Rejected","quote":""}
        ]}
        """;
    }
}

sealed class FakeAudioChunker : IAudioChunker
{
    public async IAsyncEnumerable<AudioChunk> CreateChunks(
        string audioFilePath,
        [System.Runtime.CompilerServices.EnumeratorCancellation]
        CancellationToken cancellationToken)
    {
        await Task.CompletedTask;
        yield return new AudioChunk("chunk", 10, 20);
    }
}

/// <summary>
/// Exercises the pre-materialized path (<c>ScanPipeline.ProcessMaterialized</c>), which is
/// what production actually runs. Two chunks so the offset applied to the second one's
/// words is not indistinguishable from a bug that only shifts the first chunk correctly.
/// </summary>
sealed class TwoChunkMaterializedAudioChunker : IAudioChunker, IPreMaterializedAudioChunker
{
    public IAsyncEnumerable<AudioChunk> CreateChunks(
        string audioFilePath, CancellationToken cancellationToken) =>
        throw new NotSupportedException("This fake only exercises the materialized path.");

    public Task<IReadOnlyList<AudioChunk>> Materialize(
        string audioFilePath, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<AudioChunk>>(
            [new AudioChunk("chunk-0", 0, 600), new AudioChunk("chunk-1", 600, 1200)]);
}

sealed class ChunkRelativeTranscriptionProvider : ITranscriptionProvider
{
    public string ModelName => "chunk-relative-fake";

    // Whisper reports word timings relative to the chunk it was handed, always starting near
    // zero regardless of where that chunk sits in the audiobook. Real transcription behaves
    // exactly the same way; this fake exists to make that shape reproducible in a test.
    public Task<IReadOnlyList<TranscriptSegment>> Transcribe(
        AudioChunk chunk, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<TranscriptSegment>>(
            [new TranscriptSegment(1, 2, "word", [new TranscriptWord("word", 1, 2)])]);
}

/// <summary>Returns one fixed JSON body for every request, for testing an HttpClient-based provider without a real network call.</summary>
sealed class FakeHttpMessageHandler(string responseJson) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken) =>
        Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
        {
            Content = new StringContent(responseJson, System.Text.Encoding.UTF8, "application/json")
        });
}

sealed class FakeTranscriptionProvider : ITranscriptionProvider
{
    public string ModelName => "fake-transcriber";

    public Task<IReadOnlyList<TranscriptSegment>> Transcribe(
        AudioChunk chunk,
        CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<TranscriptSegment>>(
            [new TranscriptSegment(0, 5, "test", [new TranscriptWord("test", 0, 5)])]);
}

/// <summary>
/// Records the wall-clock window of every call it receives, which is what proves two
/// chunks actually ran at the same time rather than merely being scheduled without error.
/// </summary>
sealed class TimestampingFakeProvider(TimeSpan delay) : ITranscriptionProvider
{
    private readonly System.Collections.Concurrent.ConcurrentQueue<(DateTime Start, DateTime End)> _calls = new();
    public string ModelName => "timestamping-test-model";
    public IReadOnlyList<(DateTime Start, DateTime End)> Calls => _calls.ToArray();

    public async Task<IReadOnlyList<TranscriptSegment>> Transcribe(
        AudioChunk chunk, CancellationToken cancellationToken)
    {
        var start = DateTime.UtcNow;
        await Task.Delay(delay, cancellationToken);
        _calls.Enqueue((start, DateTime.UtcNow));
        return [new TranscriptSegment(0, 1, chunk.FilePath)];
    }
}

sealed class SchedulerFakeProvider : ITranscriptionProvider
{
    private readonly bool _failFirst;
    private int _calls;
    public SchedulerFakeProvider(bool failFirst = false) => _failFirst = failFirst;
    public string ModelName => "scheduler-test-model";
    public async Task<IReadOnlyList<TranscriptSegment>> Transcribe(AudioChunk chunk, CancellationToken cancellationToken)
    {
        await Task.Delay(10, cancellationToken);
        if (_failFirst && Interlocked.Increment(ref _calls) == 1)
            throw new HttpRequestException("transient test failure");
        return [new TranscriptSegment(0, 1, chunk.FilePath)];
    }
}

sealed class FakeAnalysisProvider : IContentAnalysisProvider
{
    public string ScannerVersion => "contract-test";

    public Task<IReadOnlyList<ScanEvent>> Analyze(
        IReadOnlyList<TranscriptSegment> segments,
        Action<double>? reportProgress,
        CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<ScanEvent>>([]);
}

/// <summary>
/// A transcript store that actually keys by fingerprint, which is what resolution
/// tests need: CapturingTranscriptStore returns the same transcript for every
/// fingerprint and so cannot tell a hit from a miss.
/// </summary>
sealed class KeyedTranscriptStore : IPrivateTranscriptStore
{
    private readonly Dictionary<string, PrivateTranscript> _byFingerprint = [];

    public Task<PrivateTranscript?> Load(
        BookFingerprint fingerprint,
        CancellationToken cancellationToken) =>
        Task.FromResult(_byFingerprint.GetValueOrDefault(
            InMemoryScanCatalog.FingerprintKey(fingerprint)));

    public Task Save(
        BookFingerprint fingerprint,
        PrivateTranscript transcript,
        CancellationToken cancellationToken)
    {
        _byFingerprint[InMemoryScanCatalog.FingerprintKey(fingerprint)] = transcript;
        return Task.CompletedTask;
    }
}

sealed class CapturingTranscriptStore(PrivateTranscript? initial = null) : IPrivateTranscriptStore
{
    public PrivateTranscript? Transcript { get; private set; } = initial;
    public int SaveCount { get; private set; }

    public Task<PrivateTranscript?> Load(
        BookFingerprint fingerprint,
        CancellationToken cancellationToken) => Task.FromResult(Transcript);

    public Task Save(
        BookFingerprint fingerprint,
        PrivateTranscript transcript,
        CancellationToken cancellationToken)
    {
        SaveCount += 1;
        Transcript = transcript;
        return Task.CompletedTask;
    }
}

sealed class FakeProcessRunner(double duration) : IProcessRunner
{
    public Task<ProcessExecutionResult> Run(
        string executable,
        IReadOnlyList<string> arguments,
        CancellationToken cancellationToken)
    {
        if (executable == "ffprobe")
        {
            return Task.FromResult(
                new ProcessExecutionResult(
                    0,
                    duration.ToString(
                        System.Globalization.CultureInfo.InvariantCulture),
                    string.Empty));
        }

        File.WriteAllBytes(arguments[^1], [0]);

        return Task.FromResult(
            new ProcessExecutionResult(0, string.Empty, string.Empty));
    }
}

/// <summary>
/// Routes each request through a caller-supplied function rather than one fixed body, so a
/// single test can return different responses across successive retry attempts (the
/// single-string <see cref="FakeHttpMessageHandler"/> above can only ever return one answer).
/// </summary>
sealed class FakeRoutedHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> respond)
    : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken) =>
        Task.FromResult(respond(request));
}
