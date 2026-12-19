using System.Diagnostics;
using System.Text;
using System.Text.Json;
using EhViewerForPc.Services;

namespace EhViewerForPc.ImageSearch.Ui.Tests;

public sealed class MangaTranslationWorkerTests
{
    [Fact]
    public void PageCacheSeparatesManualAndAutomaticResultsAndRejectsContextDependentPages()
    {
        var image = new ReaderTranslationImage("page.png", 4096, DateTime.UnixEpoch);
        var resources = new MangaTranslationBackendPaths("native", "models",
            MangaTranslationModelOption.Find(MangaTranslationModelOption.JMangaId)!, "signature");
        var manual = new MangaTranslationPageContext(Guid.NewGuid(), 1);
        var automatic = manual with { Automatic = true };
        Assert.NotNull(manual.GetCacheKey(image, resources));
        Assert.NotNull(automatic.GetCacheKey(image, resources));
        Assert.NotEqual(manual.GetCacheKey(image, resources), automatic.GetCacheKey(image, resources));
        var delayed = automatic with { DeferPreparation = true };
        Assert.Equal(automatic.GetCacheKey(image, resources), delayed.GetCacheKey(image, resources));
        var contextual = resources with { Model = MangaTranslationModelOption.Find(MangaTranslationModelOption.HyMangaId)! };
        Assert.Null(automatic.GetCacheKey(image, contextual));
    }

    [Theory]
    [InlineData("0", false, false, false)]
    [InlineData("1", true, false, false)]
    [InlineData("0a", false, true, false)]
    [InlineData("1a", true, true, false)]
    [InlineData("0d", false, true, true)]
    [InlineData("1d", true, true, true)]
    public void PageModesRoundTrip(string mode, bool prior, bool automatic, bool delayed)
    {
        Assert.True(MangaTranslationWorker.TryParsePage($"page.png\t{Guid.NewGuid():N}\t3\t{mode}",
            out _, out var context, out bool usePrior));
        Assert.Equal(prior, usePrior);
        Assert.Equal(automatic, context.Automatic);
        Assert.Equal(delayed, context.DeferPreparation);
        Assert.Equal(mode, MangaTranslationWorker.PageMode(context, usePrior));
    }

    [Theory]
    [InlineData("学校")]
    [InlineData("可愛")]
    [InlineData("我愛羅")]
    [InlineData("写真的")]
    [InlineData("大丈夫")]
    [InlineData("了解")]
    [InlineData("誰？")]
    [InlineData("東京駅")]
    [InlineData("ｱﾘｶﾞﾄｳ")]
    [InlineData("你好って何？")]
    public void AutomaticModeKeepsKanaAndAmbiguousKanji(string text) =>
        Assert.Equal(MangaTranslationRegionReview.None, MangaTranslationSource.Classify(text));

    [Theory]
    [InlineData("你在做什么？", true)]
    [InlineData("我爱中国", true)]
    [InlineData("太好了", true)]
    [InlineData("好厉害", true)]
    [InlineData("快点", true)]
    [InlineData("請問", true)]
    [InlineData("謝謝", true)]
    [InlineData("愛麗絲", true)]
    [InlineData("歡迎光臨", true)]
    [InlineData("汉化组", true)]
    [InlineData("漫畫組", true)]
    [InlineData("翻译", true)]
    [InlineData("漢化版", true)]
    [InlineData("｡｢｣､･ｰ", true)]
    [InlineData("為什麼這樣？", true)]
    [InlineData("我們回家吧！", true)]
    [InlineData("第 23 話", false)]
    [InlineData("123！？…", true)]
    [InlineData("Hello!", true)]
    [InlineData("안녕", true)]
    public void LanguageGateIsOnlyAppliedToAutomaticRequests(string text, bool skip)
    {
        var page = new MangaOcrResult(100, 100, [new(5, 5, 30, 50, text)]);
        int calls = 0;
        string Translate(string source)
        {
            calls++;
            return "译文";
        }
        var result = MangaTranslationWorker.BuildResponse(page, Translate, automatic: true);
        Assert.Equal(skip, result.Regions[0].SkippedByLanguage);
        Assert.Equal(skip ? 0 : 1, calls);
        if (skip) Assert.Empty(MangaTranslationWorker.BuildPageSummary(result, true));
        MangaTranslationWorker.BuildResponse(page, Translate);
        Assert.Equal(skip ? 1 : 2, calls);
    }

    [Fact]
    public void ManualTranslationDoesNotPassChineseSourceToTheNextPage()
    {
        var page = new MangaOcrResult(200, 200,
            [new(10, 5, 30, 50, "你好吗"), new(60, 5, 30, 50, "こんにちは")]);
        var result = MangaTranslationWorker.BuildResponse(page, text => text == "你好吗" ? "近况如何" : "你好");
        Assert.Equal("近况如何", result.Regions[0].TranslatedText);
        foreach (bool sourceOnly in new[] { false, true })
        {
            string summary = MangaTranslationWorker.BuildPageSummary(result, sourceOnly);
            Assert.DoesNotContain("你好吗", summary);
            Assert.DoesNotContain("近况如何", summary);
            Assert.Contains("こんにちは", summary);
        }
    }

    [Fact]
    public void MixedPagePreservesPositionsAndReusesOnlyContextFreeTranslation()
    {
        Assert.True(MangaTranslationWorker.TryParsePage($"page.png\t{Guid.NewGuid():N}\t3\t1a",
            out _, out var context, out bool prior));
        Assert.True(prior);
        Assert.True(context.Automatic);
        var page = new MangaOcrResult(200, 200,
            [new(10, 5, 30, 50, "你好吗"), new(60, 5, 30, 50, "こんにちは"), new(110, 5, 30, 50, "こんにちは")]);
        int calls = 0;
        var result = MangaTranslationWorker.BuildResponse(page, _ =>
        {
            calls++;
            return "你好";
        }, MangaTranslationModelOption.Find(MangaTranslationModelOption.JMangaId), automatic: context.Automatic);
        Assert.Equal(1, calls);
        Assert.Equal(MangaTranslationRegionReview.AlreadyChinese, result.Regions[0].Review);
        Assert.Equal([10, 60, 110], result.Regions.Select(region => region.X).ToArray());
        Assert.Equal(["", "你好", "你好"], result.Regions.Select(region => region.TranslatedText).ToArray());
        int contextCalls = 0;
        MangaTranslationWorker.BuildResponse(page, null, translateInContext: (_, i, reviewed) =>
        {
            var (reference, _) = MangaTranslationWorker.GetPageContext(page.Regions, i, reviewed, "", true, null, true);
            Assert.DoesNotContain("你好吗", reference);
            contextCalls++;
            return "你好";
        }, automatic: true);
        Assert.Equal(2, contextCalls);
    }

    [Fact]
    public void WorkerArgumentsAreOpaqueToTheNormalApplication()
    {
        var options = StartupOptions.Parse([MangaTranslationWorker.Invocation, "--ui-smoke", "--data-dir", "wrong"]);
        Assert.Equal(["--ui-smoke", "--data-dir", "wrong"], Assert.IsType<string[]>(options.MangaTranslationWorkerArguments));
        Assert.Null(options.DataDirectory);
        Assert.False(options.UiSmoke);
        Assert.Equal(MangaTranslationWorker.InvalidImage, MangaTranslationWorker.Run([]));
        Assert.Equal(MangaTranslationWorker.ResourcesUnavailable, MangaTranslationWorker.Run(["page.png", "models", "native"]));
        Assert.Equal(MangaTranslationWorker.ResourcesUnavailable,
            MangaTranslationWorker.Run(["page.png", "models", "native", "hy-mt2-7b", "zh-CN"]));
    }

    [Fact]
    public void CandidateCatalogFixesTheTargetLanguageAndKeepsRetiredWeightsEvaluationOnly()
    {
        Assert.Equal([MangaTranslationModelOption.JMangaId, MangaTranslationModelOption.HyMangaId],
            MangaTranslationModelOption.Choices.Select(model => model.Id).ToArray());
        Assert.All(MangaTranslationModelOption.Choices, model =>
        {
            Assert.Equal(MangaTranslationWorker.ResourcesUnavailable,
                MangaTranslationWorker.Run(["page.png", "model-dir", "native-dir", model.Id, "en"]));
            Assert.Equal(MangaTranslationWorker.InvalidImage,
                MangaTranslationWorker.Run(["page.png", "model-dir", "native-dir", model.Id, "zh-CN"]));
        });
        foreach (var model in MangaTranslationModelOption.EvaluationOnly)
        {
            Assert.Null(MangaTranslationModelOption.Find(model.Id));
            Assert.Equal(model, MangaTranslationModelOption.FindForEvaluation(model.Id));
            Assert.Equal(MangaTranslationWorker.ResourcesUnavailable,
                MangaTranslationWorker.Run(["page.png", "model-dir", "native-dir", model.Id, "zh-CN"]));
        }
    }

    [Fact]
    public void IpcAcceptsIndependentStagesAndValidatesTheChosenTranslationBackend()
    {
        var polygon = new MangaOcrPoint[] { new(1, 1), new(10, 1), new(10, 20), new(1, 20) };
        var line = new MangaOcrRegion(1, 1, 10, 20, "そうだね") { SourceRegionIds = [1] };
        var page = new MangaOcrResult(30, 40, [line])
        {
            Observations = [new(1, polygon, 0.9f, line.Text, MangaOcrDirection.Vertical, MangaOcrReview.None)],
        };
        var response = MangaTranslationWorker.BuildResponse(page, _ => "没错",
            MangaTranslationModelOption.Find(MangaTranslationModelOption.JMangaId)) with
        {
            Execution =
            [
                new(MangaInferenceStage.Detection, MangaExecutionProvider.DirectMl, "测试 GPU", 90, null),
                new(MangaInferenceStage.Recognition, MangaExecutionProvider.Vulkan, "测试 GPU", 114, null),
                new(MangaInferenceStage.Translation, MangaExecutionProvider.Cpu, null, 307, MangaGpuFailure.OutOfMemory),
            ],
            FromCache = true,
        };
        string json = JsonSerializer.Serialize(response, MangaTranslationJsonContext.Default.MangaTranslationResponse);
        var parsed = MangaTranslationService.ParseResponse(json, 30, 40);
        Assert.False(parsed.FromCache);
        Assert.Equal("没错", Assert.Single(parsed.Regions).TranslatedText);
        Assert.Equal(response.Execution, parsed.Execution);

        response.Execution[2] = response.Execution[2] with { Provider = MangaExecutionProvider.Vulkan, Fallback = null };
        string mismatched = JsonSerializer.Serialize(response, MangaTranslationJsonContext.Default.MangaTranslationResponse);
        Assert.Throws<MangaTranslationException>(() => MangaTranslationService.ParseResponse(mismatched, 30, 40));
    }

    [Fact]
    public void PageIpcCarriesPixelBoundsAndOnlyOverlaysChangedTranslations()
    {
        var page = new MangaOcrResult(200, 300,
            [new MangaOcrRegion(12, 23, 30, 45, "あいう"), new MangaOcrRegion(60, 50, 10, 70, "ＡＢＣ")]);
        var response = MangaTranslationWorker.BuildResponse(page, text => text == "あいう" ? "你好" : "abc  ");
        string json = JsonSerializer.Serialize(response, MangaTranslationJsonContext.Default.MangaTranslationResponse);
        var decoded = JsonSerializer.Deserialize(json, MangaTranslationJsonContext.Default.MangaTranslationResponse)!;

        Assert.Equal((200, 300), (decoded.Width, decoded.Height));
        MangaTranslationRegion translated = decoded.Regions[0];
        Assert.Equal((1, "あいう", "你好", 12, 23, 30, 45),
            (translated.Id, translated.SourceText, translated.TranslatedText, translated.X, translated.Y, translated.Width, translated.Height));
        MangaTranslationRegion unchanged = decoded.Regions[1];
        Assert.Equal((2, "ＡＢＣ", "", MangaTranslationRegionReview.Unchanged, "abc"),
            (unchanged.Id, unchanged.SourceText, unchanged.TranslatedText, unchanged.Review, unchanged.RejectedOutput));
    }

    [Fact]
    public void ModelAndTargetLanguageReachWorkerAndSurviveJson()
    {
        var model = TestModel;
        var resources = new MangaTranslationBackendPaths("runtime", "models", model, "verified");
        ProcessStartInfo start = MangaTranslationWorker.CreateStartInfo(
            Path.Combine(AppContext.BaseDirectory, "page.png"), resources);
        Assert.Equal(new[] { "test-model", "zh-CN" }, start.ArgumentList.TakeLast(2));

        var page = new MangaOcrResult(8, 8, []);
        var response = MangaTranslationWorker.BuildResponse(page, null, model);
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(response, MangaTranslationJsonContext.Default.MangaTranslationResponse);
        var decoded = JsonSerializer.Deserialize(json, MangaTranslationJsonContext.Default.MangaTranslationResponse)!;
        Assert.Equal(model.Id, decoded.ModelId);
        Assert.Equal("zh-CN", decoded.TargetLanguage);
    }

    [Fact]
    public void OversizedDialoguePreservesItsSourceAndKeepsNeighboringTranslations()
    {
        var page = new MangaOcrResult(80, 80,
            [new(1, 1, 5, 5, "前"), new(8, 8, 5, 5, "長いセリフ"), new(16, 16, 5, 5, "後")]);
        var response = MangaTranslationWorker.BuildResponse(page,
            text => text switch
            {
                "前" => "First",
                "後" => "Last",
                _ => throw new MangaTranslationRegionLimitException(),
            });
        Assert.Equal(new[] { "First", "", "Last" }, response.Regions.Select(region => region.TranslatedText));
        Assert.Equal("長いセリフ", response.Regions[1].SourceText);
        Assert.Equal(MangaTranslationRegionReview.EmptyOrOverLimit, response.Regions[1].Review);
        Assert.Throws<MangaTranslationException>(() => MangaTranslationWorker.BuildResponse(page,
            _ => throw new MangaTranslationException("GPU failure")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PageWithOnlyOcrReviewRetainsCoordinatesAndAnyPartialReadingThroughIpc(bool truncated)
    {
        var observation = new MangaOcrObservation(1, [new(5, 6), new(25, 6), new(25, 40), new(5, 40)],
            0.90f, truncated ? "ザ" : "", MangaOcrDirection.Vertical,
            truncated ? MangaOcrReview.Truncated : MangaOcrReview.NoText)
        {
            OriginalDetectionIds = [1, 2],
        };
        var page = new MangaOcrResult(80, 80, [])
        {
            RawDetections =
            [
                new(1, [new(5, 6), new(25, 6), new(25, 30), new(5, 30)], 0.92f),
                new(2, [new(10, 35), new(15, 35), new(15, 40), new(10, 40)], 0.90f),
            ],
            Observations = [observation],
        };
        var response = MangaTranslationWorker.BuildResponse(page, null) with
        {
            Execution =
            [
                new(MangaInferenceStage.Detection, MangaExecutionProvider.DirectMl, null, 12, null),
                new(MangaInferenceStage.Recognition, MangaExecutionProvider.Vulkan, "测试 GPU", 50, null),
            ],
        };
        string json = JsonSerializer.Serialize(response, MangaTranslationJsonContext.Default.MangaTranslationResponse);
        var decoded = MangaTranslationService.ParseResponse(json, 80, 80);

        Assert.Empty(decoded.Regions);
        var decodedObservation = Assert.Single(decoded.OcrObservations);
        Assert.Equal(response.Execution, decoded.Execution);
        Assert.True(decodedObservation.RequiresReview);
        Assert.Equal(observation.Text, decodedObservation.Text);
        Assert.Equal(observation.Polygon, decodedObservation.Polygon);
        Assert.Equal(new[] { 1, 2 }, decodedObservation.OriginalDetectionIds);
        Assert.Equal(observation with
        {
            Polygon = decodedObservation.Polygon,
            OriginalDetectionIds = decodedObservation.OriginalDetectionIds,
        }, decodedObservation);
        Assert.Equal(2, decoded.RawDetections.Length);
        Assert.Equal(page.RawDetections[1].Polygon, decoded.RawDetections[1].Polygon);
        Assert.Throws<MangaTranslationException>(() => MangaTranslationService.ParseResponse(
            json.Replace("\"schemaVersion\":4", "\"schemaVersion\":3", StringComparison.Ordinal), 80, 80));
        Assert.Throws<MangaTranslationException>(() => MangaTranslationService.ParseResponse(
            json.Replace("\"provider\":2", "\"provider\":0", StringComparison.Ordinal), 80, 80));
        Assert.Throws<MangaTranslationException>(() => MangaTranslationService.ParseResponse(
            json.Replace("[1,2]", "[1,3]", StringComparison.Ordinal), 80, 80));
        Assert.Throws<MangaTranslationException>(() => MangaTranslationService.ParseResponse(
            json.Replace("""{"x":5,"y":6}""", """{"x":80,"y":6}"""), 80, 80));
    }

    [Fact]
    public void SoundOnlyResponseKeepsTheOriginalAndRejectsInconsistentTranslationOrBubbleEvidence()
    {
        MangaOcrPoint[] bounds = [new(5, 5), new(25, 5), new(25, 40), new(5, 40)];
        var sound = new MangaOcrObservation(1, bounds, 0.91f, "ガタンッ！",
            MangaOcrDirection.Vertical, MangaOcrReview.None)
        {
            OriginalDetectionIds = [1],
            IsOutsideBubbleSoundEffect = true,
        };
        var response = new MangaTranslationResponse(MangaTranslationResponse.CurrentSchemaVersion, 80, 80, [])
        {
            RawDetections = [new(1, bounds, .91f)],
            OcrObservations = [sound],
            Execution =
            [
                new(MangaInferenceStage.Detection, MangaExecutionProvider.DirectMl, null, 4, null),
                new(MangaInferenceStage.Recognition, MangaExecutionProvider.Vulkan, null, 6, null),
                new(MangaInferenceStage.Bubble, MangaExecutionProvider.DirectMl, null, 5, null),
            ]
        };

        var parsed = Parse(response);
        Assert.Empty(parsed.Regions);
        var observation = Assert.Single(parsed.OcrObservations);
        Assert.Equal(sound.Text, observation.Text);
        Assert.False(observation.RequiresReview);
        Assert.True(observation.IsOutsideBubbleSoundEffect);
        Assert.Throws<MangaTranslationException>(() => Parse(response with { Execution = response.Execution[..^1] }));
        Assert.Throws<MangaTranslationException>(() => Parse(response with { OcrObservations = [sound with { BubbleInstanceId = 1 }] }));
        Assert.Throws<MangaTranslationException>(() => Parse(response with
        {
            Regions = [new(sound.Text, "", 5, 5, 20, 35) { Id = 1, SourceRegionIds = [1] }]
        }));

        static MangaTranslationResponse Parse(MangaTranslationResponse value) => MangaTranslationService.ParseResponse(
            JsonSerializer.Serialize(value, MangaTranslationJsonContext.Default.MangaTranslationResponse), value.Width, value.Height);
    }

    [Fact]
    public void AmbiguousOutputsMarkEveryRegionAndKanaOnlyResidueDoesNotOverlay()
    {
        var page = new MangaOcrResult(100, 100,
            [new(1, 1, 5, 5, "賛成"), new(10, 10, 5, 5, "賛成"), new(20, 20, 5, 5, "反対"),
                new(30, 30, 5, 5, "ここはどこ？")]);
        var result = MangaTranslationWorker.BuildResponse(page, line => line == "ここはどこ？" ? "わからない" : "同意");
        Assert.All(result.Regions.Take(3), region => Assert.Equal(MangaTranslationRegionReview.Duplicate, region.Review));
        Assert.Equal(MangaTranslationRegionReview.SourceLanguageResidue, result.Regions[3].Review);
        Assert.Equal("", result.Regions[3].TranslatedText);
        Assert.Equal("わからない", result.Regions[3].RejectedOutput);
        Assert.Equal(MangaTranslationRegionReview.EmptyOrOverLimit, MangaTranslationWorker.ReviewOutput("原文", "  "));
        Assert.Equal(MangaTranslationRegionReview.Unchanged, MangaTranslationWorker.ReviewOutput("ＡＢＣ", "abc"));
        Assert.Equal(MangaTranslationRegionReview.SymbolOnly, MangaTranslationWorker.ReviewOutput("ガタンッ！", "！！！！"));
        Assert.Equal(MangaTranslationRegionReview.None, MangaTranslationWorker.ReviewOutput("…", "……"));
    }

    private const string BlankResponse = """{"schemaVersion":4,"width":3,"height":4,"execution":[{"stage":0,"provider":1,"milliseconds":1}],"regions":[]}""";

    [Fact]
    public async Task ProtocolProcessesTwoPagesAndRejectsInvalidJson()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        // 让含 Windows 换行的一帧正好是 1024 字节，父进程仍应在进程存活时返回。
        string frame = ("0 " + BlankResponse).PadRight(1022);
        await using var connection = ConnectWorker(
            $"while ($null -ne [Console]::ReadLine()) {{ [Console]::WriteLine('{frame}') }}");
        for (int i = 0; i < 2; i++)
        {
            var accepted = await connection.TranslateAsync($"page-{i}.png", 3, 4, timeout.Token);
            Assert.Empty(accepted.Regions);
            Assert.True(connection.IsUsable);
        }

        await using var invalid = ConnectWorker("[void][Console]::ReadLine(); [Console]::WriteLine('0 invalid-json')");
        var failure = await Assert.ThrowsAsync<MangaTranslationException>(() => invalid.TranslateAsync("page.png", 3, 4, timeout.Token));
        Assert.Contains("无法使用的结果", failure.Message);
    }

    [Fact]
    public async Task ScopedRequestsSendAReaderIdAndPageWithoutChangingTheSnapshotPath()
    {
        Guid reader = Guid.Parse("147643f0-34dd-485e-84f8-7a640bee2a99");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        await using var connection = ConnectWorker(
            $"$expected = 'page.png' + [char]9 + '{reader:N}' + [char]9 + '12' + [char]9 + '0'; " +
            $"if ([Console]::ReadLine() -eq $expected) {{ [Console]::WriteLine('0 {BlankResponse}') }} " +
            "else { [Console]::WriteLine('4') }");
        var result = await connection.TranslateAsync("page.png", 3, 4, timeout.Token, new(reader, 12));
        Assert.Empty(result.Regions);
    }

    [Fact]
    public async Task PriorPageMustBeDeliveredInTheSameReaderAndRemainUncanceled()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        Guid reader = Guid.Parse("147643f0-34dd-485e-84f8-7a640bee2a99");
        Guid other = Guid.Parse("0bbb4e70-4a5c-4965-9ff1-1cb2c74ab19f");
        await using var connection = ConnectWorker(
            "$expected = @(0, 1, 0, 0); foreach ($flag in $expected) { " +
            "if ([Console]::ReadLine().Split([char]9)[-1] -ne $flag) { [Console]::WriteLine('4'); break } " +
            $"[Console]::WriteLine('0 {BlankResponse}') }}");
        await connection.TranslateAsync("first.png", 3, 4, timeout.Token, new(reader, 1));
        using var second = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
        await connection.TranslateAsync("second.png", 3, 4, second.Token, new(reader, 2));
        await second.CancelAsync();
        await connection.TranslateAsync("third.png", 3, 4, timeout.Token, new(reader, 3));
        await connection.TranslateAsync("other.png", 3, 4, timeout.Token, new(other, 4));
    }

    [Fact]
    public async Task AcknowledgedCancellationKeepsTheWorkerForTheNextPage()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        await using var connection = ConnectWorker(
            "[void][Console]::ReadLine(); if ([Console]::ReadLine() -eq '') { [Console]::WriteLine('7') }; " +
            $"[void][Console]::ReadLine(); [Console]::WriteLine('0 {BlankResponse}'); [void][Console]::ReadLine()");
        using var page = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
        Task<MangaTranslationResponse> waiting = connection.TranslateAsync("old-page.png", 3, 4, page.Token);
        page.CancelAfter(TimeSpan.FromMilliseconds(350));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        Assert.True(connection.IsUsable);
        Assert.Empty((await connection.TranslateAsync("new-page.png", 3, 4, timeout.Token)).Regions);
    }

    [Fact]
    public async Task UnacknowledgedCancellationStopsTheWorkerAndCompletesPipeCleanup()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var stopwatch = Stopwatch.StartNew();
        await using var connection = ConnectWorker("[void][Console]::ReadLine(); Start-Sleep -Seconds 30");
        Task<MangaTranslationResponse> waiting = connection.TranslateAsync("page.png", 3, 4, timeout.Token);
        timeout.CancelAfter(TimeSpan.FromMilliseconds(350));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting.WaitAsync(TimeSpan.FromSeconds(4), TestContext.Current.CancellationToken));
        Assert.False(connection.IsUsable);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(4));
    }

    [Fact]
    public async Task ProtocolAcceptsSeveralStageFramesInTheSamePipeRead()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        await using var connection = ConnectWorker(
            "[void][Console]::ReadLine(); " +
            $"[Console]::Write('p 0 1' + [char]10 + 'p 1 2' + [char]10 + '0 {BlankResponse}' + [char]10); " +
            "[void][Console]::ReadLine()");
        Assert.Empty((await connection.TranslateAsync("page.png", 3, 4, token)).Regions);
    }

    [Fact]
    public async Task ReportedDeviceLossAllowsRecoveryOnlyForTheMatchingGpuStage()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        await using var connection = ConnectWorker(
            "[void][Console]::ReadLine(); [Console]::Write('p 1 2' + [char]10 + 'd 1' + [char]10); [void][Console]::ReadLine()");
        var lost = await Assert.ThrowsAsync<MangaWorkerRecoveryException>(
            () => connection.TranslateAsync("page.png", 3, 4, token));
        Assert.Equal(new MangaStageRecovery(MangaInferenceStage.Recognition, MangaGpuFailure.DeviceLost), lost.RecoverOnCpu);
        Assert.False(connection.IsUsable);

        await using var mismatched = ConnectWorker(
            "[void][Console]::ReadLine(); [Console]::Write('p 1 0' + [char]10 + 'd 1' + [char]10); [void][Console]::ReadLine()");
        await Assert.ThrowsAsync<MangaTranslationException>(() => mismatched.TranslateAsync("page.png", 3, 4, token));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NativeGpuExitOnlyDowngradesFromAnExplicitDeviceLossSignal(bool reportedLost)
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        string diagnostic = reportedLost
            ? "[Console]::Error.WriteLine('ggml_vulkan: device lost on fixture'); " : "";
        await using var connection = ConnectWorker(
            "[void][Console]::ReadLine(); [Console]::WriteLine('p 3 2'); " + diagnostic +
            "[Environment]::Exit(-1073741819)");
        var failure = await Assert.ThrowsAsync<MangaWorkerRecoveryException>(
            () => connection.TranslateAsync("page.png", 3, 4, token));
        Assert.Equal(reportedLost ? new MangaStageRecovery(MangaInferenceStage.Translation, MangaGpuFailure.DeviceLost) : null,
            failure.RecoverOnCpu);
        Assert.False(connection.IsUsable);
    }

    [Fact]
    public async Task NativeExitDuringConcurrentPreparationRestartsWithoutDowngrading()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        await using var connection = ConnectWorker(
            "[void][Console]::ReadLine(); [Console]::Write('p 0 1' + [char]10 + 'p jmanga' + [char]10 + 'p 1 2' + [char]10); " +
            "[Console]::Error.WriteLine('ggml_vulkan: device lost on fixture'); [Environment]::Exit(-1073741819)",
            MangaTranslationModelOption.Find(MangaTranslationModelOption.JMangaId));
        var failure = await Assert.ThrowsAsync<MangaWorkerRecoveryException>(
            () => connection.TranslateAsync("page.png", 3, 4, token));
        Assert.Null(failure.RecoverOnCpu);
        Assert.False(connection.IsUsable);
    }

    private static MangaTranslationModelOption TestModel { get; } = new("test-model", "Test model", "test.gguf", 1);

    private static MangaTranslationConnection ConnectWorker(string script, MangaTranslationModelOption? model = null)
    {
        return new MangaTranslationConnection(WorkerProcess(script),
            new MangaTranslationBackendPaths("runtime", "models", model ?? TestModel, "verified"));
    }

    private static ProcessStartInfo WorkerProcess(string script)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            StandardInputEncoding = MangaTranslationWorker.PipeEncoding,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
        };
        start.ArgumentList.Add("-NoProfile");
        start.ArgumentList.Add("-NonInteractive");
        start.ArgumentList.Add("-EncodedCommand");
        start.ArgumentList.Add(Convert.ToBase64String(Encoding.Unicode.GetBytes(script)));
        return start;
    }
}
