using System.Collections.Concurrent;

namespace Neobank.Worker;

public interface IBankClient
{
    /// <summary>Null means the bank has no record of the reference.</summary>
    Task<string?> GetStatusAsync(string reference, CancellationToken ct);
    Task SubmitAsync(string reference, string payeeName, string payeeAccount, long amountCents, CancellationToken ct);
}

/// <summary>In-memory stand-in: completes 30 seconds after submission; "REJECT" returns REJECTED and "RETURN" returns RETURNED.</summary>
public class FakeBankClient : IBankClient
{
    private readonly ConcurrentDictionary<string, (DateTimeOffset At, string? Outcome)> _sent = new();

    public Task<string?> GetStatusAsync(string reference, CancellationToken ct) =>
        Task.FromResult<string?>(!_sent.TryGetValue(reference, out var p) ? null
            : p.Outcome is not null ? p.Outcome
            : DateTimeOffset.UtcNow - p.At > TimeSpan.FromSeconds(30) ? "COMPLETED" : "PENDING");

    public Task SubmitAsync(string reference, string payeeName, string payeeAccount, long amountCents, CancellationToken ct)
    {
        var outcome = payeeName switch
        {
            "REJECT" => "REJECTED",
            "RETURN" => "RETURNED",
            _ => null
        };
        _sent.TryAdd(reference, (DateTimeOffset.UtcNow, outcome));
        return Task.CompletedTask;
    }
}
