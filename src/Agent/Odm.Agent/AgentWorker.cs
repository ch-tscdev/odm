using Microsoft.Extensions.Options;
using Odm.Agent.Update;

namespace Odm.Agent;

/// <summary>
/// Main loop: registers the agent (once) and reports to the server regularly.
/// Delivered jobs are handed to the <see cref="JobExecutor"/>. Errors lead to growing wait times.
/// </summary>
public sealed class AgentWorker(
    IOptions<AgentOptions> options,
    AgentStateStore store,
    ServerClient server,
    SystemInfoProvider systemInfo,
    JobExecutor executor,
    AgentUpdater updater,
    ClientCertificateStore certificates,
    Inventory.InventoryCollector inventory,
    ILogger<AgentWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var failures = 0;
        var delay = TimeSpan.Zero;
        AgentState? state = null;

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (delay > TimeSpan.Zero)
                {
                    // Wakes up early when a job has finished so that the result is reported immediately.
                    await executor.WaitAsync(delay, stoppingToken);
                }

                state ??= await store.LoadAsync(stoppingToken) ?? await RegisterAsync(stoppingToken);
                delay = await HeartbeatAsync(state, stoppingToken);
                failures = 0;
                await DropUnneededTokenAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (AgentUnknownException) when (state is not null)
            {
                // The server itself says this agent no longer exists (device deleted, credentials revoked). Only then,
                // and only with a registration token that was just installed (install command with -Token / --token),
                // does the agent register again. A 401 for any other reason (reverse proxy, certificate, secret) never
                // leads here, so a configuration error elsewhere cannot make devices register again.
                if (!string.IsNullOrWhiteSpace(_registrationToken))
                {
                    logger.LogWarning(
                        "The server no longer knows this agent (device deleted in ODM?). " +
                        "Registering again with the configured registration token.");
                    certificates.Forget();
                    store.DeleteRegistration();
                    state = null;
                    failures = 0;
                    delay = TimeSpan.Zero;
                    continue;
                }

                failures++;
                delay = Backoff(failures);
                logger.LogError(
                    "The server no longer knows this agent, e.g. because the device was deleted in ODM. To register it " +
                    "again, create a registration token and run the install command with it. Next attempt in {Delay:N0} s.",
                    delay.TotalSeconds);
            }
            catch (Exception ex)
            {
                failures++;
                delay = Backoff(failures);
                logger.LogWarning(ex, "Connection to the server failed (attempt {Failures}). Next attempt in {Delay:N0} s.",
                    failures, delay.TotalSeconds);
            }
        }
    }

    // The configuration is read once at start (no reload); the token is dropped from memory and file once it is not needed.
    private string? _registrationToken = options.Value.RegistrationToken;

    /// <summary>
    /// A registered agent that reaches the server does not need a registration token (e.g. the install command was run
    /// again with -Token on a working device). Remove it right away, so that it cannot be used later by surprise.
    /// </summary>
    private async Task DropUnneededTokenAsync(CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(_registrationToken))
        {
            return;
        }

        _registrationToken = null;
        await ClearTokenFileAsync(ct);
        logger.LogInformation("The agent is registered; the registration token from the installation is not needed and was removed.");
    }

    private async Task ClearTokenFileAsync(CancellationToken ct)
    {
        try
        {
            await store.ClearRegistrationTokenAsync(ct);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            logger.LogWarning(ex, "The registration token could not be removed from the configuration file.");
        }
    }

    private async Task<AgentState> RegisterAsync(CancellationToken ct)
    {
        var token = _registrationToken;
        if (string.IsNullOrWhiteSpace(token))
        {
            throw new InvalidOperationException(
                "The agent is not registered and no Agent:RegistrationToken is configured.");
        }

        var info = systemInfo.Collect();

        // With https, create a key pair right away and send the certificate request along (mTLS, if the server requires it).
        System.Security.Cryptography.ECDsa? key = null;
        string? csr = null;
        if (options.Value.ServerUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            (key, csr) = certificates.CreateRequest();
        }

        RegisterResponse response;
        try
        {
            response = await server.RegisterAsync(
                new RegisterRequest(token, info.Hostname, info.OsFamily, info.OsName, info.OsVersion, SystemInfoProvider.AgentVersion, csr),
                ct);
        }
        catch
        {
            key?.Dispose();
            throw;
        }

        var state = new AgentState(response.AgentId, response.Secret, response.DeviceId);
        await store.SaveAsync(state, ct);
        if (key is not null)
        {
            try
            {
                if (response.Certificate is not null)
                {
                    certificates.Save(key, response.Certificate);
                }
            }
            finally
            {
                key.Dispose();
            }
        }

        logger.LogInformation("Agent registered (device {DeviceId}).", state.DeviceId);

        _registrationToken = null;
        await ClearTokenFileAsync(ct);
        return state;
    }

    /// <summary>Sends the heartbeat and returns the wait time until the next one.</summary>
    private async Task<TimeSpan> HeartbeatAsync(AgentState state, CancellationToken ct)
    {
        var info = systemInfo.Collect();
        var results = executor.PendingResults();

        var response = await server.HeartbeatAsync(
            state,
            new HeartbeatRequest(
                info.OsFamily, info.OsName, info.OsVersion, SystemInfoProvider.AgentVersion,
                results, executor.ActiveJobIds(), AgentUpdater.Platform, info.Hostname),
            ct);

        executor.Acknowledge(results);

        foreach (var job in response.Jobs)
        {
            executor.Enqueue(job, state);
        }

        updater.ConfirmStartup();

        if (response.CertificateRequested)
        {
            await RequestCertificateAsync(state, ct);
        }

        // Update only when the agent has nothing to do (no running jobs, no pending results).
        if (response.Update is { } offer && executor.ActiveJobIds().Count == 0 && executor.PendingResults().Count == 0)
        {
            await updater.TryUpdateAsync(offer, ct);
        }

        await SendInventoryIfDueAsync(state, ct);

        return TimeSpan.FromSeconds(Math.Max(10, response.NextHeartbeatSeconds));
    }

    private DateTimeOffset _nextInventory = DateTimeOffset.MinValue;

    /// <summary>
    /// Sends the inventory after start and then every <c>Agent:InventoryHours</c> hours. Only when the agent is idle;
    /// a failure is logged and retried in an hour, it never affects the heartbeat.
    /// </summary>
    private async Task SendInventoryIfDueAsync(AgentState state, CancellationToken ct)
    {
        var hours = options.Value.InventoryHours;
        if (hours <= 0 || DateTimeOffset.UtcNow < _nextInventory || executor.ActiveJobIds().Count > 0)
        {
            return;
        }

        try
        {
            await server.SendInventoryAsync(state, await inventory.CollectAsync(ct), ct);
            _nextInventory = DateTimeOffset.UtcNow.AddHours(hours);
            logger.LogInformation("Inventory sent.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _nextInventory = DateTimeOffset.UtcNow.AddHours(1);
            logger.LogWarning(ex, "The inventory could not be sent. Next attempt in one hour.");
        }
    }

    private DateTimeOffset _lastCertificateAttempt = DateTimeOffset.MinValue;

    /// <summary>Fetches or renews the client certificate (new key); at most every 10 minutes, errors do not stop the agent.</summary>
    private async Task RequestCertificateAsync(AgentState state, CancellationToken ct)
    {
        if (DateTimeOffset.UtcNow - _lastCertificateAttempt < TimeSpan.FromMinutes(10))
        {
            return;
        }

        if (!options.Value.ServerUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return; // a client certificate cannot be presented over http
        }

        _lastCertificateAttempt = DateTimeOffset.UtcNow;
        try
        {
            var (key, csr) = certificates.CreateRequest();
            using (key)
            {
                var response = await server.RequestCertificateAsync(state, csr, ct);
                certificates.Save(key, response.Certificate);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "The client certificate could not be requested.");
        }
    }

    // 5 s, 10 s, 20 s ... at most 5 minutes, plus up to 20 % random jitter against simultaneous retries.
    private static TimeSpan Backoff(int failures)
    {
        var seconds = Math.Min(300, 5 * Math.Pow(2, Math.Min(failures - 1, 6)));
        return TimeSpan.FromSeconds(seconds * (1 + Random.Shared.NextDouble() * 0.2));
    }
}
