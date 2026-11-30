using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using TrustedInventory.Api.Identity;

namespace TrustedInventory.IntegrationTests.Support;

/// <summary>Records identity emails instead of sending them (tests only); can be told to fail, to exercise retries.</summary>
public sealed partial class CapturingMailTransport : IIdentityMailTransport
{
    private readonly ConcurrentQueue<(string To, IdentityMailContent Content)> _sent = new();

    public bool Fail { get; set; }

    public Task SendAsync(string to, IdentityMailContent content, CancellationToken ct)
    {
        if (Fail)
            throw new InvalidOperationException("Simulated SMTP failure.");
        _sent.Enqueue((to, content));
        return Task.CompletedTask;
    }

    public IReadOnlyList<IdentityMailContent> To(string address) =>
        _sent.Where(m => string.Equals(m.To, address, StringComparison.OrdinalIgnoreCase)).Select(m => m.Content).ToList();

    /// <summary>The first web link in the newest email to <paramref name="address"/> with this subject.</summary>
    public Uri LinkIn(string address, string subjectStart)
    {
        var mail = To(address).Last(m => m.Subject.StartsWith(subjectStart, StringComparison.Ordinal));
        return new Uri(Link().Match(mail.Text).Value);
    }

    [GeneratedRegex(@"https?://\S+")]
    private static partial Regex Link();
}
