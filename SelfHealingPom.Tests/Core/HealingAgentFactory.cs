using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using OllamaSharp;
using OpenAI.Chat;
using SelfHealingPom.Configuration;
using System.ClientModel;

namespace SelfHealingPom.Core;

public interface IHealingAgentFactory
{
    AIAgent Create(HealingOptions options, string instructions);
}

public sealed class HealingAgentFactory : IHealingAgentFactory
{
    private readonly HttpClient? _ollamaHttp;

    public HealingAgentFactory(HttpClient? ollamaHttp = null)
    {
        _ollamaHttp = ollamaHttp;
    }

    public AIAgent Create(HealingOptions options, string instructions)
    {
        return options.Provider switch
        {
            LlmProvider.Ollama => CreateOllamaAgent(options, instructions),
            LlmProvider.OpenAI => CreateOpenAIAgent(options, instructions),
            _ => throw new ArgumentOutOfRangeException(nameof(options.Provider), options.Provider, "Unsupported healing LLM provider.")
        };
    }

    private AIAgent CreateOllamaAgent(HealingOptions options, string instructions)
    {
        var endpoint = NormalizeOllamaEndpoint(options.Endpoint);
        IChatClient chatClient;
        if (_ollamaHttp is null)
        {
            chatClient = new OllamaApiClient(endpoint, options.Model);
        }
        else
        {
            _ollamaHttp.BaseAddress ??= endpoint;
            chatClient = new OllamaApiClient(_ollamaHttp, options.Model, null);
        }

        return chatClient.AsAIAgent(
            instructions: instructions,
            name: "locator-healer",
            description: "Repairs broken Playwright locators using the live DOM.");
    }

    private static AIAgent CreateOpenAIAgent(HealingOptions options, string instructions)
    {
        var apiKey = Environment.GetEnvironmentVariable(options.ApiKeyEnvironmentVariable);
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new InvalidOperationException(
                $"Set the {options.ApiKeyEnvironmentVariable} environment variable to use the OpenAI healing provider.");

        var clientOptions = new OpenAI.OpenAIClientOptions();
        if (!string.IsNullOrWhiteSpace(options.Endpoint))
            clientOptions.Endpoint = new Uri(options.Endpoint);

        var chatClient = new ChatClient(
            options.Model,
            new ApiKeyCredential(apiKey),
            clientOptions);

        return chatClient
            .AsIChatClient()
            .AsAIAgent(
                instructions: instructions,
                name: "locator-healer",
                description: "Repairs broken Playwright locators using the live DOM.");
    }

    private static Uri NormalizeOllamaEndpoint(string endpoint)
    {
        var uri = new Uri(endpoint);
        var path = uri.AbsolutePath;
        if (path.EndsWith("/api/chat", StringComparison.OrdinalIgnoreCase))
            path = path[..^"/api/chat".Length];
        else if (path.EndsWith("/api", StringComparison.OrdinalIgnoreCase))
            path = path[..^"/api".Length];

        return new UriBuilder(uri) { Path = string.IsNullOrEmpty(path) ? "/" : path }.Uri;
    }
}
