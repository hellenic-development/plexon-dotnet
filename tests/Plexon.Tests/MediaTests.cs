using System.Buffers.Binary;
using System.Text;
using Plexon.Tests.Fake;
using static Plexon.Tests.ErrorTests;

namespace Plexon.Tests;

// The wire scripts of plexon-go's media_test.go, with the tests the port adds after them.
public class MediaTests
{
    private static string B64(byte[] b) => Convert.ToBase64String(b);

    // A minimal wav whose two sizes are placeholders, as a streamed one arrives.
    private static byte[] Wav(byte[] samples)
    {
        var b = new List<byte>();
        b.AddRange("RIFF"u8.ToArray());
        b.AddRange(BitConverter.GetBytes(0xFFFFFFFFu));
        b.AddRange("WAVEfmt "u8.ToArray());
        b.AddRange(BitConverter.GetBytes(16u));
        b.AddRange(new byte[16]);
        b.AddRange("data"u8.ToArray());
        b.AddRange(BitConverter.GetBytes(0xFFFFFFFFu));
        b.AddRange(samples);
        return [.. b];
    }

    private static byte[] Repeat(byte[] pattern, int times) => [.. Enumerable.Repeat(pattern, times).SelectMany(x => x)];

    private static string Audio(string type, int seq, byte[] data) =>
        $$"""data:{"type":"{{type}}","seq":{{seq}},"audio_base64":"{{B64(data)}}"}""";

    // Go: TestImage
    [Fact]
    public async Task ImageAnswersThePicture()
    {
        using var fs = new FakeServer();
        fs.On("POST /api/v1/image", FakeServer.Stream(
            """data:{"type":"image_start","service_tier":"premium","resolution":"1K"}""",
            """data:{"type":"image_done","url":"https://cdn.example/p.png","revised_prompt":"A watercolour","size":"880x1184","metered":{"cost":3,"cost_microcredits":3447200,"rate_card":"flat","included_used":0,"included_limit":0,"purchased":0,"pool":19996}}""",
            "data:[DONE]"));
        using var c = fs.NewClient(CompanyKey);

        var img = await c.Account("a").ImageAsync(new ImageRequest { Prompt = "A lighthouse", AspectRatio = "3:4" });
        Assert.Equal("https://cdn.example/p.png", img.Url);
        Assert.Equal("880x1184", img.Size);
        Assert.Equal("A watercolour", img.RevisedPrompt);
        Assert.Equal(3, img.Metered!.Cost);
        Assert.Equal(["alpha", "beta"], img.Marketplaces!);
        Assert.Equal("""{"prompt":"A lighthouse","aspect_ratio":"3:4"}""", fs.Last().BodyText);
        Assert.Equal("a", fs.Last().Header("X-Plexon-Handle"));
    }

    // Go: TestImageWithNoDoneEventIsNoPicture
    [Fact]
    public async Task ImageWithNoDoneEventIsNoPicture()
    {
        using var fs = new FakeServer();
        fs.On("POST /api/v1/image",
            FakeServer.Stream("""data:{"type":"image_start","resolution":"1K"}""", "data:[DONE]"),
            FakeServer.Stream("""data:{"type":"image_start","resolution":"1K"}""", """data:{"type":"error","error":"The outcome is unknown.","kind":"image_outcome_unknown","is_done":true}"""),
            FakeServer.Error(503, "image_busy", "Pictures are busy."));
        using var c = fs.NewClient(CompanyKey);
        var acct = c.Account("a");

        var cut = await Assert.ThrowsAsync<PlexonStreamCutException>(() => acct.ImageAsync(new ImageRequest { Prompt = "x" }));
        Assert.Null(cut.InnerException);

        var e = await Assert.ThrowsAsync<PlexonException>(() => acct.ImageAsync(new ImageRequest { Prompt = "x" }));
        Assert.Equal(ErrorKey.ImageOutcomeUnknown, e.Key);
        Assert.True(e.InStream);

        e = await Assert.ThrowsAsync<PlexonException>(() => acct.ImageAsync(new ImageRequest { Prompt = "x" }));
        Assert.Equal(ErrorKey.ImageBusy, e.Key);
        Assert.False(e.InStream);
        Assert.True(e.Retryable);
    }

    [Fact]
    public async Task VideoAndMusicWithNoDoneEventThrowTheCut()
    {
        using var fs = new FakeServer();
        fs.On("POST /api/v1/video", FakeServer.Stream("""data:{"type":"video_start","duration":6}""", """data:{"type":"video_progress","status":"Queued"}""", "data:[DONE]"));
        fs.On("POST /api/v1/music", FakeServer.Stream("""data:{"type":"music_start","format":"mp3"}""", Audio("music_audio", 1, [1, 2]), "data:[DONE]"));
        using var c = fs.NewClient(CompanyKey);
        var acct = c.Account("a");

        await Assert.ThrowsAsync<PlexonStreamCutException>(() => acct.VideoAsync(new VideoRequest { Prompt = "Waves" }));
        await Assert.ThrowsAsync<PlexonStreamCutException>(() => acct.MusicAsync(new MusicRequest { Style = "Piano" }));
    }

    [Fact]
    public async Task MusicThrowsTheCutWhenTheConnectionDrops()
    {
        using var fs = new FakeServer();
        fs.On("POST /api/v1/music", FakeServer.StreamThenDrop("""data:{"type":"music_start","format":"mp3"}""", Audio("music_audio", 1, [1, 2])));
        using var c = fs.NewClient(CompanyKey);

        var cut = await Assert.ThrowsAsync<PlexonStreamCutException>(() => c.Account("a").MusicAsync(new MusicRequest { Style = "Piano" }));
        Assert.NotNull(cut.InnerException);
    }

    // Go: TestVideoProgress
    [Fact]
    public async Task VideoProgressArrivesInOrder()
    {
        using var fs = new FakeServer();
        fs.On("POST /api/v1/video", FakeServer.Stream(
            """data:{"type":"video_start","service_tier":"premium","duration":6,"resolution":"768P","aspect_ratio":"16:9"}""",
            """data:{"type":"video_progress","status":"Queued"}""",
            ": plexon-keepalive",
            """data:{"type":"video_progress","status":"Processing","elapsed_ms":10000}""",
            """data:{"type":"video_done","url":"https://cdn.example/v.mp4","metered":{"cost":77,"cost_microcredits":76800000,"rate_card":"flat","purchased":0,"pool":19890}}""",
            "data:[DONE]"));
        using var c = fs.NewClient(CompanyKey);

        await using var s = await c.Account("a").VideoStreamAsync(new VideoRequest { Prompt = "Waves", Duration = 6 });
        var seen = new List<string>();
        await foreach (var ev in s)
        {
            if (ev.Start is { } st)
            {
                seen.Add($"start {st.Duration}s");
            }
            else if (ev.Progress is { } p)
            {
                seen.Add($"{p.Status} {p.Elapsed.TotalSeconds}s");
            }
            else if (ev.Done is { } d)
            {
                seen.Add($"done {d.Metered!.Cost}");
            }
        }
        Assert.Equal("start 6s, Queued 0s, Processing 10s, done 77", string.Join(", ", seen));
        Assert.Equal(["alpha", "beta"], s.Marketplaces!);
        Assert.Equal("""{"prompt":"Waves","duration":6}""", fs.Last().BodyText);
    }

    [Fact]
    public async Task VideoAnswersTheClipWithEveryKeyOfTheBody()
    {
        using var fs = new FakeServer();
        fs.On("POST /api/v1/video", FakeServer.Stream(
            """data:{"type":"video_done","url":"https://cdn.example/v.mp4","cover_url":"https://cdn.example/c.jpg"}""",
            "data:[DONE]"));
        using var c = fs.NewClient(CompanyKey);

        var v = await c.Account("a").VideoAsync(new VideoRequest
        {
            Prompt = "Waves",
            Duration = 8,
            Resolution = "2K",
            AspectRatio = "16:9",
            FirstFrame = "https://x/1.png",
            LastFrame = "https://x/2.png",
            ReferenceImages = ["https://x/r.png"],
            ReferenceVideos = [],
            ReferenceAudio = ["https://x/a.mp3"],
        });
        Assert.Equal("https://cdn.example/c.jpg", v.CoverUrl);
        Assert.Equal(["alpha", "beta"], v.Marketplaces!);
        Assert.Equal(
            """{"prompt":"Waves","duration":8,"resolution":"2K","aspect_ratio":"16:9","first_frame":"https://x/1.png","last_frame":"https://x/2.png","reference_images":["https://x/r.png"],"reference_audio":["https://x/a.mp3"]}""",
            fs.Last().BodyText);
    }

    // Go: TestMusicJoinsSlicesInOrderAndFixesTheWAV
    [Fact]
    public async Task MusicJoinsSlicesInOrderAndFixesTheWAV()
    {
        var file = Wav(Repeat([1, 2], 50));
        byte[] part1 = file[..40], part2 = file[40..90], part3 = file[90..];
        using var fs = new FakeServer();
        fs.On("POST /api/v1/music", FakeServer.Stream(
            """data:{"type":"music_start","format":"wav","service_tier":"premium"}""",
            Audio("music_audio", 2, part2),
            Audio("music_audio", 1, part1),
            Audio("music_audio", 3, part3),
            $$$"""data:{"type":"music_done","format":"wav","duration_ms":197984,"sample_rate":44100,"bitrate":256000,"channels":2,"size_bytes":{{{file.Length}}},"metered":{"cost":24,"cost_microcredits":24000000,"rate_card":"flat","purchased":0,"pool":19967}}""",
            "data:[DONE]"));
        using var c = fs.NewClient(CompanyKey);

        var song = await c.Account("a").MusicAsync(new MusicRequest { Style = "Slow piano", Instrumental = true, Audio = new AudioOptions { Format = "wav" } });
        Assert.Equal(file.Length, song.Audio.Length);
        Assert.Equal(file[44..], song.Audio[44..]);
        Assert.Equal((uint)(file.Length - 8), BinaryPrimitives.ReadUInt32LittleEndian(song.Audio.AsSpan(4)));
        Assert.Equal(100u, BinaryPrimitives.ReadUInt32LittleEndian(song.Audio.AsSpan(40)));
        Assert.Equal(TimeSpan.FromMilliseconds(197984), song.Duration);
        Assert.Equal(24, song.Metered!.Cost);
        Assert.Equal(2, song.Channels);
        Assert.Equal(file.Length, song.SizeBytes);
        Assert.Equal("wav", song.Format);
        Assert.Equal(["alpha", "beta"], song.Marketplaces!);
        Assert.Equal("""{"style":"Slow piano","instrumental":true,"audio":{"format":"wav"}}""", fs.Last().BodyText);
    }

    [Fact]
    public async Task MusicJoinsSlicesThatArriveOutOfOrderBySeq()
    {
        using var fs = new FakeServer();
        fs.On("POST /api/v1/music", FakeServer.Stream(
            Audio("music_audio", 3, [7, 8]),
            Audio("music_audio", 1, [1, 2]),
            Audio("music_audio", 2, [3, 4]),
            Audio("music_audio", 2, [5, 6]),
            """data:{"type":"music_done","format":"mp3","duration_ms":1500}""",
            "data:[DONE]"));
        using var c = fs.NewClient(CompanyKey);

        var song = await c.Account("a").MusicAsync(new MusicRequest { Lyrics = "[verse] la" });
        // Two slices with the same number keep the order they arrived in.
        Assert.Equal([1, 2, 3, 4, 5, 6, 7, 8], song.Audio);
        Assert.Equal(TimeSpan.FromMilliseconds(1500), song.Duration);
    }

    [Fact]
    public async Task MusicStreamHandsOutTheSlicesAsTheyArrive()
    {
        using var fs = new FakeServer();
        fs.On("POST /api/v1/music", FakeServer.Stream(
            """data:{"type":"music_start","format":"mp3","cover":true}""",
            Audio("music_audio", 2, [3]),
            Audio("music_audio", 1, [1, 2]),
            """data:{"type":"music_done","format":"mp3"}""",
            "data:[DONE]"));
        using var c = fs.NewClient(CompanyKey);

        await using var s = await c.Account("a").MusicStreamAsync(new MusicRequest { Style = "x", ReferenceUrl = "https://x/r.mp3", UseMyVoice = true, Audio = new AudioOptions { SampleRate = 32000, Bitrate = 128000 } });
        var seen = new List<string>();
        await foreach (var ev in s)
        {
            seen.Add(ev switch
            {
                { Start: { } st } => $"start {st.Format} cover={st.Cover}",
                { Audio: { } a } => $"slice {a.Seq} {a.Data.Length}",
                { Done: { } d } => $"done {d.Format}",
                _ => "none",
            });
        }
        Assert.Equal("start mp3 cover=True, slice 2 1, slice 1 2, done mp3", string.Join(", ", seen));
        Assert.Equal("""{"style":"x","reference_url":"https://x/r.mp3","use_my_voice":true,"audio":{"sample_rate":32000,"bitrate":128000}}""", fs.Last().BodyText);
    }

    [Fact]
    public async Task MusicNamesTheSliceWhoseBase64IsBad()
    {
        using var fs = new FakeServer();
        fs.On("POST /api/v1/music", FakeServer.Stream(
            Audio("music_audio", 1, [1, 2]),
            """data:{"type":"music_audio","seq":7,"audio_base64":"not base64!"}""",
            "data:[DONE]"));
        using var c = fs.NewClient(CompanyKey);

        var e = await Assert.ThrowsAsync<System.Text.Json.JsonException>(() => c.Account("a").MusicAsync(new MusicRequest { Style = "x" }));
        Assert.Contains("audio slice 7", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void FixWavHeaderWritesTheRealSizes()
    {
        var file = Wav([1, 2, 3, 4]);
        Assert.True(Media.FixWavHeader(file));
        Assert.Equal((uint)(file.Length - 8), BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(4)));
        Assert.Equal(4u, BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(40)));
    }

    [Fact]
    public void FixWavHeaderAnswersFalseForBytesThatAreNotAWav()
    {
        Assert.False(Media.FixWavHeader([]));
        Assert.False(Media.FixWavHeader("RIFF\0\0\0\0WAV"u8.ToArray()));
        var mp3 = "ID3\u0004\0\0\0\0\0\0\0\0\0\0\0"u8.ToArray();
        var copy = mp3.ToArray();
        Assert.False(Media.FixWavHeader(mp3));
        Assert.Equal(copy, mp3);
        // A wav with no data chunk at all.
        var noData = Wav([])[..36];
        Assert.False(Media.FixWavHeader(noData));
    }

    [Fact]
    public void FixWavHeaderAnswersFalseForAChunkThatRunsPastTheEnd()
    {
        var file = Wav([1, 2]);
        // The fmt chunk says it holds 4 GB.
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(16), 0xFFFFFFF0u);
        Assert.False(Media.FixWavHeader(file));
        // One byte past the end.
        file = Wav([1, 2]);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(16), (uint)(file.Length - 20 + 1));
        Assert.False(Media.FixWavHeader(file));
    }

    [Fact]
    public void FixWavHeaderStepsOverAnOddChunkAndItsPadByte()
    {
        // RIFF, WAVE, a "LIST" chunk of 3 bytes and its pad byte, then data.
        var b = new List<byte>();
        b.AddRange("RIFF"u8.ToArray());
        b.AddRange(BitConverter.GetBytes(0xFFFFFFFFu));
        b.AddRange("WAVELIST"u8.ToArray());
        b.AddRange(BitConverter.GetBytes(3u));
        b.AddRange(new byte[] { 9, 9, 9, 0 });
        b.AddRange("data"u8.ToArray());
        b.AddRange(BitConverter.GetBytes(0xFFFFFFFFu));
        b.AddRange(new byte[] { 1, 2, 3, 4, 5, 6 });
        var file = b.ToArray();
        Assert.True(Media.FixWavHeader(file));
        Assert.Equal(6u, BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(28)));
    }

    // Go: TestSpeak
    [Fact]
    public async Task SpeakAnswersTheWholeRecording()
    {
        using var fs = new FakeServer();
        fs.On("POST /api/v1/tts", FakeServer.Json(200, $$$"""
            {"success": true, "voice": "athena", "format": "mp3", "audio_base64": "{{{B64("ID3audio"u8.ToArray())}}}",
             "characters": 53, "service_tier": "premium",
             "metered": {"cost": 1, "cost_microcredits": 508800, "rate_card": "flat", "included_used": 0, "included_limit": 0, "purchased": 0, "pool": 19991}}
            """, "X-Plexon-Marketplaces: alpha"));
        using var c = fs.NewClient(CompanyKey);

        var sp = await c.Account("a").SpeakAsync(new SpeechRequest { Text = "Your order has shipped.", Speed = 1.25 });
        Assert.Equal("ID3audio", Encoding.ASCII.GetString(sp.Audio));
        Assert.Equal("athena", sp.Voice);
        Assert.Equal("mp3", sp.Format);
        Assert.Equal(53, sp.Characters);
        Assert.Equal(508800, sp.Metered!.CostMicrocredits);
        Assert.Equal(["alpha"], sp.Marketplaces!);
        Assert.Equal("""{"text":"Your order has shipped.","speed":1.25}""", fs.Last().BodyText);
    }

    [Fact]
    public async Task SpeakWritesEveryKeyOfTheBody()
    {
        using var fs = new FakeServer();
        fs.On("POST /api/v1/tts", FakeServer.Json(200, """{"voice":"mine","format":"wav","audio_base64":""}"""));
        using var c = fs.NewClient(CompanyKey);

        var sp = await c.Account("a").SpeakAsync(new SpeechRequest { Text = "Hi", Voice = "mine", Pitch = -3, Emotion = "calm", Format = "wav", Quality = "hd" });
        Assert.Empty(sp.Audio);
        Assert.Null(sp.Marketplaces);
        Assert.Equal("""{"text":"Hi","voice":"mine","pitch":-3,"emotion":"calm","format":"wav","quality":"hd"}""", fs.Last().BodyText);
    }

    // Go: TestSpeakStreamKeepsPCMSamplesWhole
    [Fact]
    public async Task SpeakStreamKeepsPCMSamplesWhole()
    {
        using var fs = new FakeServer();
        fs.On("POST /api/v1/tts", FakeServer.Stream(
            """data:{"type":"tts_start","voice":"athena","format":"pcm","sample_rate":32000,"channels":1}""",
            Audio("tts_audio", 1, [1, 2, 3]),
            Audio("tts_audio", 2, [4]),
            Audio("tts_audio", 3, [5, 6, 7]),
            Audio("tts_audio", 4, [8]),
            """data:{"type":"tts_usage","characters":9,"metered":{"cost":1,"cost_microcredits":508800,"rate_card":"flat","purchased":0}}""",
            "data:[DONE]"));
        using var c = fs.NewClient(CompanyKey);

        await using var s = await c.Account("a").SpeakStreamAsync(new SpeechRequest { Text = "Read this", Format = "pcm" });
        var all = new List<byte>();
        SpeechUsage? usage = null;
        SpeechStart? start = null;
        await foreach (var ev in s)
        {
            if (ev.Audio is { } a)
            {
                Assert.True(a.Data.Length % 2 == 0, $"slice {a.Seq} holds half a sample: {string.Join(",", a.Data)}");
                all.AddRange(a.Data);
            }
            usage = ev.Usage ?? usage;
            start = ev.Start ?? start;
        }
        Assert.Equal([1, 2, 3, 4, 5, 6, 7, 8], all);
        Assert.Equal(9, usage?.Characters);
        Assert.Equal(32000, start?.SampleRate);
        var body = fs.Last().Json();
        Assert.True(body.GetProperty("stream").GetBoolean());
        Assert.Equal("pcm", body.GetProperty("format").GetString());
    }

    [Fact]
    public async Task SpeakStreamPcmHandsOutEvenSlicesAndLosesOnlyALastOddByte()
    {
        using var fs = new FakeServer();
        fs.On("POST /api/v1/tts",
            FakeServer.Stream(
                Audio("tts_audio", 1, [1]),
                Audio("tts_audio", 2, [2, 3, 4]),
                Audio("tts_audio", 3, []),
                Audio("tts_audio", 4, [5, 6]),
                Audio("tts_audio", 5, [7, 8, 9]),
                "data:[DONE]"),
            FakeServer.Stream(
                Audio("tts_audio", 1, [10, 11]),
                "data:[DONE]"));
        using var c = fs.NewClient(CompanyKey);
        var acct = c.Account("a");

        var slices = new List<(int Seq, byte[] Data)>();
        await using (var s = await acct.SpeakStreamAsync(new SpeechRequest { Text = "x", Format = "pcm" }))
        {
            await foreach (var ev in s)
            {
                slices.Add((ev.Audio!.Seq, ev.Audio.Data));
            }
        }
        // Slice 1 alone is half a sample and is not handed out; slice 3 is empty.
        Assert.Equal("2:1,2,3,4 4:5,6 5:7,8", string.Join(" ", slices.Select(x => $"{x.Seq}:{string.Join(",", x.Data)}")));

        // The carry belongs to one stream: the next stream of the account starts clean.
        slices.Clear();
        await using (var s = await acct.SpeakStreamAsync(new SpeechRequest { Text = "x", Format = "pcm" }))
        {
            await foreach (var ev in s)
            {
                slices.Add((ev.Audio!.Seq, ev.Audio.Data));
            }
        }
        Assert.Equal("1:10,11", string.Join(" ", slices.Select(x => $"{x.Seq}:{string.Join(",", x.Data)}")));
    }

    [Fact]
    public async Task SpeakStreamLeavesOtherFormatsAsTheyArrive()
    {
        using var fs = new FakeServer();
        fs.On("POST /api/v1/tts", FakeServer.Stream(Audio("tts_audio", 1, [1, 2, 3]), "data:[DONE]"));
        using var c = fs.NewClient(CompanyKey);

        await using var s = await c.Account("a").SpeakStreamAsync(new SpeechRequest { Text = "x" });
        var got = new List<byte[]>();
        await foreach (var ev in s)
        {
            got.Add(ev.Audio!.Data);
        }
        Assert.Equal([1, 2, 3], Assert.Single(got));
        Assert.Equal("""{"text":"x","stream":true}""", fs.Last().BodyText);
    }

    // Go: TestVoicesAndBalance
    [Fact]
    public async Task VoicesAndBalance()
    {
        using var fs = new FakeServer();
        fs.On("GET /api/v1/tts/voices", FakeServer.Json(200, """
            {"voices": [
             {"id": "athena", "name": "Athena", "gender": "female", "style": "Warm and wise", "default": true},
             {"id": "mine", "name": "My voice", "cloned": true}]}
            """));
        fs.On("GET /api/v1/balance",
            FakeServer.Json(200, """
                {"plan": "payg", "purchased": {"credits": -2, "usd": -0.02, "uc": -2000000},
                 "pool": {"credits": 19996, "usd": 199.96, "uc": 19996127520}, "available": {"credits": 19996, "usd": 199.96, "uc": 19996127520},
                 "hd_voice": true, "unmetered": true}
                """, "X-Plexon-Marketplaces: "),
            FakeServer.Error(404, "account_not_found", "Nobody has used this handle."));
        using var c = fs.NewClient(CompanyKey);
        var acct = c.Account("cust-4821");

        var voices = await acct.GetVoicesAsync();
        Assert.Equal(2, voices.Count);
        Assert.True(voices[0].Default);
        Assert.Equal("Warm and wise", voices[0].Style);
        Assert.True(voices[1].Cloned);
        Assert.Equal("cust-4821", fs.Last().Header("X-Plexon-Handle"));

        var bal = await acct.GetBalanceAsync();
        Assert.Equal("payg", bal.Plan);
        Assert.Equal(-2, bal.Purchased.Credits);
        Assert.Equal(19996127520, bal.Pool.Microcredits);
        Assert.Equal(199.96m, bal.Available.Usd);
        Assert.NotNull(bal.Marketplaces);
        Assert.Empty(bal.Marketplaces);

        var e = await Assert.ThrowsAsync<PlexonException>(() => acct.GetBalanceAsync());
        Assert.Equal(ErrorKey.AccountNotFound, e.Key);
    }

    [Fact]
    public async Task VoicesOfANullListAreEmpty()
    {
        using var fs = new FakeServer();
        fs.On("GET /api/v1/tts/voices", FakeServer.Json(200, """{"voices":null}"""));
        using var c = fs.NewClient(CompanyKey);

        Assert.Empty(await c.Account("a").GetVoicesAsync());
    }

    /// <summary>One part of a multipart body: its header lines and its content.</summary>
    private sealed record FormPart(IReadOnlyList<string> Headers, string Body)
    {
        public string? Disposition => Headers.FirstOrDefault(h => h.StartsWith("Content-Disposition:", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Splits a multipart body by the boundary its Content-Type names, as Go's mime/multipart reads it.</summary>
    private static List<FormPart> ReadForm(RecordedRequest req)
    {
        var ct = req.Header("Content-Type")!;
        Assert.StartsWith("multipart/form-data", ct, StringComparison.Ordinal);
        var boundary = ct.Split("boundary=")[1].Trim('"');
        var text = Encoding.UTF8.GetString(req.Body);
        var parts = new List<FormPart>();
        foreach (var chunk in text.Split("--" + boundary).Skip(1))
        {
            if (chunk.StartsWith("--", StringComparison.Ordinal))
            {
                break;
            }
            var raw = chunk[2..^2]; // the CRLF after the boundary and the one before the next
            var split = raw.IndexOf("\r\n\r\n", StringComparison.Ordinal);
            parts.Add(new FormPart(raw[..split].Split("\r\n"), raw[(split + 4)..]));
        }
        return parts;
    }

    // Go: TestTranscribeSendsAForm
    [Fact]
    public async Task TranscribeSendsAForm()
    {
        using var fs = new FakeServer();
        fs.On("POST /api/v1/transcribe", FakeServer.Json(200, """
            {"success": true, "text": "Your order has shipped.", "duration_seconds": 4.8, "language": "en",
             "metered": {"cost": 0, "cost_microcredits": 81440, "rate_card": "flat", "included_used": 0, "included_limit": 0, "purchased": 0, "pool": 19441}}
            """));
        using var c = fs.NewClient(CompanyKey);
        using var file = new MemoryStream("RIFFaudio"u8.ToArray());

        var tr = await c.Account("a").TranscribeAsync(new TranscribeRequest { File = file, Filename = "/tmp/order.mp3", Language = "en" });
        Assert.Equal("Your order has shipped.", tr.Text);
        Assert.Equal(TimeSpan.FromMilliseconds(4800), tr.Duration);
        Assert.Equal("en", tr.Language);
        Assert.Equal(81440, tr.Metered!.CostMicrocredits);
        Assert.Null(tr.Marketplaces);

        var req = fs.Last();
        Assert.Equal("a", req.Header("X-Plexon-Handle"));
        Assert.Equal("application/json", req.Header("Accept"));
        var form = ReadForm(req);
        Assert.Equal(2, form.Count);
        // A plain quoted file name, as Go's mime/multipart writes and reads it: no filename*.
        Assert.Equal("""Content-Disposition: form-data; name="file"; filename="order.mp3" """.TrimEnd(), form[0].Disposition);
        Assert.Contains("Content-Type: application/octet-stream", form[0].Headers);
        Assert.Equal("RIFFaudio", form[0].Body);
        Assert.Equal("""Content-Disposition: form-data; name="language" """.TrimEnd(), form[1].Disposition);
        Assert.Equal("en", form[1].Body);
        Assert.DoesNotContain("filename*", req.BodyText, StringComparison.Ordinal);

        // The library leaves the caller's stream open.
        Assert.True(file.CanRead);
    }

    [Fact]
    public async Task TranscribeLeavesTheLanguageOutWhenNotGiven()
    {
        using var fs = new FakeServer();
        fs.On("POST /api/v1/transcribe", FakeServer.Json(200, """{"text":"","duration_seconds":1}"""));
        using var c = fs.NewClient(CompanyKey);

        var tr = await c.Account("a").TranscribeAsync(new TranscribeRequest { File = new MemoryStream([1, 2]), Filename = "/rec/Ήχος \"1\".wav", Language = "" });
        Assert.Equal("", tr.Text);
        Assert.Equal(TimeSpan.FromSeconds(1), tr.Duration);
        var form = ReadForm(fs.Last());
        var part = Assert.Single(form);
        // A quote in the name is escaped as Go escapes it, and the rest goes out as UTF-8.
        Assert.Equal("""Content-Disposition: form-data; name="file"; filename="Ήχος \"1\".wav" """.TrimEnd(), part.Disposition);
    }

    [Fact]
    public async Task TranscribeRefusesNoFileAndNoExtensionBeforeSending()
    {
        using var fs = new FakeServer();
        using var c = fs.NewClient(CompanyKey);
        var acct = c.Account("a");

        await Assert.ThrowsAsync<ArgumentException>(() => acct.TranscribeAsync(new TranscribeRequest { Filename = "order.mp3" }));
        await Assert.ThrowsAsync<ArgumentException>(() => acct.TranscribeAsync(new TranscribeRequest { File = new MemoryStream("x"u8.ToArray()), Filename = "order" }));
        await Assert.ThrowsAsync<ArgumentException>(() => acct.TranscribeAsync(new TranscribeRequest { File = new MemoryStream("x"u8.ToArray()), Filename = "" }));
        Assert.Empty(fs.Requests);
    }

    // A control character would leave the part with no name on the wire.
    [Theory]
    [InlineData("order\r.mp3")]
    [InlineData("or\nder.mp3")]
    [InlineData("order\0.mp3")]
    [InlineData("order\u001f.mp3")]
    [InlineData("order\u007f.mp3")]
    [InlineData("/tmp/a\tb.mp3")]
    public async Task TranscribeRefusesAControlCharacterInTheNameBeforeSending(string filename)
    {
        using var fs = new FakeServer();
        using var c = fs.NewClient(CompanyKey);

        var e = await Assert.ThrowsAsync<ArgumentException>(() => c.Account("a").TranscribeAsync(new TranscribeRequest { File = new MemoryStream([1]), Filename = filename }));
        Assert.Equal("request", e.ParamName);
        Assert.Empty(fs.Requests);
    }

    // As Go reads it: a null or missing audio_base64 is an empty recording.
    [Fact]
    public async Task ANullOrMissingAudioIsEmpty()
    {
        using var fs = new FakeServer();
        fs.On("POST /api/v1/music", FakeServer.Stream(
            """data:{"type":"music_audio","seq":1,"audio_base64":null}""",
            """data:{"type":"music_audio","seq":2}""",
            """data:{"type":"music_audio","seq":3,"audio_base64":"AQI="}""",
            """data:{"type":"music_done","format":"mp3","duration_ms":1}""",
            "data:[DONE]"));
        fs.On("POST /api/v1/tts",
            FakeServer.Json(200, """{"voice":"v","format":"mp3","audio_base64":null}"""),
            FakeServer.Json(200, """{"voice":"v","format":"mp3"}"""));
        using var c = fs.NewClient(CompanyKey);
        var acct = c.Account("a");

        var song = await acct.MusicAsync(new MusicRequest { Style = "x" });
        Assert.Equal([1, 2], song.Audio);
        Assert.Empty((await acct.SpeakAsync(new SpeechRequest { Text = "x" })).Audio);
        Assert.Empty((await acct.SpeakAsync(new SpeechRequest { Text = "x" })).Audio);
    }

    // The waiting calls release the stream however the wait ends, here by a step of their own that throws.
    [Fact]
    public async Task WaitDisposesTheStreamWhenAStepThrows()
    {
        using var fs = new FakeServer();
        fs.On("POST /api/v1/image", FakeServer.Stream(
            """data:{"type":"image_start","resolution":"1K"}""",
            """data:{"type":"image_done","url":"https://cdn.example/p.png"}""",
            "data:[DONE]"));
        using var c = fs.NewClient(CompanyKey);
        var stream = await c.Account("a").ImageStreamAsync(new ImageRequest { Prompt = "x" });

        await Assert.ThrowsAsync<InvalidOperationException>(() => MediaJson.WaitAsync<ImageEvent, Image>(stream, ev => ev.Done, _ => throw new InvalidOperationException("a step failed"), default));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => stream.Body.ReadAsync(new byte[1]).AsTask());
    }

    [Fact]
    public void DataUriAnswersBase64()
    {
        Assert.Equal("data:image/png;base64,AQID", Media.DataUri("image/png", [1, 2, 3]));
        Assert.Equal("data:image/jpeg;base64,", Media.DataUri("image/jpeg", []));
    }

    [Fact]
    public async Task DownloadSendsNoKey()
    {
        using var fs = new FakeServer();
        fs.On("GET /p.png", FakeServer.Text(200, "picture bytes"));
        using var c = fs.NewClient(CompanyKey);
        // The same handler a Plexon client sends through, with a call made first.
        fs.On("GET /api/v1/balance", FakeServer.Json(200, "{}"));
        await c.Account("a", new AccountOptions { Group = "g", Customer = "o-1" }).GetBalanceAsync();
        using var http = new HttpClient(fs.Handler, disposeHandler: false);
        using var dest = new MemoryStream();

        var n = await Media.DownloadAsync(http, FakeServer.BaseUrl + "/p.png", dest);
        Assert.Equal(13, n);
        Assert.Equal("picture bytes", Encoding.UTF8.GetString(dest.ToArray()));
        var req = fs.Last();
        Assert.Equal("/p.png", req.Path);
        Assert.Null(req.Header("Authorization"));
        Assert.DoesNotContain(req.Headers.Keys, k => k.StartsWith("X-Plexon-", StringComparison.OrdinalIgnoreCase));
        Assert.True(dest.CanWrite);
    }

    [Fact]
    public async Task DownloadThrowsForAStatusOtherThan200()
    {
        using var fs = new FakeServer();
        fs.On("GET /gone.png", FakeServer.Text(404, "gone"));
        fs.On("GET /empty.png", FakeServer.Text(204, ""));
        using var http = new HttpClient(fs.Handler, disposeHandler: false);
        using var dest = new MemoryStream();

        var e = await Assert.ThrowsAsync<HttpRequestException>(() => Media.DownloadAsync(http, FakeServer.BaseUrl + "/gone.png", dest));
        Assert.StartsWith("plexon: download: the link answered 404", e.Message, StringComparison.Ordinal);
        Assert.Equal(System.Net.HttpStatusCode.NotFound, e.StatusCode);
        await Assert.ThrowsAsync<HttpRequestException>(() => Media.DownloadAsync(http, FakeServer.BaseUrl + "/empty.png", dest));
        Assert.Equal(0, dest.Length);
        await Assert.ThrowsAsync<ArgumentException>(() => Media.DownloadAsync(http, "/relative.png", dest));
    }
}
