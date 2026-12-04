using System.Reflection;
using System.Text;
using Plexon.Tests.Fake;

namespace Plexon.Tests;

public class ErrorTests
{
    internal const string CompanyKey = "plx_c_test";
    internal const string UserKey = "plx_u_test";

    // Go's TestErrorsBeforeTheStream, through a plain route.
    [Fact]
    public async Task ErrorsBeforeTheStream()
    {
        using var fs = new FakeServer();
        fs.On("GET /api/v1/balance",
            FakeServer.Error(402, "credits_exhausted", "Your credits and the company pool cannot pay for this call."),
            FakeServer.Error(429, "processing_failed", "The model is busy.", "Retry-After: 20"),
            FakeServer.Json(429, """{"error":"daily_limit_exceeded","message":"Three pictures failed today.","code":429,"window":"24h","resets_at":"2026-11-29T00:00:00Z"}"""),
            FakeServer.Text(502, "bad gateway"));
        using var c = fs.NewClient(CompanyKey);
        var acct = c.Account("a");

        var e = await Assert.ThrowsAsync<PlexonException>(() => acct.GetBalanceAsync());
        Assert.Equal(ErrorKey.CreditsExhausted, e.Key);
        Assert.Equal(402, e.Status);
        Assert.False(e.InStream);
        Assert.False(e.Retryable);
        Assert.Equal("Your credits and the company pool cannot pay for this call.", e.Message);
        Assert.Equal("plexon: credits_exhausted (402): Your credits and the company pool cannot pay for this call.", e.Summary);

        e = await Assert.ThrowsAsync<PlexonException>(() => acct.GetBalanceAsync());
        Assert.Equal(ErrorKey.ProcessingFailed, e.Key);
        Assert.Equal(TimeSpan.FromSeconds(20), e.RetryAfter);
        Assert.True(e.Retryable);

        e = await Assert.ThrowsAsync<PlexonException>(() => acct.GetBalanceAsync());
        Assert.Equal(ErrorKey.DailyLimitExceeded, e.Key);
        Assert.Equal("24h", e.Window);
        Assert.Equal(new DateTimeOffset(2026, 11, 29, 0, 0, 0, TimeSpan.Zero), e.ResetsAt);
        Assert.False(e.Retryable);

        e = await Assert.ThrowsAsync<PlexonException>(() => acct.GetBalanceAsync());
        Assert.Equal(502, e.Status);
        Assert.Equal("", e.Key);
        Assert.Equal("bad gateway", e.Message);
        Assert.Equal("plexon: error (502): bad gateway", e.Summary);
    }

    [Fact]
    public async Task BodyRetryAfterBeatsTheHeader()
    {
        using var fs = new FakeServer();
        fs.On("GET /api/v1/balance",
            FakeServer.Json(429, """{"error":"rate_limited","message":"Slow down.","retry_after":3}""", "Retry-After: 20"),
            FakeServer.Json(503, """{"error":"server_restarting","message":"Back soon.","retry_after":0}""", "Retry-After: 7"),
            FakeServer.Json(503, """{"error":"server_restarting","message":"Back soon."}""", "Retry-After: soon"));
        using var c = fs.NewClient(CompanyKey);

        var e = await Assert.ThrowsAsync<PlexonException>(() => c.Account("a").GetBalanceAsync());
        Assert.Equal(TimeSpan.FromSeconds(3), e.RetryAfter);
        e = await Assert.ThrowsAsync<PlexonException>(() => c.Account("a").GetBalanceAsync());
        Assert.Equal(TimeSpan.FromSeconds(7), e.RetryAfter);
        e = await Assert.ThrowsAsync<PlexonException>(() => c.Account("a").GetBalanceAsync());
        Assert.Equal(TimeSpan.Zero, e.RetryAfter);
    }

    [Fact]
    public async Task JsonRpcErrorObjectKeepsItsCode()
    {
        using var fs = new FakeServer();
        fs.On("GET /api/v1/balance",
            FakeServer.Json(400, """{"jsonrpc":"2.0","id":1,"error":{"code":-32601,"message":"Method not found"}}"""),
            FakeServer.Json(400, """{"message":"no key here","code":400}"""),
            FakeServer.Json(400, """[1,2]"""));
        using var c = fs.NewClient(CompanyKey);

        var e = await Assert.ThrowsAsync<PlexonException>(() => c.Account("a").GetBalanceAsync());
        Assert.Equal(-32601, e.RpcCode);
        Assert.Equal("", e.Key);
        Assert.Equal("Method not found", e.Message);
        Assert.Equal("plexon: tools error -32601 (400): Method not found", e.Summary);
        Assert.False(e.Retryable);

        // A JSON body with no error field is kept whole as the message.
        e = await Assert.ThrowsAsync<PlexonException>(() => c.Account("a").GetBalanceAsync());
        Assert.Equal("", e.Key);
        Assert.Equal("""{"message":"no key here","code":400}""", e.Message);

        e = await Assert.ThrowsAsync<PlexonException>(() => c.Account("a").GetBalanceAsync());
        Assert.Equal("[1,2]", e.Message);
    }

    [Fact]
    public async Task ErrorBodyCarriesPromptLimitsAndUncounted()
    {
        using var fs = new FakeServer();
        fs.On("GET /api/v1/balance", FakeServer.ErrorWith(400, "prompt_too_long", "Too long.", """{"limit":4000,"count":5120,"uncounted":true}"""));
        using var c = fs.NewClient(CompanyKey);
        var e = await Assert.ThrowsAsync<PlexonException>(() => c.Account("a").GetBalanceAsync());
        Assert.Equal(ErrorKey.PromptTooLong, e.Key);
        Assert.Equal(4000, e.Limit);
        Assert.Equal(5120, e.Count);
        Assert.True(e.Uncounted);
        Assert.Null(e.ResetsAt);
        Assert.Equal("", e.CompanyLimit);
    }

    // Go's TestCompanyLimitRefusalDecodes, through a plain route.
    [Fact]
    public async Task CompanyLimitRefusalDecodes()
    {
        using var fs = new FakeServer();
        const string member = "You have used the credits Acme set for you this month. They start again on 1 December. Ask your company admin if you need more.";
        fs.On("GET /api/v1/balance",
            FakeServer.ErrorWith(402, "credits_exhausted", member, """{"company_limit":"member","resets_at":"2026-12-01T00:00:00Z"}"""),
            FakeServer.ErrorWith(402, "credits_exhausted", "Acme has not turned on its credits for the desktop app. Ask your company admin.", """{"company_limit":"off"}"""),
            FakeServer.ErrorWith(402, "credits_exhausted", "Acme has used its credits for the desktop app this month.", """{"company_limit":"share","resets_at":"2026-12-01T00:00:00Z","limit":4000}"""),
            FakeServer.Error(402, "credits_exhausted", "Your credits are used up."));
        using var c = fs.NewClient(UserKey);
        var december = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

        (string Limit, DateTimeOffset? Resets, int N)[] wants =
        [
            (CompanyLimit.Member, december, 0),
            (CompanyLimit.Off, null, 0),
            (CompanyLimit.Share, december, 4000),
            ("", null, 0),
        ];
        foreach (var want in wants)
        {
            var e = await Assert.ThrowsAsync<PlexonException>(() => c.Self().GetBalanceAsync());
            Assert.Equal(ErrorKey.CreditsExhausted, e.Key);
            Assert.Equal(want.Limit, e.CompanyLimit);
            Assert.Equal(want.Resets, e.ResetsAt);
            Assert.Equal(want.N, e.Limit);
            Assert.Equal(402, e.Status);
            Assert.NotEqual("", e.Message);
        }
        Assert.Equal("member", CompanyLimit.Member);
        Assert.Equal("share", CompanyLimit.Share);
        Assert.Equal("off", CompanyLimit.Off);
    }

    [Fact]
    public void ErrorFromAStreamEvent()
    {
        var e = PlexonErrors.FromEvent(Encoding.UTF8.GetBytes(
            """{"type":"error","error":"The model stopped answering.","kind":"server_restarting","status":503,"retry_after":1,"is_done":true}"""));
        Assert.True(e.InStream);
        Assert.Equal(ErrorKey.ServerRestarting, e.Key);
        Assert.Equal(503, e.Status);
        Assert.Equal(TimeSpan.FromSeconds(1), e.RetryAfter);
        Assert.Equal("The model stopped answering.", e.Message);
        Assert.True(e.Retryable);

        // A refusal with no kind: the sentence alone.
        e = PlexonErrors.FromEvent(Encoding.UTF8.GetBytes("""{"type":"error","error":"The model refused the clip."}"""));
        Assert.Equal("", e.Key);
        Assert.Equal(0, e.Status);
        Assert.Equal("The model refused the clip.", e.Message);
        Assert.Equal("plexon: error: The model refused the clip.", e.Summary);

        e = PlexonErrors.FromEvent(Encoding.UTF8.GetBytes("not json"));
        Assert.True(e.InStream);
        Assert.Equal("not json", e.Message);
    }

    [Fact]
    public void RetryableFollowsTheKey()
    {
        string[] retryable =
        [
            ErrorKey.ServerRestarting, ErrorKey.RateLimited, ErrorKey.CreditsInUse, ErrorKey.ProcessingFailed,
            ErrorKey.SummarizerFailed, ErrorKey.InternalError, ErrorKey.InternalErrorSpaced, ErrorKey.GenerationFailed,
            ErrorKey.ImageFailed, ErrorKey.ImageBusy, ErrorKey.VideoFailed, ErrorKey.VideoBusy, ErrorKey.MusicFailed,
            ErrorKey.TtsFailed, ErrorKey.TranscribeFailed, ErrorKey.CreditsUnavailable, ErrorKey.KnowledgeBusy,
            ErrorKey.KnowledgeUploadTimeout, ErrorKey.OpenAiUnreachable,
        ];
        foreach (var k in AllKeys())
        {
            Assert.Equal(retryable.Contains(k), new PlexonException(400, k, "x").Retryable);
        }
        // A hosted tool that failed on the server answers 200 with a protocol error.
        Assert.True(new PlexonException(200, "", "x") { RpcCode = -32000 }.Retryable);
        Assert.False(new PlexonException(400, "", "x") { RpcCode = -32000 }.Retryable);
    }

    /// <summary>The ErrorKey constants of plexon-go's errors.go, name and value, in its order.</summary>
    private static readonly (string Name, string Value)[] GoKeys =
    [
        ("KeyUnauthorized", "unauthorized"),
        ("KeyAccessKeyInvalid", "access_key_invalid"),
        ("KeyHandleRequired", "handle_required"),
        ("KeyInvalidCursor", "invalid_cursor"),
        ("KeyInvalidRange", "invalid_range"),
        ("KeyInvalidCustomer", "invalid_customer"),
        ("KeyInvalidHandle", "invalid_handle"),
        ("KeyPaygNotEnabled", "payg_not_enabled"),
        ("KeyAccountDisabled", "account_disabled"),
        ("KeyAccountLeftCompany", "account_left_company"),
        ("KeyCannotManageKeys", "key_cannot_manage_keys"),
        ("KeyCannotSetPassword", "key_cannot_set_password"),
        ("KeyAccessKeyPlan", "access_key_plan"),
        ("KeyAccessKeyScope", "access_key_scope"),
        ("KeyFeatureNotIncluded", "feature_not_included"),
        ("KeyInvalidRequest", "invalid_request"),
        ("KeyInvalidAmount", "invalid_amount"),
        ("KeyNoteTooLong", "note_too_long"),
        ("KeyInvalidGroup", "invalid_group"),
        ("KeyWeakPassword", "weak_password"),
        ("KeyValidationError", "validation_error"),
        ("KeyResponseFormatUnsupported", "response_format_unsupported"),
        ("KeyPromptTooLong", "prompt_too_long"),
        ("KeyProviderRejected", "provider_rejected"),
        ("KeyVoiceUnavailable", "voice_unavailable"),
        ("KeyCompanyBalanceInsufficient", "company_balance_insufficient"),
        ("KeyCreditsExhausted", "credits_exhausted"),
        ("KeyAccountNotFound", "account_not_found"),
        ("KeyGroupNotFound", "group_not_found"),
        ("KeyContextWindowExceeded", "context_window_exceeded"),
        ("KeyRequestTooLarge", "request_too_large"),
        ("KeyMethodNotAllowed", "method_not_allowed"),
        ("KeyImageReferencesUnavailable", "image_references_unavailable"),
        ("KeyNotFound", "not found"),
        ("KeyEmailTaken", "email_taken"),
        ("KeyHandleTaken", "handle_taken"),
        ("KeyNotPayg", "not_payg"),
        ("KeyIdempotencyKeyReused", "idempotency_key_reused"),
        ("KeyCreditsInUse", "credits_in_use"),
        ("KeyRateLimited", "rate_limited"),
        ("KeyDailyLimitExceeded", "daily_limit_exceeded"),
        ("KeyInternalError", "internal_error"),
        ("KeyInternalErrorSpaced", "internal error"),
        ("KeyProcessingFailed", "processing_failed"),
        ("KeySummarizerFailed", "api_error_summarizer"),
        ("KeyModelUnavailable", "model_unavailable"),
        ("KeyClinicalModelNotEnabled", "clinical_model_not_enabled"),
        ("KeyGenerationFailed", "generation_failed"),
        ("KeyImageFailed", "image_failed"),
        ("KeyImageBusy", "image_busy"),
        ("KeyImageOutcomeUnknown", "image_outcome_unknown"),
        ("KeyVideoFailed", "video_failed"),
        ("KeyVideoBusy", "video_busy"),
        ("KeyVideoOutcomeUnknown", "video_outcome_unknown"),
        ("KeyMusicFailed", "music_failed"),
        ("KeyTTSFailed", "tts_failed"),
        ("KeyTranscribeFailed", "transcribe_failed"),
        ("KeyCreditsUnavailable", "credits_unavailable"),
        ("KeyServerRestarting", "server_restarting"),
        ("KeyKnowledgeStoreNotFound", "knowledge_store_not_found"),
        ("KeyKnowledgeDocumentNotFound", "knowledge_document_not_found"),
        ("KeyKnowledgeSlugTaken", "knowledge_slug_taken"),
        ("KeyKnowledgeFileTooLarge", "knowledge_file_too_large"),
        ("KeyKnowledgeQuotaExceeded", "knowledge_quota_exceeded"),
        ("KeyKnowledgeStoreTooLarge", "knowledge_store_too_large"),
        ("KeyKnowledgeFormatUnsupported", "knowledge_format_unsupported"),
        ("KeyKnowledgeFileUnreadable", "knowledge_file_unreadable"),
        ("KeyKnowledgeFileNotUTF8", "knowledge_file_not_utf8"),
        ("KeyKnowledgeFileScanned", "knowledge_file_scanned"),
        ("KeyKnowledgeUploadTimeout", "knowledge_upload_timeout"),
        ("KeyKnowledgeBusy", "knowledge_busy"),
        ("KeyKnowledgeUnavailable", "knowledge_unavailable"),
        ("KeyOpenAIKeyRefused", "openai_key_refused"),
        ("KeyOpenAIVectorStoreNotFound", "openai_vector_store_not_found"),
        ("KeyOpenAIUnreachable", "openai_unreachable"),
    ];

    // Every constant of ErrorKey, by name and value, is Go's, and nothing more.
    [Fact]
    public void ErrorKeyHoldsEveryKeyOfTheGoLibrary()
    {
        // Case-insensitive names: Go's KeyTTSFailed is C#'s TtsFailed.
        var fields = typeof(ErrorKey).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral)
            .ToDictionary(f => f.Name, f => (string)f.GetRawConstantValue()!, StringComparer.OrdinalIgnoreCase);
        Assert.Equal(75, GoKeys.Length);
        foreach (var (name, value) in GoKeys)
        {
            var cs = name["Key".Length..];
            Assert.True(fields.TryGetValue(cs, out var got), $"ErrorKey has no {cs} (Go's {name})");
            Assert.Equal(value, got);
        }
        Assert.Equal(GoKeys.Length, fields.Count);
        Assert.Equal(fields.Count, fields.Values.Distinct().Count());
    }

    [Fact]
    public void ClinicalModelNotEnabledIsNotRetryable() =>
        Assert.False(new PlexonException(403, "clinical_model_not_enabled", "The model plexon-1.0-clinical is not turned on for this company.").Retryable);

    [Fact]
    public void StreamExceptionsAreIOExceptions()
    {
        var inner = new IOException("reset");
        var cut = new PlexonStreamCutException(inner);
        Assert.IsAssignableFrom<PlexonStreamException>(cut);
        Assert.IsAssignableFrom<IOException>(cut);
        Assert.Same(inner, cut.InnerException);
        Assert.IsAssignableFrom<PlexonStreamException>(new PlexonIdleTimeoutException());
    }

    private static List<string> AllKeys() =>
        [.. typeof(ErrorKey).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral)
            .Select(f => (string)f.GetRawConstantValue()!)];
}
