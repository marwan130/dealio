namespace Dealio.Infrastructure.Email;

using Dealio.Application.Interfaces.Services;
using Microsoft.Extensions.Logging;

// Tries each configured provider in order. A revoked or IP-restricted API key
// on one provider should not take transactional email down while another
// provider (SMTP) is healthy.
public sealed class FallbackEmailSender : IEmailSender
{
    private readonly IReadOnlyList<IEmailSender> _senders;
    private readonly ILogger<FallbackEmailSender> _logger;

    public FallbackEmailSender(
        IEnumerable<IEmailSender> senders,
        ILogger<FallbackEmailSender> logger)
    {
        _senders = senders.ToList();
        _logger = logger;
    }

    public async Task SendAsync(string to, string subject, string htmlBody)
    {
        Exception? lastError = null;
        foreach (var sender in _senders)
        {
            try
            {
                await sender.SendAsync(to, subject, htmlBody);
                return;
            }
            catch (Exception ex)
            {
                lastError = ex;
                _logger.LogWarning(ex,
                    "Email provider {Provider} failed; trying the next configured provider.",
                    sender.GetType().Name);
            }
        }

        throw lastError
            ?? new InvalidOperationException("No transactional email provider is configured.");
    }
}
