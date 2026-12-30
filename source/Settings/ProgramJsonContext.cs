using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

using SolventiusHarness.Backend;
using SolventiusHarness.Core;
using SolventiusHarness.Tools;

namespace SolventiusHarness;

[JsonSerializable(typeof(ChatRequest))]
[JsonSerializable(typeof(ChatResponse))]
[JsonSerializable(typeof(HarnessSettings))]
[JsonSerializable(typeof(ModelThinking))]
[JsonSerializable(typeof(ChatTemplateKwargs))]
[JsonSerializable(typeof(Dictionary<string, JsonElement>))]
[JsonSerializable(typeof(Dictionary<string, string>))]
[JsonSerializable(typeof(SearchProvider_Forget.SearchResponse4get))]
[JsonSerializable(typeof(SearchProvider_SearXNG.SearchResponseXNG))]
[JsonSerializable(typeof(ServerModelDataSet))]
[JsonSerializable(typeof(OllamaVersion))]
[JsonSerializable(typeof(OllamaModelList))]
[JsonSerializable(typeof(OllamaModel))]
[JsonSerializable(typeof(LmStudioModelList))]
[JsonSerializable(typeof(GeminiModelList))]
[JsonSerializable(typeof(GeminiModel))]
[JsonSerializable(typeof(AnthropicModelList))]
[JsonSerializable(typeof(AnthropicModel))]
[JsonSerializable(typeof(GitHubRelease))]
[JsonSerializable(typeof(List<GitHubRelease>))]
[JsonSerializable(typeof(UpdateCheckState))]
[JsonSerializable(typeof(SessionRecord))]

internal partial class ProgramJsonContext : JsonSerializerContext;

internal static class Json
{
    internal static readonly ProgramJsonContext Api = new(
        new JsonSerializerOptions
        {
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        }
    );

    internal static readonly ProgramJsonContext Settings = new(
        new JsonSerializerOptions
        {
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
            WriteIndented = true,
        }
    );
}