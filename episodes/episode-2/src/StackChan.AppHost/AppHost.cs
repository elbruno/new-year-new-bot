// Goal: Orchestrate the Episode 02 voice conversation.
// Responsibilities: Pass optional Foundry agent settings, bounded timeouts, and telemetry consent.
// How it works: Aspire starts RobotHub and the interactive console with local configuration.
using Aspire.Hosting;
using Microsoft.Extensions.Configuration;

var builder = DistributedApplication.CreateBuilder(args);
builder.Configuration.AddUserSecrets(typeof(Program).Assembly, optional: true);
builder.Configuration.AddEnvironmentVariables();
builder.Configuration.AddCommandLine(args);

var address = builder.AddParameter("robot-ip", "", secret: true).AsOptional();
var voice = builder.AddParameter("voice-provider", "Mock");
var foundryAgentName = builder.Configuration["Parameters:foundry-agent-name"] is null
    ? builder.AddParameter("foundry-agent-name", "", secret: true).AsOptional()
    : builder.AddParameter("foundry-agent-name", secret: true);
var foundryAgentVersion = builder.Configuration["Parameters:foundry-agent-version"] is null
    ? builder.AddParameter("foundry-agent-version", "", secret: true).AsOptional()
    : builder.AddParameter("foundry-agent-version", secret: true);
var project = builder.AddParameter("foundry-project-endpoint", "", secret: true).AsOptional();
var chat = builder.AddParameter("foundry-chat-deployment", "", secret: true).AsOptional();
var audio = builder.AddParameter("foundry-audio-endpoint", "", secret: true).AsOptional();
var transcription = builder.AddParameter("foundry-transcription-deployment", "", secret: true).AsOptional();
var tts = builder.AddParameter("foundry-tts-deployment", "", secret: true).AsOptional();
var voiceName = builder.AddParameter("foundry-tts-voice", "coral", secret: true);
bool richTelemetryEnabled = false;
if (builder.Configuration["Voice:Telemetry:EnableSensitiveData"] is string telemetrySetting &&
    !bool.TryParse(telemetrySetting, out richTelemetryEnabled))
    throw new InvalidOperationException(
        "Voice:Telemetry:EnableSensitiveData must be true or false. Keep it false unless you explicitly opt in locally.");

var robotHub = builder.AddDotnetProject("robothub",
        "../RobotHub/StackChan.RobotHub/StackChan.RobotHub.csproj")
    .WithHttpEndpoint()
    .WithEnvironment("ASPNETCORE_ENVIRONMENT", "Development")
    .WithEnvironment("OTEL_INSTRUMENTATION_GENAI_CAPTURE_MESSAGE_CONTENT",
        richTelemetryEnabled ? "true" : "false")
    .WithEnvironment("Voice__Telemetry__EnableSensitiveData",
        richTelemetryEnabled ? "true" : "false")
    .WithEnvironment("Voice__ConnectedTimeoutSeconds", "45")
    .WithEnvironment("Voice__Provider", voice)
    .WithEnvironment("Voice__Foundry__ProjectEndpoint", project)
    .WithEnvironment("Voice__Foundry__ChatDeployment", chat)
    .WithEnvironment("Voice__Foundry__AudioEndpoint", audio)
    .WithEnvironment("Voice__Foundry__TranscriptionDeployment", transcription)
    .WithEnvironment("Voice__Foundry__TtsDeployment", tts)
    .WithEnvironment("Voice__Foundry__TtsVoice", voiceName)
    .WithEnvironment("Voice__Foundry__AgentName", foundryAgentName)
    .WithEnvironment("Voice__Foundry__AgentVersion", foundryAgentVersion)
    .WithHttpHealthCheck("/health");

#pragma warning disable ASPIRETERMINAL001
builder.AddDotnetProject("consoledemo", "../RobotClient/StackChan.ConsoleDemo/StackChan.ConsoleDemo.csproj")
    .WithReference(robotHub)
    .WithEnvironment("STACKCHAN_BACKEND_URL", robotHub.GetEndpoint("http"))
    .WithEnvironment("STACKCHAN_CONNECTED_TIMEOUT_SECONDS", "45")
    .WithEnvironment("STACKCHAN_ASPIRE", "true")
    .WithEnvironment("ROBOT_IP", address)
    .WaitFor(robotHub)
    .WithTerminal();
#pragma warning restore ASPIRETERMINAL001

builder.Build().Run();
