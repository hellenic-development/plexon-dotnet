using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Plexon;

/// <summary>
/// The stable names of failures: the <c>error</c> field of an error body, or the <c>kind</c> of an
/// error event on a stream. Branch on them, never on the status or the message:
/// <c>catch (PlexonException e) when (e.Key == ErrorKey.CreditsExhausted)</c>.
/// </summary>
public static class ErrorKey
{
    /// <summary>The request has no <c>Authorization: Bearer</c> header.</summary>
    public const string Unauthorized = "unauthorized";

    /// <summary>The key is unknown or revoked, used on a route it cannot reach, or its account is disabled.</summary>
    public const string AccessKeyInvalid = "access_key_invalid";

    /// <summary>A company key on the model API with no <c>X-Plexon-Handle</c> header.</summary>
    public const string HandleRequired = "handle_required";

    /// <summary>A <c>cursor</c> the server did not give out, or one changed on the way.</summary>
    public const string InvalidCursor = "invalid_cursor";

    /// <summary>A <c>from</c> or <c>to</c> that is not an RFC 3339 time, or a <c>from</c> not before <c>to</c>.</summary>
    public const string InvalidRange = "invalid_range";

    /// <summary>A customer id outside the shape of a handle.</summary>
    public const string InvalidCustomer = "invalid_customer";

    /// <summary>A handle that is empty, over 128 characters, or holds a character a handle cannot have.</summary>
    public const string InvalidHandle = "invalid_handle";

    /// <summary>Pay as you go is not on for your company.</summary>
    public const string PaygNotEnabled = "payg_not_enabled";

    /// <summary>A call names the clinical model and it is not on for your company (403). Nothing is charged.</summary>
    public const string ClinicalModelNotEnabled = "clinical_model_not_enabled";

    /// <summary>A company key's call for an account that is disabled.</summary>
    public const string AccountDisabled = "account_disabled";

    /// <summary>A company key's call with a handle whose account is no longer in your company.</summary>
    public const string AccountLeftCompany = "account_left_company";

    /// <summary>A company key on a key or card route.</summary>
    public const string CannotManageKeys = "key_cannot_manage_keys";

    /// <summary>A company key sent a password when it created an account.</summary>
    public const string CannotSetPassword = "key_cannot_set_password";

    /// <summary>The account is not on pay as you go, or also holds a subscription.</summary>
    public const string AccessKeyPlan = "access_key_plan";

    /// <summary>A key on a route keys cannot call.</summary>
    public const string AccessKeyScope = "access_key_scope";

    /// <summary>This kind of call is not offered on pay as you go right now.</summary>
    public const string FeatureNotIncluded = "feature_not_included";

    /// <summary>The body is not the JSON the route takes, or is too large.</summary>
    public const string InvalidRequest = "invalid_request";

    /// <summary>An amount that is missing, zero, negative, has three decimals, or is out of range.</summary>
    public const string InvalidAmount = "invalid_amount";

    /// <summary>A note over 500 characters.</summary>
    public const string NoteTooLong = "note_too_long";

    /// <summary>A group id that is not one of your company's user groups.</summary>
    public const string InvalidGroup = "invalid_group";

    /// <summary>The password does not meet the password rules.</summary>
    public const string WeakPassword = "weak_password";

    /// <summary>A model request the route cannot take, such as a chat body with no messages. Read the message.</summary>
    public const string ValidationError = "validation_error";

    /// <summary>
    /// A chat call with a response format the model behind it cannot follow, alone or beside your
    /// tools (400). It is refused before anything is spent: send the call without the format, or
    /// without the tools when the message says so.
    /// </summary>
    public const string ResponseFormatUnsupported = "response_format_unsupported";

    /// <summary>A clip's prompt is over its limit. <see cref="PlexonException.Limit"/> and <see cref="PlexonException.Count"/> say by how much.</summary>
    public const string PromptTooLong = "prompt_too_long";

    /// <summary>The model refused the chat request as it was sent.</summary>
    public const string ProviderRejected = "provider_rejected";

    /// <summary>A song asked for the account's own voice, and the account has none.</summary>
    public const string VoiceUnavailable = "voice_unavailable";

    /// <summary>The company reserve cannot cover a move; nothing moved.</summary>
    public const string CompanyBalanceInsufficient = "company_balance_insufficient";

    /// <summary>The account's credits and the pool cannot pay for the call, or a company limit stopped it.</summary>
    public const string CreditsExhausted = "credits_exhausted";

    /// <summary>A read with a handle nobody has used; nothing was created.</summary>
    public const string AccountNotFound = "account_not_found";

    /// <summary>An <c>X-Plexon-Group</c> that is not one of your company's user groups; nothing was charged.</summary>
    public const string GroupNotFound = "group_not_found";

    /// <summary>The conversation is longer than the model can read at once.</summary>
    public const string ContextWindowExceeded = "context_window_exceeded";

    /// <summary>A body to the hosted tools route over 256 KB.</summary>
    public const string RequestTooLarge = "request_too_large";

    /// <summary>A method the route does not take, such as a GET to the hosted tools route.</summary>
    public const string MethodNotAllowed = "method_not_allowed";

    /// <summary>Reference pictures cannot be used right now; no picture was made.</summary>
    public const string ImageReferencesUnavailable = "image_references_unavailable";

    /// <summary>The account or key is not in your company, does not exist, or is not on pay as you go. It has a space, not an underscore.</summary>
    public const string NotFound = "not found";

    /// <summary>An account with that email address exists.</summary>
    public const string EmailTaken = "email_taken";

    /// <summary>The handle already names an account in your company.</summary>
    public const string HandleTaken = "handle_taken";

    /// <summary>A top-up of a member who is not on pay as you go.</summary>
    public const string NotPayg = "not_payg";

    /// <summary>The <c>Idempotency-Key</c> was used for a different move.</summary>
    public const string IdempotencyKeyReused = "idempotency_key_reused";

    /// <summary>The account's credits, or the pool, are held by calls still running.</summary>
    public const string CreditsInUse = "credits_in_use";

    /// <summary>Too many calls at once to the hosted tools route. <see cref="PlexonException.RetryAfter"/> says when to send again.</summary>
    public const string RateLimited = "rate_limited";

    /// <summary>A daily limit was reached. <see cref="PlexonException.ResetsAt"/> says when it opens again.</summary>
    public const string DailyLimitExceeded = "daily_limit_exceeded";

    /// <summary>The server could not finish.</summary>
    public const string InternalError = "internal_error";

    /// <summary>The server could not finish: the same as <see cref="InternalError"/>, spelled with a space.</summary>
    public const string InternalErrorSpaced = "internal error";

    /// <summary>The chat model failed or is busy.</summary>
    public const string ProcessingFailed = "processing_failed";

    /// <summary>A summarizer call failed.</summary>
    public const string SummarizerFailed = "api_error_summarizer";

    /// <summary>The chat model cannot serve, and waiting will not change that. Do not retry; write to Plexon.</summary>
    public const string ModelUnavailable = "model_unavailable";

    /// <summary>A chat call with the picture model could not make the picture.</summary>
    public const string GenerationFailed = "generation_failed";

    /// <summary>The picture route cannot make pictures right now.</summary>
    public const string ImageFailed = "image_failed";

    /// <summary>Too many pictures at once, or pictures are not available for a while; nothing was made.</summary>
    public const string ImageBusy = "image_busy";

    /// <summary>A picture request reached the model and no answer came back.</summary>
    public const string ImageOutcomeUnknown = "image_outcome_unknown";

    /// <summary>The clip route cannot make clips right now.</summary>
    public const string VideoFailed = "video_failed";

    /// <summary>Clips cannot be made right now; nothing was made.</summary>
    public const string VideoBusy = "video_busy";

    /// <summary>A clip may have been started and its result did not come back.</summary>
    public const string VideoOutcomeUnknown = "video_outcome_unknown";

    /// <summary>The song route cannot make songs right now.</summary>
    public const string MusicFailed = "music_failed";

    /// <summary>The speech could not be made.</summary>
    public const string TtsFailed = "tts_failed";

    /// <summary>The recording could not be turned into text.</summary>
    public const string TranscribeFailed = "transcribe_failed";

    /// <summary>The balance could not be read, or credits are not available on Plexon's side right now.</summary>
    public const string CreditsUnavailable = "credits_unavailable";

    /// <summary>The server is updating.</summary>
    public const string ServerRestarting = "server_restarting";

    // The keys of the knowledge store routes and the import from OpenAI.

    /// <summary>
    /// A store id that is not one of your company's stores. Another company's store reads the same.
    /// </summary>
    public const string KnowledgeStoreNotFound = "knowledge_store_not_found";

    /// <summary>A document id that is not in the store.</summary>
    public const string KnowledgeDocumentNotFound = "knowledge_document_not_found";

    /// <summary>A slug or an alias that another store of your company already uses.</summary>
    public const string KnowledgeSlugTaken = "knowledge_slug_taken";

    /// <summary>
    /// A file over one of the limits. <see cref="PlexonException.LimitName"/> names which:
    /// <c>bytes</c> is the size of the file itself and leaves nothing in the store; any other name
    /// is a limit of the reader, and <see cref="PlexonException.DocumentId"/> is then the failed
    /// document it left.
    /// </summary>
    public const string KnowledgeFileTooLarge = "knowledge_file_too_large";

    /// <summary>
    /// An upload when your company's storage is full. An import does not answer it: the limit ends
    /// the run with <see cref="OpenAiImportResult.Done"/> false and the reason as the last of its
    /// <see cref="OpenAiImportResult.Failed"/> entries.
    /// </summary>
    public const string KnowledgeQuotaExceeded = "knowledge_quota_exceeded";

    /// <summary>
    /// An upload this store cannot take: put it in another store. An import stops the same way as
    /// for the storage, with no exception.
    /// </summary>
    public const string KnowledgeStoreTooLarge = "knowledge_store_too_large";

    /// <summary>A file the server cannot place by its extension, its media type or its content.</summary>
    public const string KnowledgeFormatUnsupported = "knowledge_format_unsupported";

    /// <summary>
    /// A file the reader failed on. It leaves a failed document, named by
    /// <see cref="PlexonException.DocumentId"/>.
    /// </summary>
    public const string KnowledgeFileUnreadable = "knowledge_file_unreadable";

    /// <summary>Text that is not UTF-8 when no encoding was named. Send the file again with its encoding.</summary>
    public const string KnowledgeFileNotUtf8 = "knowledge_file_not_utf8";

    /// <summary>A PDF whose pages are images, with no text to read.</summary>
    public const string KnowledgeFileScanned = "knowledge_file_scanned";

    /// <summary>An upload whose body stopped arriving. Send it again.</summary>
    public const string KnowledgeUploadTimeout = "knowledge_upload_timeout";

    /// <summary>The server is reading other documents. Try again in a minute.</summary>
    public const string KnowledgeBusy = "knowledge_busy";

    /// <summary>The server has no knowledge stores. Trying again does not help.</summary>
    public const string KnowledgeUnavailable = "knowledge_unavailable";

    /// <summary>An import whose OpenAI key OpenAI refused.</summary>
    public const string OpenAiKeyRefused = "openai_key_refused";

    /// <summary>A vector store id OpenAI does not know for that key.</summary>
    public const string OpenAiVectorStoreNotFound = "openai_vector_store_not_found";

    /// <summary>OpenAI could not be reached. Try again.</summary>
    public const string OpenAiUnreachable = "openai_unreachable";
}

/// <summary>
/// Names the desktop access limit that stopped a call (<see cref="PlexonException.CompanyLimit"/>).
/// A refusal that arrives on a stream that is already open carries the sentence and no company
/// limit (<see cref="PlexonException.InStream"/> is then true).
/// </summary>
public static class CompanyLimit
{
    /// <summary>
    /// The person's own monthly amount: it stopped the call, either used up or with less left than
    /// the call needs.
    /// </summary>
    public const string Member = "member";

    /// <summary>
    /// The company's monthly share for the desktop app: it stopped the call, either used up or with
    /// less left than the call needs.
    /// </summary>
    public const string Share = "share";

    /// <summary>Desktop access turned off. It carries no <see cref="PlexonException.ResetsAt"/>.</summary>
    public const string Off = "off";
}

/// <summary>
/// A failure the server reported, either as an HTTP status with an error body or as an error event
/// on a stream that had already opened. <see cref="Exception.Message"/> is the server's sentence for
/// a developer; it is not written for an end user, so show your own words chosen by <see cref="Key"/>.
/// </summary>
public class PlexonException : Exception
{
    /// <summary>Makes an error with a status, a key and the server's sentence.</summary>
    public PlexonException(int status, string key, string message)
        : base(message)
    {
        Status = status;
        Key = key ?? "";
    }

    /// <summary>
    /// Makes an error with every member of <paramref name="other"/>: what a typed refusal of this
    /// library, such as <see cref="PlexonKnowledgeScannedException"/>, is made from. A member added
    /// to this class must be copied here too; a test fails when it is not.
    /// </summary>
    private protected PlexonException(PlexonException other)
        : this(other.Status, other.Key, other.Message)
    {
        RetryAfter = other.RetryAfter;
        ResetsAt = other.ResetsAt;
        Window = other.Window;
        Limit = other.Limit;
        Count = other.Count;
        CompanyLimit = other.CompanyLimit;
        Uncounted = other.Uncounted;
        RpcCode = other.RpcCode;
        InStream = other.InStream;
        DocumentId = other.DocumentId;
        LimitName = other.LimitName;
        Charged = other.Charged;
    }

    /// <summary>
    /// The HTTP status. On a stream it is the status the event carried, or 0 when it carried none.
    /// </summary>
    public int Status { get; init; }

    /// <summary>
    /// Names the failure (<see cref="ErrorKey"/>). It is empty for a stream error with no kind (a
    /// model that refused a clip, a song or a reading that failed) and for a protocol error of the
    /// hosted tools route.
    /// </summary>
    public string Key { get; init; }

    /// <summary>How long the server asked you to wait, when it said; zero otherwise.</summary>
    public TimeSpan RetryAfter { get; init; }

    /// <summary>
    /// Comes with a daily limit, and with a <see cref="CompanyLimit"/> of member or share (the start
    /// of next month). Null when the server did not say.
    /// </summary>
    public DateTimeOffset? ResetsAt { get; init; }

    /// <summary>The window of a daily limit, such as <c>24h</c>.</summary>
    public string Window { get; init; } = "";

    /// <summary>Comes with a prompt that is too long: the most it may hold.</summary>
    public int Limit { get; init; }

    /// <summary>Comes with a prompt that is too long: what it held.</summary>
    public int Count { get; init; }

    /// <summary>
    /// Comes with <see cref="ErrorKey.CreditsExhausted"/> when one of your company's desktop access
    /// limits stopped the call (<see cref="Plexon.CompanyLimit"/>), empty otherwise. Only a person's
    /// own use meets it: a call with a user key the person made themselves. A call with your company
    /// key never does, and neither does one with a user key your company made: the pool alone bounds
    /// those.
    /// </summary>
    public string CompanyLimit { get; init; } = "";

    /// <summary>Set on a clip whose outcome is unknown and was not counted against the day's limit.</summary>
    public bool Uncounted { get; init; }

    /// <summary>The JSON-RPC code of a protocol error from the hosted tools route, or 0.</summary>
    public int RpcCode { get; init; }

    /// <summary>
    /// True when the stream had opened before the failure. A paid call that failed this way may
    /// still have been charged; on a chat stream made with a key, <see cref="Charged"/> says whether
    /// it was.
    /// </summary>
    public bool InStream { get; init; }

    /// <summary>
    /// Comes with a refusal of a knowledge upload that left a failed document in the store: its id.
    /// It counts against your company's storage until a file with the same path and name replaces
    /// it, or <see cref="PlexonClient.DeleteKnowledgeDocumentAsync"/> deletes it by this id. Empty
    /// otherwise, and empty too when the store already held a ready reading of the same bytes under
    /// the same path and name, which the refusal left as it was.
    /// </summary>
    public string DocumentId { get; init; } = "";

    /// <summary>
    /// Comes with <see cref="ErrorKey.KnowledgeFileTooLarge"/> and names the limit the file is over,
    /// such as <c>bytes</c> or <c>archive_bytes</c>. It is a word, kept apart from
    /// <see cref="Limit"/>, which is a number. Empty otherwise.
    /// </summary>
    public string LimitName { get; init; } = "";

    /// <summary>
    /// Says whether anything was charged for a failed call. The server sends it on the failure of a
    /// chat or summary call made with a key that reached the models: on the failure body of a call
    /// that was not streamed, and on the error event of a chat stream alike. True: part of the failed
    /// call was charged, and the debit is in the account's history. On a stream, the metered event
    /// before the error event, when one came, gives what the part the last model had begun cost. An
    /// earlier step of the same turn, such as a web search step, can be charged with no metered event
    /// at all, so the account's history holds the whole charge. False: nothing was charged, so
    /// sending the turn again is paid once.
    /// Null: the server could not say, or it is older than this member, or a Plexon update cut the
    /// stream (<see cref="ErrorKey.ServerRestarting"/>, whose event never carries the member). Null is
    /// not false: a failed call whose charge is unknown may have cost something, so look for the
    /// debit in the account's history. The server's own refusals of a request before any model (a
    /// validation error, a credits refusal, a knowledge refusal, a model that is not turned on) carry
    /// no member, and nothing was charged for them. The member is still null there, never false. A
    /// credits refusal partway through a call carries the member when the server can say. When it
    /// cannot, it has none, like the refusal before any model, so a missing member never means that
    /// nothing was charged. The picture, clip, speech and song streams never carry it.
    /// </summary>
    public bool? Charged { get; init; }

    /// <summary>
    /// A one line summary such as <c>plexon: credits_exhausted (402): ...</c>, for logs.
    /// </summary>
    public string Summary
    {
        get
        {
            var b = new StringBuilder("plexon: ");
            if (Key.Length > 0)
            {
                b.Append(Key);
            }
            else if (RpcCode != 0)
            {
                b.Append(CultureInfo.InvariantCulture, $"tools error {RpcCode}");
            }
            else
            {
                b.Append("error");
            }
            if (Status != 0)
            {
                b.Append(CultureInfo.InvariantCulture, $" ({Status})");
            }
            if (Message.Length > 0)
            {
                b.Append(": ").Append(Message);
            }
            return b.ToString();
        }
    }

    /// <summary>
    /// Whether the same call may succeed later without any change on your side. The library never
    /// retries by itself: a paid model call takes no idempotency key, so decide with what you know
    /// about the call. An error that came before the stream opened usually charged nothing. On a chat
    /// call made with a key, streamed or not, <see cref="Charged"/> says whether it did, and null means
    /// the server could not say. A daily limit answers false: the call does succeed later, but only after
    /// <see cref="ResetsAt"/>, which is hours away.
    /// </summary>
    public bool Retryable
    {
        get
        {
            if (RpcCode != 0 && Status == 200)
            {
                // A hosted tool that failed on the server: send the call again shortly.
                return true;
            }
            return Key switch
            {
                ErrorKey.ServerRestarting or ErrorKey.RateLimited or ErrorKey.CreditsInUse or ErrorKey.ProcessingFailed
                    or ErrorKey.SummarizerFailed or ErrorKey.InternalError or ErrorKey.InternalErrorSpaced
                    or ErrorKey.GenerationFailed or ErrorKey.ImageFailed or ErrorKey.ImageBusy or ErrorKey.VideoFailed
                    or ErrorKey.VideoBusy or ErrorKey.MusicFailed or ErrorKey.TtsFailed or ErrorKey.TranscribeFailed
                    or ErrorKey.CreditsUnavailable or ErrorKey.KnowledgeBusy or ErrorKey.KnowledgeUploadTimeout
                    or ErrorKey.OpenAiUnreachable => true,
                _ => false,
            };
        }
    }
}

/// <summary>
/// A stream that stopped before it was complete. A paid call that stopped this way is still
/// finished and charged by the server; its cost is the debit in the account's history, which
/// <see cref="PlexonClient.GetAccountHistoryAsync"/> reads with the company key and
/// <see cref="Account.GetHistoryAsync"/> with the account's own user key.
/// </summary>
public class PlexonStreamException : IOException
{
    /// <summary>Makes a stream failure with a message and the transport's own exception, if any.</summary>
    protected PlexonStreamException(string message, Exception? innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// A stream that ended with neither its closing marker nor an error event: the connection was lost
/// on the way. The transport's exception, when there was one, is the <see cref="Exception.InnerException"/>.
/// </summary>
public sealed class PlexonStreamCutException : PlexonStreamException
{
    internal const string Text = "plexon: the stream ended before it was complete";

    /// <summary>Makes a cut with no transport exception: the input simply stopped.</summary>
    public PlexonStreamCutException()
        : base(Text, null)
    {
    }

    /// <summary>Makes a cut around the transport's exception.</summary>
    public PlexonStreamCutException(Exception? innerException)
        : base(innerException is null ? Text : Text + ": " + innerException.Message, innerException)
    {
    }
}

/// <summary>
/// A stream that stayed silent for longer than the client's idle timeout
/// (<see cref="PlexonClientOptions.IdleTimeout"/>). The same charging rule as a cut applies.
/// </summary>
public sealed class PlexonIdleTimeoutException : PlexonStreamException
{
    /// <summary>Makes an idle timeout.</summary>
    public PlexonIdleTimeoutException()
        : base("plexon: the stream went silent", null)
    {
    }
}

/// <summary>
/// A handle or a customer id outside the allowed shape: 1 to 128 characters of ASCII letters,
/// digits and <c>. _ - : @ +</c>. Thrown before any request is sent.
/// </summary>
public sealed class PlexonInvalidHandleException : ArgumentException
{
    internal PlexonInvalidHandleException(string what, string value, string paramName)
        : base($"plexon: {what} \"{Printable(value)}\" is not 1 to 128 characters of ASCII letters, digits and . _ - : @ +", paramName)
    {
    }

    // The value is shown so the mistake can be found, cut to 128 characters and with every
    // control character replaced, so a line break in it never starts a new line in a log.
    private static string Printable(string? value)
    {
        value ??= "";
        if (value.Length > 128)
        {
            value = value[..128];
        }
        return string.Create(value.Length, value, static (span, v) =>
        {
            for (var i = 0; i < v.Length; i++)
            {
                // U+0085 is a control character already; the two Unicode line breaks are not.
                span[i] = char.IsControl(v[i]) || v[i] is (char)0x2028 or (char)0x2029 ? '?' : v[i];
            }
        });
    }
}

/// <summary>
/// A call that needs the other kind of key: an account by handle with a user key, or
/// <see cref="PlexonClient.Self"/> with a company key. Thrown before any request is sent.
/// </summary>
public sealed class PlexonWrongKeyException : InvalidOperationException
{
    internal PlexonWrongKeyException(string message)
        : base("plexon: this call needs the other kind of key: " + message)
    {
    }
}

/// <summary>
/// One place where a JSON document does not match its schema.
/// <see cref="ToString"/> answers it as <c>&lt;path&gt;: &lt;message&gt;</c>, with the whole document
/// written <c>(root)</c>.
/// </summary>
public sealed record SchemaProblem
{
    /// <summary>The JSON Pointer of the place in the document, empty for the whole document.</summary>
    [JsonPropertyName("path")]
    public string Path { get; init; } = "";

    /// <summary>The schema keyword whose rule failed, empty when the text is not a JSON document at all.</summary>
    [JsonPropertyName("keyword")]
    public string Keyword { get; init; } = "";

    /// <summary>What is wrong, in plain words.</summary>
    [JsonPropertyName("message")]
    public string Message { get; init; } = "";

    /// <summary>Answers the problem as <c>&lt;path&gt;: &lt;message&gt;</c>, with the whole document written <c>(root)</c>.</summary>
    public override string ToString() => (Path.Length == 0 ? "(root)" : Path) + ": " + Message;
}

/// <summary>
/// A JSON document that does not match its schema. From a chat call it is thrown after the call was
/// served and charged, so <see cref="Response"/> still holds the answer, its usage and its charge:
/// yours to log, show or repair. It comes after the free mends failed and after every repair call
/// <see cref="ChatRequest.MaxRepairCalls"/> asked for missed too. It is not a
/// <see cref="PlexonException"/>, because the server did not refuse anything.
/// </summary>
public sealed class PlexonSchemaMismatchException : Exception
{
    /// <summary>The start of <see cref="Exception.Message"/>, before the problems.</summary>
    internal const string Text = "plexon: the JSON document does not match its schema";

    /// <summary>
    /// Builds a mismatch, for your own tests of a repair path. The library throws one itself after a
    /// check. The problems are copied, so a later change to <paramref name="problems"/> does not show.
    /// </summary>
    /// <param name="response">The answer that did not match, or null for a tool call's arguments.</param>
    /// <param name="problems">The places that do not match: at least one.</param>
    /// <exception cref="ArgumentNullException"><paramref name="problems"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="problems"/> is empty or holds a null.</exception>
    public PlexonSchemaMismatchException(ChatResponse? response, IReadOnlyList<SchemaProblem> problems)
        : this(response, Copy(problems))
    {
    }

    private PlexonSchemaMismatchException(ChatResponse? response, SchemaProblem[] problems)
        : base(Text + ": " + string.Join<SchemaProblem>("; ", problems))
    {
        Response = response;
        Problems = Array.AsReadOnly(problems);
    }

    private static SchemaProblem[] Copy(IReadOnlyList<SchemaProblem> problems)
    {
        ArgumentNullException.ThrowIfNull(problems);
        if (problems.Count == 0)
        {
            throw new ArgumentException("plexon: a schema mismatch needs at least one problem", nameof(problems));
        }
        SchemaProblem[] copy = [.. problems];
        if (Array.Exists(copy, p => p is null))
        {
            throw new ArgumentException("plexon: a schema mismatch cannot hold a null problem", nameof(problems));
        }
        return copy;
    }

    /// <summary>
    /// The answer that was served and charged, with <see cref="ChatResponse.Response"/> as the
    /// library read it, before any mend: the problems are those of the text the model wrote. After
    /// repair calls it is the last answer, and its <see cref="ChatResponse.Repairs"/> holds the earlier
    /// ones. Null when the exception comes from <see cref="ToolCall.CheckArguments"/>.
    /// </summary>
    public ChatResponse? Response { get; }

    /// <summary>The places that do not match, at least one. The check stops counting at 10, so one from the library holds at most 10.</summary>
    public IReadOnlyList<SchemaProblem> Problems { get; }

    /// <summary>
    /// Builds a copy of <paramref name="request"/> that asks the model to answer again.
    /// <see cref="ChatRequest.Knowledge"/> is left out and the messages are a new list: the request's
    /// own messages, <see cref="ChatRequest.Tools"/> and <see cref="ChatRequest.ResponseFormat"/> are
    /// not changed.
    /// <para>
    /// The form follows the answer that missed. An answer that came as text (<c>response_format</c>,
    /// or a reply that called no tool) is followed by the answer as an assistant message (left out
    /// when its text is empty) and a user message that names every problem. An answer that came as a
    /// call to the answer tool is followed by that call, as received, and a tool message for it that
    /// names every problem and asks for the call again. In both, every other setting is as it was, the
    /// same <see cref="ChatRequest.ResponseFormat"/> and <see cref="ChatRequest.Tools"/> included.
    /// </para>
    /// <para>
    /// The held form replaces both when the answer says <see cref="ChatResponse.FormatHeld"/>,
    /// <paramref name="request"/> went out as the answer tool, the schema needed no wrapper, and the
    /// request is not a <see cref="Mode.Summarizer"/> call: the model holds a schema sent as <c>response_format</c> with no tools, so the repair is sent that
    /// way. <see cref="ChatRequest.Tools"/> and <see cref="ChatRequest.ToolChoice"/> are null, and
    /// <see cref="ChatRequest.ResponseFormat"/> is a copy of the request's with
    /// <see cref="Delivery.Format"/>; the request's own format is not changed. The answer, an answer
    /// call's arguments included, goes back in the text form. The problems give paths and keywords,
    /// never a value of the answer.
    /// </para>
    /// <para>
    /// Use the result for the repair call only: the conversation goes on from your own messages and
    /// <see cref="ChatResponse.ToMessage"/>. <see cref="ChatRequest.MaxRepairCalls"/> sends this same
    /// request for you. Sending it is a second call, charged like the first. Knowledge is left off
    /// because the last message is the repair instruction, and a search for its words would charge the
    /// fee again; set it again, with <see cref="KnowledgeAsk.Query"/>, if the repair needs the
    /// passages, and that call pays the fee again.
    /// </para>
    /// </summary>
    /// <param name="request">The request whose answer did not match.</param>
    public ChatRequest BuildRepairRequest(ChatRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var messages = new List<Plexon.Message>((request.Messages?.Count ?? 0) + 2);
        messages.AddRange(request.Messages ?? []);
        var held = HeldFormat(request);
        if (held is null && Response?.AnswerCall is { } call)
        {
            // The assistant message carries the call alone: no content key on the wire.
            messages.Add(new Plexon.Message { Role = Role.Assistant, ToolCalls = [call] });
            messages.Add(new Plexon.Message
            {
                Role = Role.Tool,
                ToolCallId = call.Id,
                Name = ResponseFormat.AnswerToolName,
                Content = ToolRepairText(Problems, Response.Unwrapped),
            });
        }
        else
        {
            if (Response is { Response.Length: > 0 })
            {
                messages.Add(Plexon.Message.AssistantText(Response.Response));
            }
            messages.Add(Plexon.Message.UserText(SchemaDocument.RepairText(Problems)));
        }
        var repair = request.CopyWith(messages);
        if (held is not null)
        {
            (repair.Tools, repair.ToolChoice, repair.ResponseFormat) = (null, null, held);
        }
        // The last message is the repair instruction: a search for its words finds nothing useful
        // and would charge the question's fee again.
        repair.Knowledge = null;
        return repair;
    }

    /// <summary>
    /// The format of a repair in the held form (the contract's B3 and B4), null when the repair keeps
    /// the form its answer came in: the answer that missed says <see cref="ChatResponse.FormatHeld"/>,
    /// the request's delivery came out as the answer tool, the schema travelled without the wrapper,
    /// and the request is not a summarizer call. A <c>response_format</c> is sent only for a schema
    /// whose root is an object, and the wrapper exists only as a tool, so a wrapped answer keeps the
    /// tool form. The server refuses a <c>response_format</c> on a summarizer call, so one sent as the
    /// answer tool by hand keeps the form its answer came in. The result is a new format with
    /// <see cref="Delivery.Format"/>; the request's own is never changed.
    /// </summary>
    private ResponseFormat? HeldFormat(ChatRequest request)
    {
        if (request.ResponseFormat is not { } f || Response is not { FormatHeld: true } || request.Mode == Mode.Summarizer)
        {
            return null;
        }
        var (tool, wrapped, _) = AnswerSpec.DeliveryOf(request, f);
        return tool && !wrapped ? f.WithFormatDelivery() : null;
    }

    /// <summary>
    /// The tool message of a repair in the tool form. When the answer was taken out of the wrapper
    /// the model wrote the wrapper, so each path is given under <c>/answer</c>, the root as
    /// <c>/answer</c> itself.
    /// </summary>
    private static string ToolRepairText(IReadOnlyList<SchemaProblem> problems, bool unwrapped)
    {
        var parts = problems.Select(p => unwrapped ? "/answer" + p.Path + ": " + p.Message : p.ToString());
        return "Your previous answer did not match the required JSON schema. Problems: " +
            string.Join("; ", parts) +
            ". Call " + ResponseFormat.AnswerToolName + " again with the corrected answer.";
    }
}

/// <summary>
/// An earlier answer of a call that sent repair calls (<see cref="ChatRequest.MaxRepairCalls"/>): the
/// answer that was served and charged, and the problems that sent the next repair call.
/// </summary>
/// <param name="Response">The answer as it was read, with its own usage and charge. Its <see cref="ChatResponse.Repairs"/> is empty.</param>
/// <param name="Problems">The places of that answer that did not match.</param>
public sealed record RepairAttempt(ChatResponse Response, IReadOnlyList<SchemaProblem> Problems);

/// <summary>
/// A repair call that failed: a lost connection, an error the server answered, or a cancelled token.
/// It ends the repairs, and the call is not sent again. Its message is
/// <c>plexon: repair call &lt;n&gt; failed: </c> and the inner exception's message.
/// <see cref="Exception.InnerException"/> is why it failed: a <see cref="PlexonException"/> the
/// server sent, an <see cref="HttpRequestException"/>, or an <see cref="OperationCanceledException"/>,
/// so a token cancelled during a repair call arrives here and not as a bare cancellation. It is
/// neither a <see cref="PlexonException"/> nor a <see cref="PlexonSchemaMismatchException"/>.
/// </summary>
public sealed class PlexonRepairFailedException : Exception
{
    internal PlexonRepairFailedException(int n, Exception innerException, ChatResponse response, IReadOnlyList<SchemaProblem> problems)
        : base($"plexon: repair call {n} failed: {innerException.Message}", innerException)
    {
        Response = response;
        Problems = problems;
    }

    /// <summary>
    /// The last answer that was served and charged, with the earlier ones in its
    /// <see cref="ChatResponse.Repairs"/>.
    /// </summary>
    public ChatResponse Response { get; }

    /// <summary>That answer's problems, the ones the failed call carried.</summary>
    public IReadOnlyList<SchemaProblem> Problems { get; }
}

/// <summary>
/// A schema the library's check cannot read: it uses a JSON Schema keyword the check does not cover,
/// a <c>$ref</c> that leaves the schema or loops, a malformed value, or it is nested deeper than 512
/// levels of objects and arrays. Thrown by <see cref="ResponseFormat.JsonSchema"/> before any request
/// is sent (the message starts <c>plexon: invalid response format:</c>; pass <c>skipCheck: true</c>
/// to send such a schema as written), by <see cref="ChatResponse.CheckFormat"/> on a format made with
/// <c>skipCheck: true</c> (the message starts <c>plexon: the schema cannot be checked:</c>), and by
/// <see cref="ToolCall.CheckArguments"/>. A chain of <c>$ref</c> too long for the thread's stack is
/// refused with <c>schema references are chained too deep to check</c>; the Go library, whose stack
/// grows, checks it.
/// </summary>
public sealed class PlexonUnsupportedSchemaException : ArgumentException
{
    internal PlexonUnsupportedSchemaException(string message, string reason, string paramName)
        : base(message, paramName) => Reason = reason;

    /// <summary>
    /// What the check could not read, such as
    /// <c>schema keyword "pattern" at /properties/code/pattern is not supported by the check</c>.
    /// </summary>
    public string Reason { get; }

    /// <summary>The refusal of a response format's schema.</summary>
    internal static PlexonUnsupportedSchemaException ForFormat(string reason) =>
        new($"{ResponseFormat.InvalidSentence}: {reason}; set SkipCheck to send the schema as written", reason, "schema");

    /// <summary>
    /// The refusal of <see cref="ChatResponse.CheckFormat"/> on a format made with
    /// <c>skipCheck: true</c>: the format is valid and was sent as written, only the check cannot read it.
    /// </summary>
    internal static PlexonUnsupportedSchemaException ForCheck(string reason) =>
        new($"plexon: the schema cannot be checked: {reason}", reason, "schema");

    /// <summary>The refusal of a tool's input schema.</summary>
    internal static PlexonUnsupportedSchemaException ForTool(string toolName, string reason) =>
        new($"plexon: tool \"{toolName}\": {reason}", reason, "tool");
}

/// <summary>Reads the server's error bodies and error events into a <see cref="PlexonException"/>.</summary>
internal static class PlexonErrors
{
    /// <summary>The most of an error body that is read.</summary>
    internal const int MaxErrorBody = 1 << 20;

    /// <summary>
    /// Reads a non-2xx answer. A body that is not Plexon's error shape (the hosted tools route
    /// answers plain text and JSON-RPC errors for protocol mistakes) is kept as the message.
    /// </summary>
    internal static async Task<PlexonException> FromResponseAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        byte[] raw;
        try
        {
            raw = await ReadCappedAsync(response.Content, MaxErrorBody, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or HttpRequestException)
        {
            raw = [];
        }
        return FromResponse((int)response.StatusCode, response.Headers, raw);
    }

    internal static PlexonException FromResponse(int status, HttpResponseHeaders headers, byte[] raw)
    {
        var headerRetry = TimeSpan.Zero;
        if (headers.NonValidated.TryGetValues("Retry-After", out var ra))
        {
            foreach (var v in ra)
            {
                if (int.TryParse(v.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n > 0)
                {
                    headerRetry = TimeSpan.FromSeconds(n);
                }
                break;
            }
        }
        var whole = Encoding.UTF8.GetString(raw).Trim();
        if (!TryParseObject(raw, out var body))
        {
            return new PlexonException(status, "", whole) { RetryAfter = headerRetry };
        }
        string key = "", message;
        var rpc = 0;
        if (body.Error is { ValueKind: JsonValueKind.String } s)
        {
            key = s.GetString()!;
            message = body.Message;
        }
        else if (body.Error is { ValueKind: JsonValueKind.Object } o
            && o.TryGetProperty("code", out var code) && code.ValueKind == JsonValueKind.Number
            && code.TryGetInt32(out rpc) && rpc != 0)
        {
            message = o.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString()! : "";
        }
        else
        {
            rpc = 0;
            message = whole;
        }
        // A retry_after in the body beats the Retry-After header.
        return body.Build(status, key, message, headerRetry, rpc, inStream: false);
    }

    /// <summary>Turns the error event of a stream into a <see cref="PlexonException"/>.</summary>
    internal static PlexonException FromEvent(byte[] data)
    {
        if (!TryParseObject(data, out var body))
        {
            return new PlexonException(0, "", Encoding.UTF8.GetString(data)) { InStream = true };
        }
        var message = body.Error is { ValueKind: JsonValueKind.String } s ? s.GetString()! : "";
        return body.Build(body.Status, body.Kind, message, TimeSpan.Zero, rpcCode: 0, inStream: true);
    }

    /// <summary>
    /// Every field an error body or an error event may carry. <c>error</c> stays raw because the
    /// hosted tools route answers a JSON-RPC object there. A field of the wrong type is read as absent.
    /// </summary>
    private sealed class ErrorBody
    {
        public JsonElement? Error;
        public string Message = "";
        public string Kind = "";
        public int Status;
        public int RetryAfter;
        public string ResetsAt = "";
        public string Window = "";
        public int Limit;
        public int Count;
        public bool Uncounted;

        // CompanyLimit is a word where Limit, on the same body, is a number.
        public string CompanyLimit = "";

        // DocumentId and LimitName come on a knowledge upload's refusal. LimitName is a word too, a
        // field apart from Limit.
        public string DocumentId = "";
        public string LimitName = "";

        // Null when the body has no charged, or one that is not a boolean: unknown, never false.
        public bool? Charged;

        /// <summary>Makes the exception, with this body's own fields beside the given ones.</summary>
        public PlexonException Build(int status, string key, string message, TimeSpan retryAfter, int rpcCode, bool inStream) => new(status, key, message)
        {
            InStream = inStream,
            RpcCode = rpcCode,
            RetryAfter = RetryAfter > 0 ? TimeSpan.FromSeconds(RetryAfter) : retryAfter,
            ResetsAt = ResetsAt.Length > 0
                && DateTimeOffset.TryParse(ResetsAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t) ? t : null,
            Window = Window,
            Limit = Limit,
            Count = Count,
            Uncounted = Uncounted,
            CompanyLimit = CompanyLimit,
            DocumentId = DocumentId,
            LimitName = LimitName,
            Charged = Charged,
        };
    }

    private static bool TryParseObject(byte[] raw, out ErrorBody body)
    {
        body = new ErrorBody();
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(raw);
        }
        catch (JsonException)
        {
            return false;
        }
        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return false;
            }
            foreach (var p in doc.RootElement.EnumerateObject())
            {
                var v = p.Value;
                switch (p.Name)
                {
                    case "error":
                        body.Error = v.Clone();
                        break;
                    case "message":
                        body.Message = Str(v, body.Message);
                        break;
                    case "kind":
                        body.Kind = Str(v, body.Kind);
                        break;
                    case "status":
                        body.Status = Int(v, body.Status);
                        break;
                    case "retry_after":
                        body.RetryAfter = Int(v, body.RetryAfter);
                        break;
                    case "resets_at":
                        body.ResetsAt = Str(v, body.ResetsAt);
                        break;
                    case "window":
                        body.Window = Str(v, body.Window);
                        break;
                    case "limit":
                        body.Limit = Int(v, body.Limit);
                        break;
                    case "count":
                        body.Count = Int(v, body.Count);
                        break;
                    case "uncounted":
                        body.Uncounted = v.ValueKind == JsonValueKind.True;
                        break;
                    case "company_limit":
                        body.CompanyLimit = Str(v, body.CompanyLimit);
                        break;
                    case "document_id":
                        body.DocumentId = Str(v, body.DocumentId);
                        break;
                    case "limit_name":
                        body.LimitName = Str(v, body.LimitName);
                        break;
                    case "charged":
                        body.Charged = v.ValueKind switch
                        {
                            JsonValueKind.True => true,
                            JsonValueKind.False => false,
                            _ => body.Charged,
                        };
                        break;
                }
            }
        }
        return true;

        static string Str(JsonElement v, string fallback) => v.ValueKind == JsonValueKind.String ? v.GetString()! : fallback;
        static int Int(JsonElement v, int fallback) => v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : fallback;
    }

    /// <summary>Reads at most <paramref name="max"/> bytes of a body; the rest is left unread.</summary>
    internal static async Task<byte[]> ReadCappedAsync(HttpContent content, int max, CancellationToken cancellationToken)
    {
        var s = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using (s.ConfigureAwait(false))
        {
            using var ms = new MemoryStream();
            var buf = new byte[16 * 1024];
            while (ms.Length < max)
            {
                var n = await s.ReadAsync(buf.AsMemory(0, (int)Math.Min(buf.Length, max - ms.Length)), cancellationToken).ConfigureAwait(false);
                if (n == 0)
                {
                    break;
                }
                ms.Write(buf, 0, n);
            }
            return ms.ToArray();
        }
    }
}
