// Goal: Illustrate Agent Framework instructions, a tool and RunAsync without a provider.
// Responsibilities: Exercise an in-memory scripted chat client and one fictional function.
// How it works: A scripted function call and result traverse the real agent framework.
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using System.Runtime.CompilerServices;

var tool = AIFunctionFactory.Create((Func<string>)GetFictionalStatus);
using var chat = new ScriptedChatClient(tool.Name);
AIAgent agent = new ChatClientAgent(chat, instructions: "Use the fictional status tool.", tools: [tool]);
var response = await agent.RunAsync("What is the fictional robot status?");
if (chat.Calls != 2 || !response.ToString().Contains("simulated: idle", StringComparison.Ordinal))
    throw new InvalidOperationException("The synthetic agent/tool round trip failed.");
Console.WriteLine(response);
Console.WriteLine("PASS: scripted agent/tool round trip (no model or device)");

static string GetFictionalStatus() => "simulated: idle";

public sealed class ScriptedChatClient(string toolName) : IChatClient
{
    public int Calls { get; private set; }
    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Calls++;
        var all = messages.ToArray();
        if (Calls == 1)
        {
            if (options?.Tools?.Any(t => t.Name == toolName) != true || options.Instructions != "Use the fictional status tool.")
                throw new InvalidOperationException("Agent instructions or tool were not supplied.");
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant,
                [new FunctionCallContent("call-1", toolName, new Dictionary<string, object?>())])));
        }
        var result = all.SelectMany(m => m.Contents).OfType<FunctionResultContent>().Single();
        return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, $"Tool returned {result.Result}")));
    }
    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await Task.CompletedTask;
        throw new NotSupportedException("Streaming is not part of this sample.");
#pragma warning disable CS0162
        yield break;
#pragma warning restore CS0162
    }
    public object? GetService(Type serviceType, object? serviceKey = null) => null;
    public void Dispose() { }
}
