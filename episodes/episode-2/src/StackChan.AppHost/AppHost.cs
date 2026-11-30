// Goal: Orchestrate the Episode 02 voice conversation.
// Responsibilities: Pass local configuration to RobotHub and the interactive console.
// How it works: Aspire starts the backend and opens ConsoleDemo in a native terminal.
using Aspire.Hosting;
using Microsoft.Extensions.Configuration;

var builder = DistributedApplication.CreateBuilder(args);
builder.Configuration.AddUserSecrets(typeof(Program).Assembly, optional: true);
builder.Configuration.AddEnvironmentVariables();
builder.Configuration.AddCommandLine(args);

var address = builder.AddParameter("robot-ip", "", secret: true).AsOptional();
var voice = builder.AddParameter("voice-provider", "Mock");
var project = builder.AddParameter("foundry-project-endpoint", "", secret: true).AsOptional();
var chat = builder.AddParameter("foundry-chat-deployment", "", secret: true).AsOptional();
var audio = builder.AddParameter("foundry-audio-endpoint", "", secret: true).AsOptional();
var transcription = builder.AddParameter("foundry-transcription-deployment", "", secret: true).AsOptional();
var tts = builder.AddParameter("foundry-tts-deployment", "", secret: true).AsOptional();
var voiceName = builder.AddParameter("foundry-tts-voice", "coral", secret: true);

var robotHub = builder.AddDotnetProject("robothub",
        "../RobotHub/StackChan.RobotHub/StackChan.RobotHub.csproj")
    .WithHttpEndpoint()
    .WithEnvironment("ASPNETCORE_ENVIRONMENT", "Development")
    .WithEnvironment("OTEL_INSTRUMENTATION_GENAI_CAPTURE_MESSAGE_CONTENT", "false")
    .WithEnvironment("Voice__Provider", voice)
    .WithEnvironment("Voice__Foundry__ProjectEndpoint", project)
    .WithEnvironment("Voice__Foundry__ChatDeployment", chat)
    .WithEnvironment("Voice__Foundry__AudioEndpoint", audio)
    .WithEnvironment("Voice__Foundry__TranscriptionDeployment", transcription)
    .WithEnvironment("Voice__Foundry__TtsDeployment", tts)
    .WithEnvironment("Voice__Foundry__TtsVoice", voiceName)
    .WithHttpHealthCheck("/health");

#pragma warning disable ASPIRETERMINAL001
builder.AddDotnetProject("consoledemo", "../RobotClient/StackChan.ConsoleDemo/StackChan.ConsoleDemo.csproj")
    .WithReference(robotHub)
    .WithEnvironment("STACKCHAN_BACKEND_URL", robotHub.GetEndpoint("http"))
    .WithEnvironment("STACKCHAN_ASPIRE", "true")
    .WithEnvironment("ROBOT_IP", address)
    .WaitFor(robotHub)
    .WithTerminal();
#pragma warning restore ASPIRETERMINAL001

builder.Build().Run();
