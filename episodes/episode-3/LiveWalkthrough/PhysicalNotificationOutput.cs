// Goal: Deliver a validated proactive notification through supported StackChan capabilities.
// Responsibilities: Bind output to firmware 0.8.5, check idle state, and deliver bounded notification cues.
// How it works: It verifies boot, STOP and command receipts before using existing checked actions.
using StackChan.RobotClient;

internal sealed class PhysicalNotificationOutput(StackChanClient robot, bool expressive = false, bool lights = false,
    string color = "#FF0000")
{
    private const string RequiredFirmware = "0.8.5";
    private uint bootId;
    internal StackChanClient Robot => robot;
    internal uint BootId => bootId;
    internal bool Expressive => expressive;

    internal async Task InitializeAsync(CancellationToken cancellationToken)
    {
        RobotVersion version = await robot.GetVersionAsync(cancellationToken);
        if (!string.Equals(version.FirmwareVersion, RequiredFirmware, StringComparison.Ordinal))
            throw new InvalidOperationException("physical_notification_requires_firmware_0_8_5");

        RobotStatus status = await robot.GetStatusAsync(cancellationToken);
        if (!string.Equals(status.FirmwareVersion, RequiredFirmware, StringComparison.Ordinal) ||
            !status.Capabilities.Contains("important", StringComparer.Ordinal))
            throw new InvalidOperationException("physical_notification_capability_unavailable");
        bootId = status.BootId;
    }

    internal async Task<RobotTouchCursor> AlertAsync(CancellationToken cancellationToken, bool requireNoStop = false)
    {
        RobotStatus status = await robot.GetStatusAsync(cancellationToken);
        VerifyBoot(status);
        if (requireNoStop && (status.Quiet || status.StopReceipt is not null))
            throw new InvalidOperationException("robot_stop_or_quiet_active");
        if (!status.Capabilities.Contains("important", StringComparer.Ordinal))
            throw new InvalidOperationException("physical_notification_capability_unavailable");

        OperationalEventPage events = await robot.GetOperationalEventsAsync(
            cancellationToken: cancellationToken);
        if (events.BootId != bootId)
            throw new InvalidOperationException("robot_boot_changed");
        RobotResult<RobotStatus> result = await robot.PerformAsync(
            RobotAction.Important, cancellationToken: cancellationToken, requireNoStop: requireNoStop);
        if (result.Value.BootId != bootId)
            throw new RobotException("Robot boot changed after the attention action. Do not retry.",
                result.StatusCode, "robot_boot_changed", outcomeUncertain: true);
        return new(bootId, events.LatestSeq);
    }

    internal async Task<bool> IsIdleForAutomaticNotificationAsync(CancellationToken cancellationToken)
    {
        RobotStatus status = await GetStatusAsync(cancellationToken);
        if (status.Quiet || status.StopReceipt is not null ||
            status.Command is { State: not ("completed" or "canceled" or "cancelled" or "failed" or "rejected") }) return false;
        MicrophoneCaptureReceipt microphone = await robot.GetMicrophoneCaptureAsync(cancellationToken: cancellationToken);
        if (microphone.BootId != bootId || microphone.State is not
            ("idle" or "completed" or "no_speech" or "canceled" or "failed")) return false;
        AudioState audio = await robot.GetCurrentAudioStateAsync(cancellationToken);
        if (audio.BootId != bootId || audio.State is not ("idle" or "completed" or "canceled" or "failed"))
            return false;
        ExpressionState expression = await robot.GetExpressionAsync(cancellationToken: cancellationToken);
        return expression.BootId == bootId && expression.State is not ("queued" or "active" or "canceling") &&
            !expression.RestorationPending && expression.MotionSettlement is (null or "not_requested" or "not_started" or "stationary_reported") &&
            expression.Cancellation is (null or "not_requested" or "not_needed" or "settled");
    }

    internal async Task<bool> BeginAttentionLightsAsync(CancellationToken cancellationToken)
    {
        if (!lights) return false;
        RobotStatus status = await GetStatusAsync(cancellationToken);
        EnsureNotStopped(status);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var rgb = await robot.SetRgbAsync(color, 20000, cancellationToken);
            if (rgb.Value.BootId != bootId)
                throw new RobotException("RGB boot changed; outcome uncertain.", code: "rgb_uncertain", outcomeUncertain: true);
            return true;
        }
        catch (RobotException exception) when (!exception.OutcomeUncertain && exception.StatusCode is
            System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.MethodNotAllowed or
            System.Net.HttpStatusCode.Conflict)
        {
            // Optional lighting is unavailable or owned by another effect; do not retry.
            return false;
        }
        catch (RobotException exception) when (exception.StatusCode == System.Net.HttpStatusCode.ServiceUnavailable &&
            exception.Code == "rgb_unavailable")
        {
            return false;
        }
    }

    internal async Task<bool> ExpressiveAttentionAsync(CancellationToken cancellationToken)
    {
        RobotStatus status = await GetStatusAsync(cancellationToken);
        EnsureNotStopped(status);
        if (!status.Capabilities.Contains("nod", StringComparer.Ordinal) ||
            status.Motion is not { State: "ready", Mode: "normal", ConfigRevision: > 0 })
            return false;
        CommandReceipt? attention = status.Command;
        if (attention is null || attention.Action != "important")
            throw new RobotException("Attention command identity changed.", code: "attention_uncertain", outcomeUncertain: true);
        await WaitForCommandAsync(attention, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        RobotResult<RobotStatus> accepted;
        try
        {
            accepted = await robot.PerformAsync(RobotAction.Nod, 5000, cancellationToken, requireNoStop: true);
        }
        catch (RobotException exception) when (!exception.OutcomeUncertain && exception.Code is
            "motion_limit" or "motion_duration_too_short" or "unsupported_action")
        {
            status = await GetStatusAsync(cancellationToken);
            EnsureNotStopped(status);
            if (status.Motion?.State != "ready") throw;
            return false;
        }
        if (accepted.Value.BootId != bootId || accepted.Value.Command is null)
            throw new RobotException("Motion receipt changed; outcome uncertain.", code: "motion_uncertain", outcomeUncertain: true);
        await WaitForCommandAsync(accepted.Value.Command, cancellationToken, requireMotionReady: true);
        return true;
    }

    private async Task WaitForCommandAsync(CommandReceipt expected, CancellationToken cancellationToken,
        bool requireMotionReady = false)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(7));
        try
        {
            while (true)
            {
                RobotStatus status = await GetStatusAsync(deadline.Token);
                EnsureNotStopped(status);
                CommandReceipt? current = status.Command;
                if (current is null || current.CommandId != expected.CommandId || current.Action != expected.Action)
                    throw new RobotException("Command identity changed; outcome uncertain.", code: "command_uncertain", outcomeUncertain: true);
                if (current.State == "completed" && (!requireMotionReady || status.Motion?.State == "ready")) return;
                if (current.State is "failed" or "rejected" or "canceled" or "cancelled")
                    throw new RobotException("Command did not complete safely.", code: "command_failed", outcomeUncertain: true);
                await Task.Delay(100, deadline.Token);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new RobotException("Command completion is unconfirmed.", code: "command_uncertain", outcomeUncertain: true);
        }
    }

    private static void EnsureNotStopped(RobotStatus status)
    {
        if (status.Quiet || status.StopReceipt is not null)
            throw new RobotException("STOP or quiet mode prevents notification output.", code: "stop_detected");
    }

    internal async Task WaitForTouchAcknowledgementAsync(RobotTouchCursor cursor,
        CancellationToken cancellationToken)
    {
        if (cursor.BootId != bootId) throw new InvalidOperationException("robot_boot_changed");
        uint after = cursor.After;
        while (true)
        {
            OperationalEventPage page = await robot.GetOperationalEventsAsync(
                cursor.BootId, after, limit: 8, cancellationToken: cancellationToken);
            foreach (OperationalEventEntry entry in page.Entries)
            {
                if (IsAcknowledgement(entry)) return;
            }
            after = page.NextAfter;
            if (!page.HasMore) await Task.Delay(TimeSpan.FromMilliseconds(150), cancellationToken);
        }
    }

    internal async Task ReturnToIdleAsync(CancellationToken cancellationToken, bool requireNoStop = false)
    {
        RobotStatus status = await robot.GetStatusAsync(cancellationToken);
        VerifyBoot(status);
        if (requireNoStop && status.StopReceipt is not null)
            throw new InvalidOperationException("robot_stop_active");
        RobotResult<RobotStatus> result = await robot.PerformAsync(
            RobotAction.Neutral, cancellationToken: cancellationToken, requireNoStop: requireNoStop);
        if (result.Value.BootId != bootId)
            throw new RobotException("Robot boot changed after the idle action. Do not retry.",
                result.StatusCode, "robot_boot_changed", outcomeUncertain: true);
    }

    internal async Task<RobotStatus> GetStatusAsync(CancellationToken cancellationToken)
    {
        RobotStatus status = await robot.GetStatusAsync(cancellationToken);
        VerifyBoot(status);
        return status;
    }

    internal async Task<RobotResult<StopResult>> StopAsync(CancellationToken cancellationToken)
    {
        _ = await GetStatusAsync(cancellationToken);
        RobotResult<StopResult> result = await robot.StopAsync(cancellationToken);
        if (result.Value.Receipt.BootId != bootId)
            throw new RobotException("Robot boot changed during STOP. Do not retry.",
                result.StatusCode, "robot_boot_changed", outcomeUncertain: true);
        return result;
    }

    private void VerifyBoot(RobotStatus status)
    {
        if (status.BootId != bootId || !string.Equals(status.FirmwareVersion, RequiredFirmware,
            StringComparison.Ordinal))
            throw new InvalidOperationException("robot_identity_changed");
    }

    private static bool IsAcknowledgement(OperationalEventEntry entry) =>
        entry.Event == "gesture" && entry.Interaction is "tap" or "double_tap" or "long_press" ||
        entry.Event == "top_touch" && entry.Interaction == "touch_started";
}

internal sealed record RobotTouchCursor(uint BootId, uint After);
