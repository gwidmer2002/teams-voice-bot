using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using TeamsVoiceBot.Media;

namespace TeamsVoiceBot.Tests;

public sealed class OpenAiConversationServiceTests
{
    private sealed record CapturedRequest(string Url, string? Authorization, string? ApiKeyHeader, string Body);

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _responder;

        public StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
        {
            _responder = responder;
        }

        public List<CapturedRequest> Requests { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content == null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            string? apiKeyHeader = request.Headers.TryGetValues("api-key", out var values) ? values.FirstOrDefault() : null;
            Requests.Add(new CapturedRequest(
                request.RequestUri!.ToString(),
                request.Headers.Authorization?.ToString(),
                apiKeyHeader,
                body));

            return _responder(request);
        }
    }

    private static AppSettings BaseSettings(BotMode mode = BotMode.Assistant)
    {
        return new AppSettings
        {
            Mode = mode,
            LlmEndpoint = "https://llm.example.test/v1/chat/completions",
            LlmApiKey = "test-key",
            LlmModel = "gpt-test",
            LlmSystemPrompt = "Tu es un test.",
            LlmMaxTokens = 120,
            LlmHistoryTurns = 6,
            LlmTimeoutSeconds = 10,
        };
    }

    private static HttpResponseMessage JsonResponse(HttpStatusCode status, string json)
    {
        return new HttpResponseMessage(status)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };
    }

    private static string CompletionJson(string content)
    {
        return JsonSerializer.Serialize(new
        {
            choices = new[] { new { message = new { role = "assistant", content } } },
        });
    }

    [Fact]
    public async Task RespondAsync_SendsBearerRequestAndReturnsTrimmedReply()
    {
        var handler = new StubHandler(_ => JsonResponse(HttpStatusCode.OK, CompletionJson("  Bonjour !  ")));
        var service = new OpenAiConversationService(new HttpClient(handler), BaseSettings(), NullLogger<OpenAiConversationService>.Instance);

        var reply = await service.RespondAsync("Salut", "fr");

        Assert.Equal("Bonjour !", reply);
        var request = Assert.Single(handler.Requests);
        Assert.Equal("https://llm.example.test/v1/chat/completions", request.Url);
        Assert.Equal("Bearer test-key", request.Authorization);

        using var document = JsonDocument.Parse(request.Body);
        var root = document.RootElement;
        Assert.Equal("gpt-test", root.GetProperty("model").GetString());
        Assert.Equal(120, root.GetProperty("max_tokens").GetInt32());
        var messages = root.GetProperty("messages").EnumerateArray().ToList();
        Assert.Equal(2, messages.Count);
        Assert.Equal("system", messages[0].GetProperty("role").GetString());
        Assert.Equal("user", messages[1].GetProperty("role").GetString());
        Assert.Equal("Salut", messages[1].GetProperty("content").GetString());
    }

    [Fact]
    public async Task RespondAsync_UsesCustomApiKeyHeaderWhenConfigured()
    {
        var settings = BaseSettings();
        settings.LlmApiKeyHeader = "api-key";
        var handler = new StubHandler(_ => JsonResponse(HttpStatusCode.OK, CompletionJson("OK")));
        var service = new OpenAiConversationService(new HttpClient(handler), settings, NullLogger<OpenAiConversationService>.Instance);

        var reply = await service.RespondAsync("Bonjour", "fr");

        Assert.Equal("OK", reply);
        var request = Assert.Single(handler.Requests);
        Assert.Null(request.Authorization);
        Assert.Equal("test-key", request.ApiKeyHeader);
    }

    [Fact]
    public async Task RespondAsync_KeepsHistoryAndTrimsToConfiguredTurns()
    {
        var settings = BaseSettings();
        settings.LlmHistoryTurns = 1;
        var handler = new StubHandler(_ => JsonResponse(HttpStatusCode.OK, CompletionJson("Réponse")));
        var service = new OpenAiConversationService(new HttpClient(handler), settings, NullLogger<OpenAiConversationService>.Instance);

        await service.RespondAsync("Question 1", "fr");
        await service.RespondAsync("Question 2", "fr");
        await service.RespondAsync("Question 3", "fr");

        var lastBody = handler.Requests[2].Body;
        using var document = JsonDocument.Parse(lastBody);
        var messages = document.RootElement.GetProperty("messages").EnumerateArray()
            .Select(m => (Role: m.GetProperty("role").GetString()!, Content: m.GetProperty("content").GetString()!))
            .ToList();

        Assert.Equal(
            new[]
            {
                ("system", "Tu es un test."),
                ("user", "Question 2"),
                ("assistant", "Réponse"),
                ("user", "Question 3"),
            },
            messages);
    }

    [Fact]
    public async Task RespondAsync_OnHttpError_ReturnsNullAndDoesNotGrowHistory()
    {
        var callCount = 0;
        var handler = new StubHandler(_ =>
        {
            callCount++;
            return callCount == 2
                ? JsonResponse(HttpStatusCode.InternalServerError, "{\"error\":\"boom\"}")
                : JsonResponse(HttpStatusCode.OK, CompletionJson($"Réponse {callCount}"));
        });
        var service = new OpenAiConversationService(new HttpClient(handler), BaseSettings(), NullLogger<OpenAiConversationService>.Instance);

        Assert.Equal("Réponse 1", await service.RespondAsync("Question 1", "fr"));
        Assert.Null(await service.RespondAsync("Question 2", "fr"));
        Assert.Equal("Réponse 3", await service.RespondAsync("Question 3", "fr"));

        // La question en échec ne doit pas être conservée dans l'historique.
        using var document = JsonDocument.Parse(handler.Requests[2].Body);
        var contents = document.RootElement.GetProperty("messages").EnumerateArray()
            .Select(m => m.GetProperty("content").GetString())
            .ToList();

        Assert.Equal(new[] { "Tu es un test.", "Question 1", "Réponse 1", "Question 3" }, contents);
    }

    [Fact]
    public async Task RespondAsync_WithInvalidJson_ReturnsNull()
    {
        var handler = new StubHandler(_ => JsonResponse(HttpStatusCode.OK, "pas du json"));
        var service = new OpenAiConversationService(new HttpClient(handler), BaseSettings(), NullLogger<OpenAiConversationService>.Instance);

        Assert.Null(await service.RespondAsync("Bonjour", "fr"));
    }

    [Fact]
    public async Task RespondAsync_WithEmptyContent_ReturnsNull()
    {
        var handler = new StubHandler(_ => JsonResponse(HttpStatusCode.OK, CompletionJson("   ")));
        var service = new OpenAiConversationService(new HttpClient(handler), BaseSettings(), NullLogger<OpenAiConversationService>.Instance);

        Assert.Null(await service.RespondAsync("Bonjour", "fr"));
    }

    [Fact]
    public async Task RespondAsync_WhenTimeout_ReturnsNull()
    {
        var settings = BaseSettings();
        settings.LlmTimeoutSeconds = 1;
        var handler = new DelayingHandler(TimeSpan.FromSeconds(10));
        var service = new OpenAiConversationService(new HttpClient(handler), settings, NullLogger<OpenAiConversationService>.Instance);

        Assert.Null(await service.RespondAsync("Bonjour", "fr"));
    }

    [Fact]
    public async Task RespondAsync_WithBlankInput_ReturnsNullWithoutCallingLlm()
    {
        var handler = new StubHandler(_ => JsonResponse(HttpStatusCode.OK, CompletionJson("OK")));
        var service = new OpenAiConversationService(new HttpClient(handler), BaseSettings(), NullLogger<OpenAiConversationService>.Instance);

        Assert.Null(await service.RespondAsync("   ", "fr"));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task RespondAsync_InEnglish_AddsEnglishInstructionToSystemMessages()
    {
        var handler = new StubHandler(_ => JsonResponse(HttpStatusCode.OK, CompletionJson("Hello!")));
        var service = new OpenAiConversationService(new HttpClient(handler), BaseSettings(), NullLogger<OpenAiConversationService>.Instance);

        var reply = await service.RespondAsync("Hello", "en");

        Assert.Equal("Hello!", reply);
        using var document = JsonDocument.Parse(Assert.Single(handler.Requests).Body);
        var messages = document.RootElement.GetProperty("messages").EnumerateArray()
            .Select(m => (Role: m.GetProperty("role").GetString(), Content: m.GetProperty("content").GetString()))
            .ToList();
        Assert.Equal(("system", "Tu es un test."), messages[0]);
        Assert.Equal(("system", "Always answer in English."), messages[1]);
        Assert.Equal(("user", "Hello"), messages[2]);
    }

    private sealed class DelayingHandler : HttpMessageHandler
    {
        private readonly TimeSpan _delay;

        public DelayingHandler(TimeSpan delay)
        {
            _delay = delay;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Task.Delay(_delay, cancellationToken);
            return JsonResponse(HttpStatusCode.OK, CompletionJson("trop tard"));
        }
    }
}
