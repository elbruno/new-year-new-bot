// Goal: Export content-free observations from native chat and agent instrumentation.
// Responsibilities: Preserve native timing and metadata while excluding content and exception events.
// How it works: A request-local listener projects only admitted native spans onto the existing OTLP pipeline.
using System.Diagnostics;

namespace StackChan.RobotHub;

internal sealed class VoiceGenAiTelemetry : IDisposable
{
    internal const string NativeSourceName = "StackChan.Voice.GenAI.Private";
    internal const string SourceName = "StackChan.Voice.GenAI";
    private static readonly ActivitySource Activities = new(SourceName);
    private readonly Activity? parent = Activity.Current;
    private readonly Dictionary<Activity, Activity> spans = new();
    private readonly ActivityListener listener;

    internal VoiceGenAiTelemetry()
    {
        listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == NativeSourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStarted = Start,
            ActivityStopped = Complete
        };
        ActivitySource.AddActivityListener(listener);
    }

    private void Start(Activity raw)
    {
        lock (spans)
        {
            Activity? ancestor = raw.Parent;
            while (ancestor is not null && ancestor != parent && !spans.ContainsKey(ancestor))
                ancestor = ancestor.Parent;
            if (parent is not null ? ancestor is null : raw.Parent is not null && ancestor is null) return;
            if (spans.Count >= 8) return;
            ActivityContext context = raw.Parent is not null && spans.TryGetValue(raw.Parent, out var safeParent)
                ? safeParent.Context : parent?.Context ?? default;
            Activity? previous = Activity.Current;
            try
            {
                var safe = Activities.StartActivity("gen_ai", raw.Kind, context, startTime: raw.StartTimeUtc);
                if (safe is not null) spans.Add(raw, safe);
            }
            finally { Activity.Current = previous; }
        }
    }

    private void Complete(Activity raw)
    {
        lock (spans)
        {
            if (!spans.Remove(raw, out var safe)) return;
            if (raw.GetTagItem("gen_ai.operation.name") is string operation &&
                operation is "chat" or "invoke_agent") safe.DisplayName = operation;
            foreach (string key in new[]
            {
                "gen_ai.operation.name", "gen_ai.provider.name", "gen_ai.request.model",
                "gen_ai.response.model", "gen_ai.agent.name"
            })
                if (raw.GetTagItem(key) is string value && FoundryVoiceSettings.SafeDeployment(value) is not null)
                    safe.SetTag(key, value);
            foreach (string key in new[] { "gen_ai.usage.input_tokens", "gen_ai.usage.output_tokens" })
                if (raw.GetTagItem(key) is long value && value >= 0) safe.SetTag(key, value);
                else if (raw.GetTagItem(key) is int count && count >= 0) safe.SetTag(key, (long)count);
            safe.SetStatus(raw.Status);
            safe.SetEndTime(raw.StartTimeUtc + raw.Duration);
            Activity? previous = Activity.Current;
            try { safe.Dispose(); }
            finally { Activity.Current = previous; }
        }
    }

    public void Dispose()
    {
        listener.Dispose();
        lock (spans)
        {
            foreach (var safe in spans.Values) safe.Dispose();
            spans.Clear();
        }
    }
}
