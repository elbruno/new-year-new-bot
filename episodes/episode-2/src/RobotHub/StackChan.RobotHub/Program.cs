// Goal: Host the Episode 02 voice conversation endpoint.
// Responsibilities: Register the selected voice provider and shared telemetry.
// How it works: ASP.NET Core accepts bounded WAV turns and exposes health checks.
using StackChan.RobotHub;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();
builder.Services.AddVoiceConversation(builder.Configuration);

var app = builder.Build();
app.MapVoiceConversation();
app.MapDefaultEndpoints();
app.Run();
